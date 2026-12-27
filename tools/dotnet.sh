#!/usr/bin/env bash
# Runs a shell command with the .NET SDK in Docker, on a scratch copy of
# service/ (so that bin/ and obj/ stay out of the repository). Results go to
# /out, which is build/service/.
# Usage: tools/dotnet.sh 'dotnet build ... -o /out'
set -euo pipefail
root=$(cd "$(dirname "$0")/.." && pwd)
mkdir -p "$root/build/service"
# Root inside the container: the SDK's locks fail for a user it doesn't know.
exec docker run --rm -e NUGET_PACKAGES=/nuget -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 \
  -v tailfin-nuget:/nuget -v "$root/service:/service:ro" -v "$root/build/engine:/engine:ro" \
  -v "$root/build/service:/out" mcr.microsoft.com/dotnet/sdk:8.0 \
  sh -c "trap 'chown -R $(id -u):$(id -g) /out' EXIT; cp -r /service /tmp/service && cd /tmp/service && $1"
