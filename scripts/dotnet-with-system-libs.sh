#!/usr/bin/env bash
set -euo pipefail

if [[ $# -eq 0 ]]; then
    echo "Usage: $0 <command> [arguments...]" >&2
    exit 2
fi

unset LD_LIBRARY_PATH DOTNET_SYSTEM_GLOBALIZATION_INVARIANT
exec "$@"
