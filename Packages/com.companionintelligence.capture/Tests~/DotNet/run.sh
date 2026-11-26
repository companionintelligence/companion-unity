#!/bin/sh
# Runs the capture package's engine-free tests outside Unity: ./run.sh [filter]
set -e
cd "$(dirname "$0")"
exec dotnet run --project Companion.Capture.Tests.csproj -- "$@"
