#!/usr/bin/env bash
# Runs the user-profile .NET SDK with the session PATH fixed.
# Usage: /bin/bash tools/dn build|publish|run ... <args>
export PATH="/usr/bin:/mingw64/bin:/ucrt64/bin:$(/usr/bin/cygpath -p -u "$PATH")"
export DOTNET_ROOT="$(cygpath -w "$USERPROFILE/.dotnet")"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
exec "$USERPROFILE/.dotnet/dotnet.exe" "$@"
