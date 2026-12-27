#!/usr/bin/env bash
# Builds the TV packages: dist/Tailfin-<version>.wgt for Samsung and .ipk for
# LG. The phone app that installs them is built by phone/build.sh. Needs only Docker, curl and Python 3.
#
#   ./build.sh              for TVs (32- and 64-bit ARM)
#   ./build.sh --emulator   also runs on Samsung's TV emulators (x86)
#   ./build.sh --test       runs the tests first
set -euo pipefail
cd "$(dirname "$0")"

VERSION=$(cat VERSION)
# Jellyfin's web client, from the official server download.
JELLYFIN=12.4
JELLYFIN_SHA256=b9009d5ef71191fabc20fd5bca73ae49ff9388d777c2b8fa372dd540abf7846c

arches=(armv7 arm64)
run_tests=
for arg in "$@"; do
  case $arg in
    --emulator) arches+=(x86_64 x86) ;;
    --test) run_tests=1 ;;
    *) echo "unknown option $arg" >&2; exit 2 ;;
  esac
done

# The service tests run the engine here.
if [[ $run_tests && " ${arches[*]} " != *" x86_64 "* ]]; then
  echo "--test needs --emulator" >&2
  exit 2
fi

# Parts of Tailscale that make no sense in a TV app.
omit=(aws bird capture clientupdate completion desktop_sessions drive iptables kube networkmanager
      relayserver resolved ssh synology systray taildrop tap tpm wakeonlan webclient)
tags=$(printf 'ts_omit_%s,' "${omit[@]}")

mkdir -p build/engine build/cache

web=build/cache/jellyfin-web-$JELLYFIN
if [[ ! -d $web ]]; then
  echo "== Jellyfin web client $JELLYFIN (300 MB download, once)"
  tgz=build/cache/jellyfin_$JELLYFIN.tar.gz
  curl -fL --retry 3 -o "$tgz" \
    "https://repo.jellyfin.org/files/server/portable/stable/v$JELLYFIN/any/jellyfin_$JELLYFIN.tar.gz"
  echo "$JELLYFIN_SHA256  $tgz" | sha256sum -c -
  rm -rf "$web.tmp" && mkdir "$web.tmp"
  tar xzf "$tgz" -C "$web.tmp" --strip-components=2 jellyfin/jellyfin-web
  mv "$web.tmp" "$web"
  rm "$tgz"
fi

echo "== Engine"
pids=()
for arch in "${arches[@]}"; do
  case $arch in
    armv7) export GOARCH=arm GOARM=7 ;;
    arm64) export GOARCH=arm64 ;;
    x86_64) export GOARCH=amd64 ;;
    x86) export GOARCH=386 ;;
  esac
  GOOS=linux tools/go.sh go build -trimpath -buildvcs=false -tags "$tags" \
    -ldflags "-s -w -X main.version=$VERSION" -o "../build/engine/engine-$arch" . &
  pids+=($!)
done
unset GOARCH GOARM
for pid in "${pids[@]}"; do wait "$pid"; done
tools/go.sh sh ../tools/licenses.sh "$tags" > build/engine/LICENSES.txt

if [[ $run_tests ]]; then
  echo "== Tests"
  # Tailscale's test helpers need its ssh feature.
  tools/go.sh go test -tags "${tags/ts_omit_ssh,/}" ./...
  tools/dotnet.sh 'cd test && dotnet run -- /engine'
  docker run --rm -v "$PWD:/src:ro" node:22-bookworm-slim node /src/webos/test/supervisor.js /src/build/engine/engine-x86_64
fi

echo "== Service"
tools/dotnet.sh 'dotnet build Service.csproj -c Release -v q -o /out'

echo "== Package"
python3 tools/package.py "$VERSION" "$web" "${arches[@]}"
