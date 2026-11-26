#!/bin/sh
# Runs the perception package's engine-free tests outside Unity: ./run.sh [filter]
set -e
cd "$(dirname "$0")"
COMPANION_PERCEPTION_PACKAGE="$(cd ../.. && pwd)" exec dotnet run --project Companion.Perception.Tests.csproj -- "$@"
