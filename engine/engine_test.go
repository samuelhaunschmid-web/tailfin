package main

import (
	"bufio"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"net/url"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"sync"
	"testing"
	"time"

	"tailscale.com/ipn/ipnstate"
	"tailscale.com/net/netns"
	"tailscale.com/tailcfg"
	"tailscale.com/tsnet"
	"tailscale.com/tstest/integration"
	"tailscale.com/tstest/integration/testcontrol"
	"tailscale.com/types/key"
	"tailscale.com/types/logger"
)

const fakeInfo = `{"LocalAddress":"http://192.168.0.16:8096","ServerName":"Films","Version":"12.4.0","ProductName":"Jellyfin Server","Id":"abc123","StartupWizardCompleted":true}`

// fakeJellyfin serves what the engine depends on.
func fakeJellyfin(media []byte) http.Handler {
	mux := http.NewServeMux()
	mux.HandleFunc("/System/Info/Public", func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Access-Control-Allow-Origin", "*")
		io.WriteString(w, fakeInfo)
	})
	mux.HandleFunc("/Videos/1/stream", func(w http.ResponseWriter, r *http.Request) {
		http.ServeContent(w, r, "x.mp4", time.Time{}, strings.NewReader(string(media)))
	})
	mux.HandleFunc("/moved", func(w http.ResponseWriter, r *http.Request) {
		http.Redirect(w, r, "http://"+r.Host+"/target?x=1", http.StatusFound)
	})
	// Enough of a WebSocket to prove that upgrades pass through.
	mux.HandleFunc("/socket", func(w http.ResponseWriter, r *http.Request) {
		c, rw, err := w.(http.Hijacker).Hijack()
		if err != nil {
			return
		}
		defer c.Close()
		io.WriteString(c, "HTTP/1.1 101 Switching Protocols\r\nConnection: Upgrade\r\nUpgrade: websocket\r\n\r\n")
		line, _ := rw.ReadString('\n')
		io.WriteString(c, "echo "+line)
	})
	return mux
}

func eventually[T any](t *testing.T, what string, f func() (T, bool)) T {
	t.Helper()
	deadline := time.Now().Add(30 * time.Second)
	for {
		v, ok := f()
		if ok {
			return v
		}
		if time.Now().After(deadline) {
			t.Fatalf("timed out waiting for %s; last: %+v", what, v)
		}
		time.Sleep(50 * time.Millisecond)
	}
}

// flakyListener can cut off the server behind it.
type flakyListener struct {
	net.Listener
	mu    sync.Mutex
	down  bool
	conns []net.Conn
}

func (l *flakyListener) Accept() (net.Conn, error) {
	for {
		c, err := l.Listener.Accept()
		if err != nil {
			return nil, err
		}
		l.mu.Lock()
		down := l.down
		l.conns = append(l.conns, c)
		l.mu.Unlock()
		if !down {
			return c, nil
		}
		c.Close()
	}
}

func (l *flakyListener) setDown(down bool) {
	l.mu.Lock()
	defer l.mu.Unlock()
	l.down = down
	if down {
		for _, c := range l.conns {
			c.Close()
		}
		l.conns = nil
	}
}

// startControl runs a Tailscale control server.
func startControl(t *testing.T) (*testcontrol.Server, *flakyListener) {
	control := &testcontrol.Server{
		DERPMap:        integration.RunDERPAndSTUN(t, logger.Discard, "127.0.0.1"),
		DNSConfig:      &tailcfg.DNSConfig{Proxied: true},
		MagicDNSDomain: "tail-scale.ts.net",
		RequireAuth:    true,
		AllOnline:      true,
		Logf:           logger.Discard,
	}
	control.HTTPTestServer = httptest.NewUnstartedServer(control)
	ln := &flakyListener{Listener: control.HTTPTestServer.Listener}
	control.HTTPTestServer.Listener = ln
	control.HTTPTestServer.Start()
	t.Cleanup(control.HTTPTestServer.Close)
	return control, ln
}

// A sign-out that fails must leave the TV connected, not stuck.
func TestLogoutWhileControlIsDown(t *testing.T) {
	netns.SetEnabled(false)
	t.Cleanup(func() { netns.SetEnabled(true) })
	control, ln := startControl(t)
	n := newNode(filepath.Join(t.TempDir(), "tailscale"), newLogRing(400))
	n.controlURL = control.HTTPTestServer.URL
	ctx, stop := context.WithCancel(t.Context())
	done := make(chan struct{})
	go func() { n.run(ctx); close(done) }()
	t.Cleanup(func() { stop(); <-done })

	running := func() (string, bool) {
		st, err := n.status(ctx)
		if err != nil {
			return err.Error(), false
		}
		if st.AuthURL != "" {
			control.CompleteAuth(st.AuthURL)
		}
		return st.BackendState, st.BackendState == "Running"
	}
	eventually(t, "login", running)
	ln.setDown(true)
	impatient, cancel := context.WithTimeout(ctx, 500*time.Millisecond)
	defer cancel()
	if err := n.logout(impatient); err == nil {
		t.Fatal("logout succeeded without a control server")
	}
	ln.setDown(false)
	// Not through a new login, so status() must not see a login link.
	eventually(t, "reconnection", func() (string, bool) {
		st, err := n.status(ctx)
		if err != nil {
			return err.Error(), false
		}
		if st.AuthURL != "" {
			t.Fatal("signed out although it failed")
		}
		return st.BackendState, st.BackendState == "Running"
	})
	if err := n.logout(ctx); err != nil {
		t.Errorf("second try: %v", err)
	}
}

type roundTripFunc func(*http.Request) (*http.Response, error)

func (f roundTripFunc) RoundTrip(r *http.Request) (*http.Response, error) { return f(r) }

func TestDiscoverPastSilentPeers(t *testing.T) {
	st := &ipnstate.Status{Peer: map[key.NodePublic]*ipnstate.PeerStatus{}}
	for i := range 40 {
		st.Peer[key.NewNode().Public()] = &ipnstate.PeerStatus{
			Online: true, DNSName: fmt.Sprintf("peer%d.", i),
			TailscaleIPs: []netip.Addr{netip.AddrFrom4([4]byte{100, 64, 0, byte(i)})},
		}
	}
	rt := roundTripFunc(func(r *http.Request) (*http.Response, error) {
		if r.URL.Host != "100.64.0.7:8096" {
			<-r.Context().Done()
			return nil, r.Context().Err()
		}
		return &http.Response{StatusCode: 200, Request: r, Body: io.NopCloser(strings.NewReader(fakeInfo))}, nil
	})
	if found := discover(t.Context(), rt, st); len(found) != 1 {
		t.Errorf("found %d servers", len(found))
	}
}

func TestReadTimeout(t *testing.T) {
	a, b := net.Pipe()
	defer b.Close()
	c := &readTimeoutConn{Conn: a, timeout: 200 * time.Millisecond}
	go func() {
		for range 4 { // slow, but alive for longer than the timeout
			time.Sleep(100 * time.Millisecond)
			b.Write([]byte("x"))
		}
	}()
	if got, err := io.ReadAll(c); len(got) != 4 || !errors.Is(err, os.ErrDeadlineExceeded) {
		t.Errorf("read %q, %v", got, err)
	}
}

func TestRequireToken(t *testing.T) {
	file := filepath.Join(t.TempDir(), "token")
	h := requireToken(file, http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {}))
	code := func(url string) int {
		w := httptest.NewRecorder()
		h.ServeHTTP(w, httptest.NewRequest("GET", url, nil))
		return w.Code
	}
	if code("/status?token=") != 403 || code("/status") != 403 {
		t.Error("open while there is no token")
	}
	os.WriteFile(file, []byte("s3cret"), 0o600)
	if code("/status") != 403 || code("/status?token=x") != 403 || code("/status?token=s3cret") != 200 {
		t.Error("token not checked")
	}
}

func TestLoginDiscoverStreamLogout(t *testing.T) {
	netns.SetEnabled(false)
	t.Cleanup(func() { netns.SetEnabled(true) })
	control, _ := startControl(t)
	ctx := t.Context()

	// The home server.
	home := &tsnet.Server{Dir: t.TempDir(), Hostname: "nas", ControlURL: control.HTTPTestServer.URL}
	t.Cleanup(func() { home.Close() })
	if err := home.Start(); err != nil {
		t.Fatal(err)
	}
	homeLC, err := home.LocalClient()
	if err != nil {
		t.Fatal(err)
	}
	eventually(t, "home server login", func() (string, bool) {
		st, err := homeLC.Status(ctx)
		if err != nil {
			return err.Error(), false
		}
		if st.AuthURL != "" {
			control.CompleteAuth(st.AuthURL)
		}
		return st.BackendState, st.BackendState == "Running"
	})
	ln, err := home.Listen("tcp", ":8096")
	if err != nil {
		t.Fatal(err)
	}
	media := make([]byte, 20<<20)
	for i := range media {
		media[i] = byte(i % 251)
	}
	go http.Serve(ln, fakeJellyfin(media))

	// The TV.
	dir := t.TempDir()
	logs := newLogRing(400)
	n := newNode(filepath.Join(dir, "tailscale"), logs)
	n.controlURL = control.HTTPTestServer.URL
	runCtx, stop := context.WithCancel(ctx)
	nodeDone := make(chan struct{})
	go func() { n.run(runCtx); close(nodeDone) }()
	t.Cleanup(func() { stop(); <-nodeDone })

	a, err := newApp(filepath.Join(dir, "settings.json"), n, logs)
	if err != nil {
		t.Fatal(err)
	}
	api := httptest.NewServer(a.apiHandler())
	t.Cleanup(api.Close)
	proxy := httptest.NewServer(http.HandlerFunc(a.serveProxy))
	t.Cleanup(proxy.Close)

	status := func() statusReply {
		var s statusReply
		resp, err := http.Get(api.URL + "/status")
		if err != nil {
			t.Fatal(err)
		}
		defer resp.Body.Close()
		if err := json.NewDecoder(resp.Body).Decode(&s); err != nil {
			t.Fatal(err)
		}
		return s
	}
	get := func(u string, hdr ...string) (*http.Response, string) {
		t.Helper()
		req, _ := http.NewRequest("GET", u, nil)
		for i := 0; i < len(hdr); i += 2 {
			req.Header.Set(hdr[i], hdr[i+1])
		}
		c := &http.Client{CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }}
		resp, err := c.Do(req)
		if err != nil {
			t.Fatal(err)
		}
		defer resp.Body.Close()
		b, err := io.ReadAll(resp.Body)
		if err != nil {
			t.Fatal(err)
		}
		return resp, string(b)
	}
	login := func() {
		t.Helper()
		s := eventually(t, "a login link", func() (statusReply, bool) {
			s := status()
			return s, s.State == "NeedsLogin" && s.AuthURL != ""
		})
		if resp, png := get(api.URL + "/qr.png"); resp.StatusCode != 200 || !strings.HasPrefix(png, "\x89PNG") {
			t.Fatalf("qr.png: %d", resp.StatusCode)
		}
		if !control.CompleteAuth(s.AuthURL) {
			t.Fatalf("control server doesn't know %q", s.AuthURL)
		}
		eventually(t, "Running", func() (statusReply, bool) { s := status(); return s, s.State == "Running" })
	}

	// Before login, requests must fail quickly instead of hanging.
	if resp, _ := get(proxy.URL + "/"); resp.StatusCode != http.StatusServiceUnavailable {
		t.Errorf("proxy without a server: %d", resp.StatusCode)
	}
	login()

	found := eventually(t, "discovery", func() ([]*server, bool) {
		_, body := get(api.URL + "/servers")
		var s []*server
		if err := json.Unmarshal([]byte(body), &s); err != nil {
			t.Fatalf("%v in %q", err, body)
		}
		return s, len(s) > 0
	})
	if len(found) != 1 || found[0].Name != "Films" || !strings.HasSuffix(found[0].URL, ":8096") {
		t.Fatalf("found %+v", found[0])
	}

	choose := func(addr string) (int, string) {
		resp, err := http.Post(api.URL+"/server", "text/plain", strings.NewReader(fmt.Sprintf(`{"address":%q}`, addr)))
		if err != nil {
			t.Fatal(err)
		}
		defer resp.Body.Close()
		b, _ := io.ReadAll(resp.Body)
		return resp.StatusCode, string(b)
	}
	if code, body := choose("127.0.0.1:18096"); code == 200 || !strings.Contains(body, "this TV") {
		t.Errorf("chose the proxy itself: %d %s", code, body)
	}
	if code, body := choose("nas:9999"); code == 200 {
		t.Errorf("accepted a closed port: %s", body)
	}
	// A bare MagicDNS name must find port 8096.
	if code, body := choose("nas"); code != 200 {
		t.Fatalf("choosing nas: %d %s", code, body)
	}
	if got := status().Server; got != "http://nas:8096" {
		t.Errorf("server = %q", got)
	}
	if resp, body := get(api.URL + "/check"); resp.StatusCode != 200 {
		t.Errorf("check: %d %s", resp.StatusCode, body)
	}

	resp, body := get(proxy.URL+"/System/Info/Public", "Origin", "file://")
	if !strings.Contains(body, `"LocalAddress":"http://127.0.0.1:18096"`) || !strings.Contains(body, `"Id":"abc123"`) {
		t.Errorf("server info not rewritten: %s", body)
	}
	if got := resp.Header.Get("Access-Control-Allow-Origin"); got != "*" {
		t.Errorf("Jellyfin's CORS header = %q", got)
	}

	start := time.Now()
	if _, body := get(proxy.URL + "/Videos/1/stream"); body != string(media) {
		t.Error("the full stream arrived damaged")
	}
	t.Logf("%d MB in %v", len(media)>>20, time.Since(start))
	resp, body = get(proxy.URL+"/Videos/1/stream", "Range", "bytes=1000000-1000099")
	if resp.StatusCode != 206 || body != string(media[1000000:1000100]) {
		t.Errorf("range request: %d, %d bytes", resp.StatusCode, len(body))
	}
	if resp, _ := get(proxy.URL + "/moved"); resp.Header.Get("Location") != "http://127.0.0.1:18096/target?x=1" {
		t.Errorf("redirect to %q", resp.Header.Get("Location"))
	}

	c, err := net.Dial("tcp", strings.TrimPrefix(proxy.URL, "http://"))
	if err != nil {
		t.Fatal(err)
	}
	defer c.Close()
	c.SetDeadline(time.Now().Add(10 * time.Second))
	io.WriteString(c, "GET /socket HTTP/1.1\r\nHost: x\r\nConnection: Upgrade\r\nUpgrade: websocket\r\n\r\n")
	br := bufio.NewReader(c)
	wsResp, err := http.ReadResponse(br, nil)
	if err != nil || wsResp.StatusCode != 101 {
		t.Fatalf("websocket: %v %v", wsResp, err)
	}
	io.WriteString(c, "ping\n")
	if line, _ := br.ReadString('\n'); line != "echo ping\n" {
		t.Errorf("websocket echoed %q", line)
	}

	// The choice survives a restart.
	a2, err := newApp(a.settingsPath, n, logs)
	if err != nil {
		t.Fatal(err)
	}
	if u := a2.currentServer(); u == nil || u.String() != "http://nas:8096" {
		t.Errorf("reloaded server = %v", u)
	}

	// Sign out, then in again.
	resp, err = http.Post(api.URL+"/logout", "text/plain", nil)
	if err != nil || resp.StatusCode != 200 {
		t.Fatalf("logout: %v %v", resp, err)
	}
	resp.Body.Close()
	login()
	if s := status(); s.Server != "" {
		t.Errorf("server %q kept after signing out", s.Server)
	}
	if !strings.HasPrefix(status().Name, nodeHostname) {
		t.Errorf("name after second login = %q", status().Name)
	}
	if strings.Contains(logs.String(), "/a/") && !strings.Contains(logs.String(), "[hidden]") {
		t.Error("login link in the log")
	}
}

func TestParseAddress(t *testing.T) {
	for in, want := range map[string][]string{
		"nas":                               {"http://nas:8096", "https://nas", "http://nas"},
		" 100.64.0.1:8096 ":                 {"http://100.64.0.1:8096"},
		"https://jf.example.com/media/":     {"https://jf.example.com/media"},
		"http://nas:8096/web/index.html#/x": {"http://nas:8096"},
		"http://nas:8096/web/":              {"http://nas:8096"},
		"":                                  nil,
		"ftp://nas":                         nil,
	} {
		urls, err := parseAddress(in)
		var got []string
		for _, u := range urls {
			got = append(got, u.String())
		}
		if !slices.Equal(got, want) || (err != nil) != (want == nil) {
			t.Errorf("parseAddress(%q) = %q, %v; want %q", in, got, err, want)
		}
	}
}

func TestGuard(t *testing.T) {
	h := guard(apiAddr, http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {}))
	for _, tt := range []struct {
		host, origin string
		want         int
	}{
		{apiAddr, "", 200},
		{apiAddr, "null", 200},
		{apiAddr, "file://", 200},
		{apiAddr, "http://" + proxyAddr, 200}, // the app's page on LG
		{apiAddr, "http://127.0.0.1:8080", 403},
		{apiAddr, "https://evil.example", 403},
		{"evil.example:18097", "", 403}, // DNS rebinding
	} {
		r := httptest.NewRequest("GET", "/", nil)
		r.Host = tt.host
		if tt.origin != "" {
			r.Header.Set("Origin", tt.origin)
		}
		w := httptest.NewRecorder()
		h.ServeHTTP(w, r)
		if w.Code != tt.want {
			t.Errorf("host %q origin %q: %d, want %d", tt.host, tt.origin, w.Code, tt.want)
		}
	}
}

func TestWithWeb(t *testing.T) {
	dir := t.TempDir()
	if err := os.WriteFile(filepath.Join(dir, "a.js"), []byte("file"), 0o600); err != nil {
		t.Fatal(err)
	}
	next := http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) { io.WriteString(w, "proxied "+r.URL.Path) })
	for _, tt := range []struct{ web, path, want string }{
		{dir, "/tailfin/a.js", "file"},
		{dir, "/a.js", "proxied /a.js"},
		{dir, "/", "proxied /"},
		{dir, "/tailfin/../../etc/passwd", ""},
		{"", "/tailfin/a.js", "proxied /tailfin/a.js"},
	} {
		w := httptest.NewRecorder()
		withWeb(tt.web, next).ServeHTTP(w, httptest.NewRequest("GET", tt.path, nil))
		if got := w.Body.String(); tt.want != "" && got != tt.want || strings.Contains(got, "root:") {
			t.Errorf("web %q, %s: %q, want %q", tt.web, tt.path, got, tt.want)
		}
	}
}

func TestRenewDevMode(t *testing.T) {
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch r.URL.Query().Get("sessionToken") {
		case "good":
			io.WriteString(w, `{"result":"success","errorCode":"200","errorMsg":"GNL"}`)
		case "old":
			io.WriteString(w, `{"result":"fail","errorCode":"ERR_005","errorMsg":"Check user session"}`)
		default:
			io.WriteString(w, "<html>")
		}
	}))
	ctx := context.Background()
	if err := renewDevMode(ctx, srv.URL, "good"); err != nil {
		t.Error(err)
	}
	if err := renewDevMode(ctx, srv.URL, "old"); err == nil || !strings.Contains(err.Error(), "Check user session") {
		t.Error(err)
	}
	if err := renewDevMode(ctx, srv.URL, "x"); err == nil {
		t.Error("no error for an unreadable answer")
	}
	srv.Close()
	if err := renewDevMode(ctx, srv.URL, "secret"); err == nil || strings.Contains(err.Error(), "secret") {
		t.Error(err)
	}
}

func TestRewriteResponseBasePath(t *testing.T) {
	target, _ := url.Parse("https://nas.example/media")
	req := httptest.NewRequest("GET", "https://nas.example/media/System/Info", nil)
	req = req.WithContext(context.WithValue(req.Context(), targetKey{}, target))
	resp := &http.Response{
		StatusCode: 200, Request: req, Header: http.Header{"Location": {"/media/web/"}},
		Body: io.NopCloser(strings.NewReader(fakeInfo)),
	}
	if err := rewriteResponse(resp); err != nil {
		t.Fatal(err)
	}
	b, _ := io.ReadAll(resp.Body)
	if !strings.Contains(string(b), `"LocalAddress":"http://127.0.0.1:18096"`) {
		t.Errorf("body %s", b)
	}
	if got := resp.Header.Get("Location"); got != "http://127.0.0.1:18096/web/" {
		t.Errorf("Location %q", got)
	}
}

func TestRedirectToHTTPS(t *testing.T) {
	for _, tt := range []struct{ target, loc, want string }{
		{"http://nas", "https://nas/web/", "https://nas/web/"},            // would loop
		{"https://nas", "http://nas/web/", "http://127.0.0.1:18096/web/"}, // TLS ends at a reverse proxy
		{"http://nas", "http://elsewhere/", "http://elsewhere/"},
	} {
		target, _ := url.Parse(tt.target)
		req := httptest.NewRequest("GET", tt.target+"/", nil)
		req = req.WithContext(context.WithValue(req.Context(), targetKey{}, target))
		resp := &http.Response{StatusCode: 302, Request: req, Header: http.Header{"Location": {tt.loc}}}
		if err := rewriteResponse(resp); err != nil || resp.Header.Get("Location") != tt.want {
			t.Errorf("%s redirecting to %s: %q, %v", tt.target, tt.loc, resp.Header.Get("Location"), err)
		}
	}
}

func TestIdle(t *testing.T) {
	a := newActivity()
	a.add(1) // a stream is open
	ch := a.idle(t.Context(), 100*time.Millisecond)
	select {
	case <-ch:
		t.Fatal("idle during a request")
	case <-time.After(300 * time.Millisecond):
	}
	a.add(-1)
	select {
	case <-ch:
	case <-time.After(5 * time.Second):
		t.Fatal("never idle")
	}
}

func TestLogHidesLoginLinks(t *testing.T) {
	l := newLogRing(2)
	l.Printf("dropped")
	l.Printf("go to: https://login.tailscale.com/a/0123abcd now")
	l.Printf("last")
	l.Printf("[v1] Accept: TCP")
	l.Printf("wg: [v2] keepalive")
	if got := l.String(); strings.Contains(got, "0123abcd") || strings.Contains(got, "dropped") || !strings.HasSuffix(got, "last") {
		t.Errorf("log = %q", got)
	}
}
