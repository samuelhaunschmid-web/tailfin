package main

import (
	"context"
	"net/http"
	"sync"
	"time"
)

// activity notices when nobody has used the engine for a while. An open
// request counts as use, which includes a playing stream and the WebSocket
// that Jellyfin keeps open.
type activity struct {
	mu     sync.Mutex
	active int
	last   time.Time
}

func newActivity() *activity { return &activity{last: time.Now()} }

func (a *activity) add(delta int) {
	a.mu.Lock()
	defer a.mu.Unlock()
	a.active += delta
	a.last = time.Now()
}

func (a *activity) track(h http.Handler) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		a.add(1)
		defer a.add(-1)
		h.ServeHTTP(w, r)
	})
}

// idle returns a channel that closes after d without use.
func (a *activity) idle(ctx context.Context, d time.Duration) <-chan struct{} {
	ch := make(chan struct{})
	go func() {
		t := time.NewTicker(max(d/20, 10*time.Millisecond))
		defer t.Stop()
		for {
			select {
			case <-ctx.Done():
				return
			case <-t.C:
			}
			a.mu.Lock()
			done := a.active == 0 && time.Since(a.last) > d
			a.mu.Unlock()
			if done {
				close(ch)
				return
			}
		}
	}()
	return ch
}
