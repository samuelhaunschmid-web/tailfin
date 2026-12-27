#!/usr/bin/env bash
# Runs the phone app's tests, with a stand-in for an LG TV. Needs Docker and
# dist/Tailfin-<version>.ipk from ../build.sh.
#
# To include installing over ADB, name an Android emulator's port, a key file
# to make, and an APK: TEST_ADB_PORT, TEST_ADB_KEY, TEST_APK. The emulator asks
# for permission on its screen.
set -euo pipefail
cd "$(dirname "$0")/.."
ipk=dist/Tailfin-$(cat VERSION).ipk
[[ -f $ipk ]] || { echo "run ./build.sh first" >&2; exit 1; }
docker build -q -t tailfin-lg-tv phone/test/lg-tv >/dev/null
docker build -q -t tailfin-android - < tools/maui.Dockerfile >/dev/null
tv=$(docker run -d --rm tailfin-lg-tv)
trap 'docker rm -f "$tv" >/dev/null' EXIT
address=$(docker inspect -f '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' "$tv")
TEST_LG_TV=$address TEST_IPK=/src/$ipk tools/maui.sh "dotnet test Apps2Samsung.Core.Tests -v q $*"
