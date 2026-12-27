// Command engine connects the TV to a tailnet and exposes one Jellyfin server
// from it on loopback, where the Jellyfin web app in the same package can
// reach it.
//
// TVs give apps no VPN API, so nothing outside this process can use the
// tailnet. The engine therefore runs Tailscale in userspace (tsnet) and
// listens on two loopback ports:
//
//	proxyAddr  reverse proxy to the chosen Jellyfin server
//	apiAddr    status, login and server selection for the setup page
package main

import (
	"context"
	"errors"
	"flag"
	"fmt"
	"io"
	"log"
	"net"
	"net/http"
	"os"
	"os/signal"
	"path/filepath"
	"runtime/debug"
	"syscall"
	"time"
)

// Fixed, because the setup page and Jellyfin's config.json name them.
const (
	proxyAddr = "127.0.0.1:18096"
	apiAddr   = "127.0.0.1:18097"
)

var version = "dev"

func main() {
	dir := flag.String("dir", "", "directory for the Tailscale state and settings (required)")
	web := flag.String("web", "", "also serve this directory under /tailfin/ on the proxy's address")
	devmode := flag.String("devmode", "", "file with the token of an LG TV's Developer Mode session to extend")
	idle := flag.Duration("idle", 10*time.Minute, "exit after this long without a request; 0 to never exit")
	flag.Parse()
	if *dir == "" {
		log.Fatal("-dir is required")
	}
	// TVs have little memory to spare next to the video player.
	debug.SetMemoryLimit(160 << 20)

	ctx, stop := signal.NotifyContext(context.Background(), syscall.SIGTERM, os.Interrupt)
	defer stop()
	ctx, cancel := context.WithCancel(ctx)
	defer cancel()

	// The service that starts the engine holds the other end of stdin. When
	// the TV kills that service, exit instead of lingering as an orphan that
	// blocks the ports.
	go func() {
		io.Copy(io.Discard, os.Stdin)
		cancel()
	}()

	if err := run(ctx, *dir, *web, *devmode, *idle); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}

func run(ctx context.Context, dir, web, devmode string, idle time.Duration) error {
	ctx, cancel := context.WithCancel(ctx)
	defer cancel()

	if err := os.MkdirAll(dir, 0o700); err != nil {
		return err
	}
	// Some libraries want these, and a TV service doesn't get them.
	for _, env := range []string{"HOME", "TMPDIR"} {
		if os.Getenv(env) == "" {
			os.Setenv(env, dir)
		}
	}

	logs := newLogRing(400)
	logs.Printf("engine %s starting", version)

	proxyLn, err := listen(ctx, proxyAddr)
	if err != nil {
		return err
	}
	defer proxyLn.Close()
	apiLn, err := listen(ctx, apiAddr)
	if err != nil {
		return err
	}
	defer apiLn.Close()

	node := newNode(filepath.Join(dir, "tailscale"), logs)
	app, err := newApp(filepath.Join(dir, "settings.json"), node, logs)
	if err != nil {
		return err
	}
	activity := newActivity()
	proxySrv := &http.Server{Handler: activity.track(guard(proxyAddr, withWeb(web, http.HandlerFunc(app.serveProxy))))}
	apiSrv := &http.Server{Handler: activity.track(guard(apiAddr, requireToken(filepath.Join(dir, "token"), app.apiHandler())))}

	errc := make(chan error, 2)
	go func() { errc <- proxySrv.Serve(proxyLn) }()
	go func() { errc <- apiSrv.Serve(apiLn) }()
	nodeDone := make(chan struct{})
	go func() { node.run(ctx); close(nodeDone) }()

	if devmode != "" {
		go keepDevMode(ctx, devmode, logs)
	}

	var idleC <-chan struct{}
	if idle > 0 {
		idleC = activity.idle(ctx, idle)
	}
	select {
	case <-ctx.Done():
	case <-idleC:
		logs.Printf("idle for %v, exiting", idle)
	case err = <-errc:
	}
	cancel()
	proxySrv.Close()
	apiSrv.Close()
	select {
	case <-nodeDone:
	case <-time.After(5 * time.Second):
	}
	if errors.Is(err, http.ErrServerClosed) {
		err = nil
	}
	return err
}

// withWeb serves the files in dir under /tailfin/ and leaves the rest to next.
// LG TVs need it: there a page from the package can't load Jellyfin's web
// client from files.
func withWeb(dir string, next http.Handler) http.Handler {
	if dir == "" {
		return next
	}
	mux := http.NewServeMux()
	mux.Handle("/", next)
	files := http.StripPrefix("/tailfin/", http.FileServer(http.Dir(dir)))
	mux.HandleFunc("/tailfin/", func(w http.ResponseWriter, r *http.Request) {
		// Or the TV would show the old version after an update.
		w.Header().Set("Cache-Control", "no-cache")
		files.ServeHTTP(w, r)
	})
	return mux
}

// listen retries for a few seconds, because an engine from a previous launch
// may still be shutting down.
func listen(ctx context.Context, addr string) (net.Listener, error) {
	deadline := time.Now().Add(8 * time.Second)
	for {
		ln, err := net.Listen("tcp4", addr)
		if err == nil || !errors.Is(err, syscall.EADDRINUSE) || time.Now().After(deadline) {
			return ln, err
		}
		select {
		case <-ctx.Done():
			return nil, ctx.Err()
		case <-time.After(250 * time.Millisecond):
		}
	}
}
