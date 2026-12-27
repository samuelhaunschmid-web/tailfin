package main

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/url"
	"sort"
	"strings"
	"sync"
	"time"

	"tailscale.com/ipn/ipnstate"
)

// server is a Jellyfin server as the setup page shows it.
type server struct {
	URL     string `json:"url"`
	ID      string `json:"id"`
	Name    string `json:"name"`
	Version string `json:"version"`
}

// probe reports the Jellyfin server at base, or why there is none.
func probe(ctx context.Context, rt http.RoundTripper, base *url.URL) (*server, error) {
	req, err := http.NewRequestWithContext(ctx, "GET", base.JoinPath("System/Info/Public").String(), nil)
	if err != nil {
		return nil, err
	}
	resp, err := (&http.Client{Transport: rt}).Do(req)
	if err != nil {
		var ue *url.Error
		if errors.As(err, &ue) {
			err = ue.Err // the setup page already shows the address
		}
		return nil, err
	}
	defer resp.Body.Close()
	var info struct {
		ID          string `json:"Id"`
		ServerName  string
		Version     string
		ProductName string
	}
	if resp.StatusCode != http.StatusOK {
		return nil, fmt.Errorf("no Jellyfin there (HTTP %d)", resp.StatusCode)
	}
	if err := json.NewDecoder(io.LimitReader(resp.Body, 1<<16)).Decode(&info); err != nil ||
		info.ID == "" || !strings.HasPrefix(info.ProductName, "Jellyfin") {
		return nil, errors.New("something answers there, but it is not Jellyfin")
	}
	// Follow a redirect to where the server really is, such as http to https.
	final := *resp.Request.URL
	final.Path = strings.TrimSuffix(final.Path, "/System/Info/Public")
	final.RawQuery = ""
	return &server{URL: final.String(), ID: info.ID, Name: info.ServerName, Version: info.Version}, nil
}

// candidates lists where a peer's Jellyfin may be, most preferred first: its
// default port, the port TrueNAS assigns, then "tailscale serve" and other
// reverse proxies.
func candidates(p *ipnstate.PeerStatus) []*url.URL {
	var urls []*url.URL
	for _, ip := range p.TailscaleIPs {
		if ip.Is4() {
			for _, port := range []string{"8096", "30013"} {
				urls = append(urls, &url.URL{Scheme: "http", Host: net.JoinHostPort(ip.String(), port)})
			}
			break
		}
	}
	if name := strings.TrimSuffix(p.DNSName, "."); name != "" {
		urls = append(urls,
			&url.URL{Scheme: "https", Host: name},
			&url.URL{Scheme: "http", Host: name})
	}
	return urls
}

// discover looks for Jellyfin on every online peer.
func discover(ctx context.Context, rt http.RoundTripper, st *ipnstate.Status) []*server {
	ctx, cancel := context.WithTimeout(ctx, 15*time.Second)
	defer cancel()

	var (
		wg    sync.WaitGroup
		mu    sync.Mutex
		found []*server
		slots = make(chan struct{}, 64)
	)
	for _, p := range st.Peer {
		if !p.Online {
			continue
		}
		wg.Add(1)
		go func() {
			defer wg.Done()
			urls := candidates(p)
			results := make([]*server, len(urls))
			var pw sync.WaitGroup
			for i, u := range urls {
				pw.Add(1)
				go func() {
					defer pw.Done()
					slots <- struct{}{}
					defer func() { <-slots }()
					// Peers whose firewall drops packets must not use up the
					// time of the others.
					ctx, cancel := context.WithTimeout(ctx, 4*time.Second)
					defer cancel()
					results[i], _ = probe(ctx, rt, u)
				}()
			}
			pw.Wait()
			// The same server often answers on several of its addresses.
			seen := map[string]bool{}
			for _, s := range results {
				if s != nil && !seen[s.ID] {
					seen[s.ID] = true
					mu.Lock()
					found = append(found, s)
					mu.Unlock()
				}
			}
		}()
	}
	wg.Wait()
	sort.Slice(found, func(i, j int) bool {
		if found[i].Name != found[j].Name {
			return found[i].Name < found[j].Name
		}
		return found[i].URL < found[j].URL
	})
	return found
}

// parseAddress accepts what people type with a TV remote, such as "nas",
// "nas:8096", "100.64.0.1" or "https://jellyfin.example.com/media", and
// returns the addresses to try.
func parseAddress(s string) ([]*url.URL, error) {
	s = strings.TrimSpace(s)
	hasScheme := strings.Contains(s, "://")
	if !hasScheme {
		s = "http://" + s
	}
	u, err := url.Parse(s)
	if err != nil || u.Hostname() == "" || (u.Scheme != "http" && u.Scheme != "https") {
		return nil, errors.New("that is not a valid address")
	}
	base := &url.URL{Scheme: u.Scheme, Host: u.Host, Path: strings.TrimRight(u.Path, "/")}
	// People paste the address from the browser.
	base.Path = strings.TrimSuffix(base.Path, "/web/index.html")
	base.Path = strings.TrimSuffix(base.Path, "/web")
	if hasScheme || u.Port() != "" {
		return []*url.URL{base}, nil
	}
	host := u.Hostname()
	if strings.Contains(host, ":") {
		host = "[" + host + "]"
	}
	jelly, https := *base, *base
	jelly.Host = host + ":8096"
	https.Scheme = "https"
	return []*url.URL{&jelly, &https, base}, nil
}
