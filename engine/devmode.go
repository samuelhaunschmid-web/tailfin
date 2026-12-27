package main

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"os"
	"strings"
	"time"
)

const lgRenewURL = "https://developer.lge.com/secure/ResetDevModeSession.dev"

// keepDevMode extends the LG TV's Developer Mode session, now and once a day.
// The TV deletes the app when the session's 1000 hours are over. The phone app
// puts the session's token in file.
func keepDevMode(ctx context.Context, file string, logs *logRing) {
	for {
		wait := 24 * time.Hour
		if token, err := os.ReadFile(file); err != nil {
			logs.Printf("developer mode: no session to extend: %v", err)
		} else if err := renewDevMode(ctx, lgRenewURL, strings.TrimSpace(string(token))); err != nil {
			logs.Printf("developer mode: not extended: %v", err)
			wait = time.Hour
		} else {
			logs.Printf("developer mode: extended")
		}
		select {
		case <-ctx.Done():
			return
		case <-time.After(wait):
		}
	}
}

func renewDevMode(ctx context.Context, address, token string) error {
	ctx, cancel := context.WithTimeout(ctx, 30*time.Second)
	defer cancel()
	req, err := http.NewRequestWithContext(ctx, "GET", address+"?sessionToken="+url.QueryEscape(token), nil)
	if err != nil {
		return err
	}
	resp, err := http.DefaultClient.Do(req)
	if err != nil {
		// Its text has the address, and that has the token.
		if u := (*url.Error)(nil); errors.As(err, &u) {
			err = u.Err
		}
		return err
	}
	defer resp.Body.Close()
	var answer struct{ Result, ErrorMsg string }
	if err := json.NewDecoder(io.LimitReader(resp.Body, 64<<10)).Decode(&answer); err != nil {
		return fmt.Errorf("%s: %w", resp.Status, err)
	}
	if answer.Result != "success" {
		return fmt.Errorf("LG said %q", answer.ErrorMsg)
	}
	return nil
}
