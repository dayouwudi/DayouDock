#!/usr/bin/env bash
# Session shells here start with a Windows-formatted PATH (semicolon separated),
# which bash cannot search. Rebuild a POSIX PATH, then run the command.
# Usage: /bin/bash tools/wp.sh <command...>
export PATH="/usr/bin:/mingw64/bin:/ucrt64/bin:$(/usr/bin/cygpath -p -u "$PATH")"
exec "$@"
