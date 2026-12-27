#!/usr/bin/env bash
# Runs a command in phone/ in a container with .NET 10, its Android workload,
# Java and this computer's Android SDK. Needs ANDROID_HOME with platform 36.
set -euo pipefail
cd "$(dirname "$0")/.."
sdk=${ANDROID_HOME:-$HOME/Android/Sdk}
image=tailfin-android
docker image inspect $image >/dev/null 2>&1 || docker build -t $image - < tools/maui.Dockerfile
mkdir -p build/phone-home
# Tests get their settings from TEST_*.
exec docker run --rm -u "$(id -u):$(id -g)" \
  -e TEST_LG_TV -e TEST_IPK -e TEST_ADB_PORT -e TEST_ADB_KEY -e TEST_APK \
  -e HOME=/home/build -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 \
  -v "$PWD/build/phone-home:/home/build" -v "$sdk:/sdk:ro" -v "$PWD:/src" ${PHONE_KEYS:+-v "$PHONE_KEYS:/keys"} \
  -e AndroidSdkDirectory=/sdk -w /src/phone $image bash -c "$1"
