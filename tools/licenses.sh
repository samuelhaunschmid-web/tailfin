#!/bin/sh
# Prints the licences of Go and of every module linked into the engine.
# Runs in the Go container: tools/go.sh sh ../tools/licenses.sh <build tags>
set -eu
echo "Go"; echo; cat /usr/local/go/LICENSE
GOOS=linux GOARCH=arm64 go list -deps -tags "$1" \
  -f '{{with .Module}}{{if not .Main}}{{.Path}} {{.Version}} {{.Dir}}{{end}}{{end}}' . | sort -u |
while read -r path version dir; do
  printf '\n\n======== %s %s\n\n' "$path" "$version"
  found=
  for f in "$dir"/LICEN[SC]E* "$dir"/COPYING* "$dir"/NOTICE* "$dir"/PATENTS*; do
    [ -f "$f" ] && { cat "$f"; found=1; }
  done
  [ "$found" ] || { echo "no licence found for $path" >&2; exit 1; }
done
