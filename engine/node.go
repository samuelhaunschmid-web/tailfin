package main

import (
	"context"
	"errors"
	"net"
	"net/netip"
	"sync"
	"time"

	"tailscale.com/client/local"
	"tailscale.com/ipn"
	"tailscale.com/ipn/ipnstate"
	"tailscale.com/tsnet"
)

const nodeHostname = "samsung-tv"

var errNotStarted = errors.New("Tailscale has not started yet")

// node is the TV's Tailscale node. It keeps one tsnet server running and
// replaces it with a fresh one after signing out.
type node struct {
	dir        string
	controlURL string // empty for Tailscale's own; tests set it
	logs       *logRing

	mu        sync.Mutex
	srv       *tsnet.Server // nil until started
	lc        *local.Client
	startErr  error
	lastLogin time.Time
	restart   chan struct{}
}

func newNode(dir string, logs *logRing) *node {
	return &node{dir: dir, logs: logs, restart: make(chan struct{}, 1)}
}

// run blocks until ctx is done.
func (n *node) run(ctx context.Context) {
	for ctx.Err() == nil {
		srv := &tsnet.Server{
			Dir:        n.dir,
			Hostname:   nodeHostname,
			ControlURL: n.controlURL,
			Logf:       n.logs.Printf,
			UserLogf:   n.logs.Printf,
		}
		lc, err := n.start(ctx, srv)
		n.mu.Lock()
		n.startErr = err
		if err == nil {
			n.srv, n.lc = srv, lc
		}
		n.mu.Unlock()

		if err != nil {
			n.logs.Printf("starting Tailscale: %v", err)
			select {
			case <-ctx.Done():
			case <-time.After(5 * time.Second):
			}
			continue
		}
		select {
		case <-ctx.Done():
		case <-n.restart:
		}
		n.mu.Lock()
		n.srv, n.lc = nil, nil
		n.lastLogin = time.Time{}
		n.mu.Unlock()
		srv.Close()
	}
}

func (n *node) start(ctx context.Context, srv *tsnet.Server) (*local.Client, error) {
	if err := srv.Start(); err != nil {
		return nil, err // tsnet has cleaned up after itself
	}
	lc, err := srv.LocalClient()
	if err == nil {
		// Reach servers behind a subnet router too.
		_, err = lc.EditPrefs(ctx, &ipn.MaskedPrefs{
			Prefs:       ipn.Prefs{RouteAll: true},
			RouteAllSet: true,
		})
	}
	if err != nil {
		srv.Close()
		return nil, err
	}
	return lc, nil
}

func (n *node) current() (*tsnet.Server, *local.Client, error) {
	n.mu.Lock()
	defer n.mu.Unlock()
	if n.srv == nil {
		if n.startErr != nil {
			return nil, nil, n.startErr
		}
		return nil, nil, errNotStarted
	}
	return n.srv, n.lc, nil
}

func (n *node) status(ctx context.Context) (*ipnstate.Status, error) {
	_, lc, err := n.current()
	if err != nil {
		return nil, err
	}
	st, err := lc.Status(ctx)
	if err != nil {
		return nil, err
	}
	// tsnet asks for a login link only once, at startup. Ask again when the
	// login expires while running.
	if st.BackendState == ipn.NeedsLogin.String() && st.AuthURL == "" && n.loginDue() {
		if err := lc.StartLoginInteractive(ctx); err != nil {
			n.logs.Printf("requesting a login link: %v", err)
		}
	}
	return st, nil
}

func (n *node) loginDue() bool {
	n.mu.Lock()
	defer n.mu.Unlock()
	if time.Since(n.lastLogin) < 15*time.Second {
		return false
	}
	n.lastLogin = time.Now()
	return true
}

func (n *node) logout(ctx context.Context) error {
	_, lc, err := n.current()
	if err != nil {
		return err
	}
	// Finish even if the page stops waiting.
	ctx, cancel := context.WithTimeout(context.WithoutCancel(ctx), 12*time.Second)
	defer cancel()
	err = lc.Logout(ctx)
	// Restart after a failure too: Tailscale has disconnected by then, and
	// would stay so.
	select {
	case n.restart <- struct{}{}:
	default:
	}
	return err
}

// dial connects through the tailnet. It fails right away while the tailnet is
// down, where tsnet's own Dial would wait for a login.
func (n *node) dial(ctx context.Context, network, addr string) (net.Conn, error) {
	host, _, _ := net.SplitHostPort(addr)
	if ip, err := netip.ParseAddr(host); host == "localhost" || err == nil && (ip.IsLoopback() || ip.IsUnspecified()) {
		return nil, errors.New("that is this TV itself") // the proxy would call itself
	}
	srv, lc, err := n.current()
	if err != nil {
		return nil, err
	}
	st, err := lc.StatusWithoutPeers(ctx)
	if err != nil {
		return nil, err
	}
	if st.BackendState != ipn.Running.String() {
		return nil, errors.New("not connected to Tailscale (" + st.BackendState + ")")
	}
	ctx, cancel := context.WithTimeout(ctx, 15*time.Second)
	defer cancel()
	c, err := srv.Dial(ctx, network, addr)
	if err != nil {
		return nil, err
	}
	return &readTimeoutConn{Conn: c, timeout: 5 * time.Minute}, nil
}

// readTimeoutConn fails when the server is silent for too long. Otherwise a
// stream from a server that lost power would hang forever, as tsnet sends no
// keepalives. A paused film is not affected: the proxy then waits for the
// player and reads nothing.
type readTimeoutConn struct {
	net.Conn
	timeout time.Duration
}

func (c *readTimeoutConn) Read(b []byte) (int, error) {
	if err := c.SetReadDeadline(time.Now().Add(c.timeout)); err != nil {
		return 0, err
	}
	return c.Conn.Read(b)
}
