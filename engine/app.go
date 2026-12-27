package main

import (
	"bytes"
	"context"
	"crypto/subtle"
	"encoding/json"
	"errors"
	"io"
	"net"
	"net/http"
	"net/http/httputil"
	"net/url"
	"os"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	qrcode "github.com/skip2/go-qrcode"
	"tailscale.com/ipn"
)

// app connects the setup page, the Jellyfin proxy and the Tailscale node.
type app struct {
	node         *node
	logs         *logRing
	settingsPath string
	transport    *http.Transport
	proxy        *httputil.ReverseProxy
	lastProxied  atomic.Int64 // Unix time

	mu     sync.Mutex
	server *url.URL // nil until one is chosen
}

type settings struct {
	Server string `json:"server,omitempty"`
}

func newApp(settingsPath string, n *node, logs *logRing) (*app, error) {
	a := &app{node: n, logs: logs, settingsPath: settingsPath}
	a.transport = &http.Transport{
		DialContext:           n.dial,
		TLSHandshakeTimeout:   15 * time.Second,
		MaxIdleConnsPerHost:   16,
		IdleConnTimeout:       60 * time.Second,
		ExpectContinueTimeout: time.Second,
		ReadBufferSize:        64 << 10,
	}
	a.proxy = &httputil.ReverseProxy{
		Transport:      a.transport,
		Rewrite:        rewriteRequest,
		ModifyResponse: rewriteResponse,
		FlushInterval:  -1,
		BufferPool:     newBufferPool(128 << 10),
		ErrorHandler:   a.proxyError,
	}

	b, err := os.ReadFile(settingsPath)
	if errors.Is(err, os.ErrNotExist) {
		return a, nil
	}
	if err != nil {
		return nil, err
	}
	var s settings
	if err := json.Unmarshal(b, &s); err != nil {
		// A power cut can truncate the file. Choosing the server again beats
		// an app that never starts.
		logs.Printf("ignoring unreadable settings: %v", err)
		return a, nil
	}
	if s.Server != "" {
		if a.server, err = url.Parse(s.Server); err != nil {
			logs.Printf("ignoring saved server: %v", err)
			a.server = nil
		}
	}
	return a, nil
}

func (a *app) currentServer() *url.URL {
	a.mu.Lock()
	defer a.mu.Unlock()
	return a.server
}

func (a *app) setServer(u *url.URL) error {
	var s settings
	if u != nil {
		s.Server = u.String()
	}
	b, err := json.Marshal(s)
	if err != nil {
		return err
	}
	a.mu.Lock()
	defer a.mu.Unlock()
	if u != nil && a.server != nil && *u == *a.server {
		return nil
	}
	tmp := a.settingsPath + ".tmp"
	if err := os.WriteFile(tmp, b, 0o600); err != nil {
		return err
	}
	if err := os.Rename(tmp, a.settingsPath); err != nil {
		return err
	}
	a.server = u
	a.transport.CloseIdleConnections()
	return nil
}

// guard rejects requests that web sites opened in the TV's browser could make
// to the loopback ports. The app's own pages load from file: URLs, so they
// send no web origin.
func guard(addr string, h http.Handler) http.Handler {
	_, port, _ := net.SplitHostPort(addr)
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		origin := r.Header.Get("Origin")
		// On LG the app's own page comes from proxyAddr.
		if (r.Host != "127.0.0.1:"+port && r.Host != "localhost:"+port) || origin != "http://"+proxyAddr &&
			(strings.HasPrefix(origin, "http://") || strings.HasPrefix(origin, "https://")) {
			http.Error(w, "forbidden", http.StatusForbidden)
			return
		}
		h.ServeHTTP(w, r)
	})
}

// requireToken lets only the app itself use the API. The app sends its token
// to the service when it launches it, and the service puts it in this file. A
// web page can't do that, and guard can't recognise every web page: a
// sandboxed frame has the origin "null". The token is in the URL because an
// <img> can't send headers.
func requireToken(file string, h http.Handler) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		want, err := os.ReadFile(file)
		got := r.URL.Query().Get("token")
		if err != nil || len(want) == 0 || subtle.ConstantTimeCompare(want, []byte(got)) != 1 {
			corsError(w, r, "wrong token", http.StatusForbidden)
			return
		}
		h.ServeHTTP(w, r)
	})
}

// ---- proxy ----

type targetKey struct{}

func (a *app) serveProxy(w http.ResponseWriter, r *http.Request) {
	target := a.currentServer()
	if target == nil {
		corsError(w, r, "no Jellyfin server chosen", http.StatusServiceUnavailable)
		return
	}
	// Idle connections don't age while the TV sleeps, but the server drops
	// them. A POST on a dead one would fail.
	now := time.Now().Unix()
	if last := a.lastProxied.Swap(now); now-last > 60 {
		a.transport.CloseIdleConnections()
	}
	a.proxy.ServeHTTP(w, r.WithContext(context.WithValue(r.Context(), targetKey{}, target)))
}

func rewriteRequest(pr *httputil.ProxyRequest) {
	pr.SetURL(pr.In.Context().Value(targetKey{}).(*url.URL)) // also sets Host
	if isServerInfo(pr.In.URL.Path) {
		pr.Out.Header.Del("Accept-Encoding") // rewriteResponse edits the body
	}
}

func isServerInfo(path string) bool {
	return strings.EqualFold(path, "/System/Info/Public") || strings.EqualFold(path, "/System/Info")
}

// rewriteResponse keeps the client on the proxy. Jellyfin reports its LAN
// address, which the web client would otherwise try to use directly.
func rewriteResponse(resp *http.Response) error {
	target := resp.Request.Context().Value(targetKey{}).(*url.URL)
	if loc := resp.Header.Get("Location"); loc != "" {
		u, err := url.Parse(loc)
		// Undoing a redirect from http to https would make it repeat forever.
		// getCheck adopts the https address when the app starts next.
		if err == nil && (u.Host == "" || u.Host == target.Host) && !(target.Scheme == "http" && u.Scheme == "https") {
			if rest, ok := strings.CutPrefix(u.Path, target.Path); ok && (rest == "" || rest[0] == '/') {
				resp.Header.Set("Location", (&url.URL{
					Scheme: "http", Host: proxyAddr, Path: rest, RawQuery: u.RawQuery,
				}).String())
			}
		}
	}
	path := strings.TrimPrefix(resp.Request.URL.Path, target.Path)
	if resp.StatusCode != http.StatusOK || resp.Request.Method != http.MethodGet || !isServerInfo(path) {
		return nil
	}
	body, err := io.ReadAll(io.LimitReader(resp.Body, 1<<20))
	resp.Body.Close()
	if err != nil {
		return err
	}
	var info map[string]json.RawMessage
	if json.Unmarshal(body, &info) == nil {
		if _, ok := info["LocalAddress"]; ok {
			info["LocalAddress"] = json.RawMessage(strconv.Quote("http://" + proxyAddr))
			if b, err := json.Marshal(info); err == nil {
				body = b
			}
		}
	}
	resp.Body = io.NopCloser(bytes.NewReader(body))
	resp.ContentLength = int64(len(body))
	resp.Header.Set("Content-Length", strconv.Itoa(len(body)))
	return nil
}

func (a *app) proxyError(w http.ResponseWriter, r *http.Request, err error) {
	if r.Context().Err() != nil {
		return // the client gave up, as it does on every seek
	}
	a.logs.Printf("proxy: %s: %v", r.URL.Path, err)
	corsError(w, r, "Jellyfin is not reachable: "+err.Error(), http.StatusBadGateway)
}

func allowOrigin(w http.ResponseWriter, r *http.Request) {
	if o := r.Header.Get("Origin"); o != "" {
		w.Header().Set("Access-Control-Allow-Origin", o)
		w.Header().Add("Vary", "Origin")
	}
}

func corsError(w http.ResponseWriter, r *http.Request, msg string, code int) {
	allowOrigin(w, r)
	http.Error(w, msg, code)
}

type bufferPool struct{ sync.Pool }

func newBufferPool(size int) *bufferPool {
	return &bufferPool{sync.Pool{New: func() any { b := make([]byte, size); return &b }}}
}
func (p *bufferPool) Get() []byte  { return *p.Pool.Get().(*[]byte) }
func (p *bufferPool) Put(b []byte) { p.Pool.Put(&b) }

// ---- setup page API ----

type statusReply struct {
	Version string `json:"version"`
	// State is an ipn.State name, or "Starting" until Tailscale is up.
	State   string `json:"state"`
	Error   string `json:"error,omitempty"`
	AuthURL string `json:"authURL,omitempty"`
	Name    string `json:"name,omitempty"`
	Tailnet string `json:"tailnet,omitempty"`
	Server  string `json:"server,omitempty"`
}

func (a *app) apiHandler() http.Handler {
	mux := http.NewServeMux()
	mux.HandleFunc("GET /status", a.getStatus)
	mux.HandleFunc("GET /qr.png", a.getQR)
	mux.HandleFunc("GET /servers", a.getServers)
	mux.HandleFunc("GET /check", a.getCheck)
	mux.HandleFunc("POST /server", a.postServer)
	mux.HandleFunc("POST /logout", a.postLogout)
	mux.HandleFunc("GET /log", func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Content-Type", "text/plain; charset=utf-8")
		io.WriteString(w, a.logs.String())
	})
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		allowOrigin(w, r)
		w.Header().Set("Cache-Control", "no-store")
		if r.Method == http.MethodOptions {
			w.Header().Set("Access-Control-Allow-Headers", "Content-Type")
			w.WriteHeader(http.StatusNoContent)
			return
		}
		mux.ServeHTTP(w, r)
	})
}

func reply(w http.ResponseWriter, v any) {
	w.Header().Set("Content-Type", "application/json")
	json.NewEncoder(w).Encode(v)
}

func (a *app) getStatus(w http.ResponseWriter, r *http.Request) {
	out := statusReply{Version: version, State: ipn.Starting.String()}
	if s := a.currentServer(); s != nil {
		out.Server = s.String()
	}
	st, err := a.node.status(r.Context())
	switch {
	case errors.Is(err, errNotStarted):
	case err != nil:
		out.Error = err.Error()
	default:
		if st.BackendState != ipn.NoState.String() {
			out.State = st.BackendState
		}
		out.AuthURL = st.AuthURL
		if st.Self != nil {
			out.Name = strings.TrimSuffix(st.Self.DNSName, ".")
		}
		if st.CurrentTailnet != nil {
			out.Tailnet = st.CurrentTailnet.Name
		}
	}
	reply(w, out)
}

func (a *app) getQR(w http.ResponseWriter, r *http.Request) {
	st, err := a.node.status(r.Context())
	if err != nil || st.AuthURL == "" {
		http.Error(w, "no login link", http.StatusNotFound)
		return
	}
	png, err := qrcode.Encode(st.AuthURL, qrcode.Medium, 512)
	if err != nil {
		http.Error(w, err.Error(), http.StatusInternalServerError)
		return
	}
	w.Header().Set("Content-Type", "image/png")
	w.Write(png)
}

func (a *app) getServers(w http.ResponseWriter, r *http.Request) {
	st, err := a.node.status(r.Context())
	if err != nil {
		http.Error(w, err.Error(), http.StatusServiceUnavailable)
		return
	}
	found := discover(r.Context(), a.transport, st)
	if found == nil {
		found = []*server{}
	}
	reply(w, found)
}

// getCheck tests whether the chosen server answers, and follows it if it now
// redirects elsewhere.
func (a *app) getCheck(w http.ResponseWriter, r *http.Request) {
	u := a.currentServer()
	if u == nil {
		http.Error(w, "no Jellyfin server chosen", http.StatusNotFound)
		return
	}
	a.replyProbe(w, r, []*url.URL{u})
}

func (a *app) postServer(w http.ResponseWriter, r *http.Request) {
	var in struct {
		Address string `json:"address"`
	}
	if err := json.NewDecoder(http.MaxBytesReader(w, r.Body, 4096)).Decode(&in); err != nil {
		http.Error(w, "bad request", http.StatusBadRequest)
		return
	}
	urls, err := parseAddress(in.Address)
	if err != nil {
		http.Error(w, err.Error(), http.StatusBadRequest)
		return
	}
	a.replyProbe(w, r, urls)
}

// replyProbe answers with the first of urls that is a Jellyfin server, and
// makes it the chosen one.
func (a *app) replyProbe(w http.ResponseWriter, r *http.Request, urls []*url.URL) {
	ctx, cancel := context.WithTimeout(r.Context(), 20*time.Second)
	defer cancel()
	type result struct {
		s   *server
		err error
	}
	results := make([]chan result, len(urls))
	for i, u := range urls {
		results[i] = make(chan result, 1)
		go func() {
			s, err := probe(ctx, a.transport, u)
			results[i] <- result{s, err}
		}()
	}
	var firstErr error
	for _, ch := range results {
		res := <-ch
		if res.err != nil {
			if firstErr == nil {
				firstErr = res.err
			}
			continue
		}
		u, err := url.Parse(res.s.URL)
		if err == nil {
			err = a.setServer(u)
		}
		if err != nil {
			http.Error(w, "saving the server: "+err.Error(), http.StatusInternalServerError)
			return
		}
		reply(w, res.s)
		return
	}
	msg := firstErr.Error()
	if errors.Is(firstErr, context.DeadlineExceeded) {
		msg = "no answer"
	}
	http.Error(w, msg, http.StatusBadGateway)
}

func (a *app) postLogout(w http.ResponseWriter, r *http.Request) {
	if err := a.node.logout(r.Context()); err != nil {
		http.Error(w, err.Error(), http.StatusInternalServerError)
		return
	}
	// The next account may not have this server.
	if err := a.setServer(nil); err != nil {
		a.logs.Printf("forgetting the server: %v", err)
	}
	reply(w, struct{}{})
}
