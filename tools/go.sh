#!/usr/bin/env bash
# Runs the pinned Go toolchain in Docker, in engine/, with a cached GOPATH.
# Usage: tools/go.sh go test ./...
set -euo pipefail
root=$(cd "$(dirname "$0")/.." && pwd)
mkdir -p "$root/build/cache/go"
exec docker run --rm -u "$(id -u):$(id -g)" \
  -e HOME=/tmp -e GOPATH=/cache/path -e GOCACHE=/cache/build -e GOFLAGS=-modcacherw -e CGO_ENABLED=0 \
  -e GOOS -e GOARCH -e GOARM \
  -v "$root/build/cache/go:/cache" -v "$root:/repo" -w /repo/engine \
  golang:1.27.5-bookworm "$@"
