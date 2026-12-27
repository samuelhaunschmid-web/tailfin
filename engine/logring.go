package main

import (
	"fmt"
	"os"
	"regexp"
	"strings"
	"sync"
	"time"
)

// logRing keeps the latest log lines in memory for the diagnostics screen.
type logRing struct {
	mu    sync.Mutex
	max   int
	lines []string
}

func newLogRing(max int) *logRing { return &logRing{max: max} }

// Whoever opens a login link can add the TV to their own tailnet, and logs get
// photographed and posted.
var loginLink = regexp.MustCompile(`(https?://[^\s"]+/a/)[A-Za-z0-9]+`)

// Tailscale's verbose lines, which would push out the useful ones.
var noise = regexp.MustCompile(`^(\S+ )?\[v\d\] |^netstack: decrementing |^monitor: RTM_`)

func (l *logRing) Printf(format string, args ...any) {
	line := strings.TrimSpace(fmt.Sprintf(format, args...))
	if noise.MatchString(line) {
		return
	}
	line = time.Now().UTC().Format("15:04:05 ") + line
	line = loginLink.ReplaceAllString(line, "${1}[hidden]")
	fmt.Fprintln(os.Stderr, line)
	l.mu.Lock()
	defer l.mu.Unlock()
	l.lines = append(l.lines, line)
	if n := len(l.lines) - l.max; n > 0 {
		l.lines = append(l.lines[:0:0], l.lines[n:]...)
	}
}

func (l *logRing) String() string {
	l.mu.Lock()
	defer l.mu.Unlock()
	return strings.Join(l.lines, "\n")
}
