#!/usr/bin/env bash
set -euo pipefail

# Bash defers trapped signals until a foreground command exits. In particular,
# let the bootstrap SDK finish writing before cleanup, then skip the helper.
trap 'exit 130' INT TERM HUP

cd -- "$(dirname -- "${BASH_SOURCE[0]}")"

if ! command -v dotnet >/dev/null 2>&1; then
    printf '%s\n' 'dotnet was not found. Install a compatible .NET SDK as specified in global.json and add it to PATH. See README.md: Installation and quick start.' >&2
    exit 1
fi

dotnet --version || {
    status=$?
    printf '%s\n' 'Install a compatible .NET SDK as specified in global.json (newer stable feature bands and patches within the same major/minor version are accepted). See README.md: Installation and quick start.' >&2
    exit "$status"
}

temp_root=$(cd -P -- "${TMPDIR:-/tmp}" && pwd -P)
bootstrap=
cleanup() {
    trap '' INT TERM HUP
    if [[ -n $bootstrap ]]; then
        rm -rf -- "$bootstrap" || printf "Helper cleanup failed at %s\n" "$bootstrap" >&2
    fi
}
trap cleanup EXIT
bootstrap=$(mktemp -d "$temp_root/tautick-helper-XXXXXXXXXX")
# MSBuild imports environment variables as properties. Limit only the SDK
# process so Git, the helper and Desktop still see the caller's environment.
(
    shopt -s nocasematch
    mapfile -t allowed < scripts/BuildHelper/sdk-environment.txt
    while IFS= read -r name; do
        for pattern in "${allowed[@]}"; do
            [[ $name == ${pattern%$'\r'} ]] && continue 2
        done
        export -n "$name"
    done < <(compgen -e)
    exec dotnet build scripts/BuildHelper -c Debug --artifacts-path "$bootstrap" -noAutoResponse --nologo -v:q
)

# The long-running helper handles TERM itself. Remember signals across the
# fork and PID assignment, then forward once and reap even if wait was interrupted.
cancel_helper() {
    trap '' INT TERM HUP
    if [[ $(jobs -pr %+ 2>/dev/null) == "$helper" ]]; then
        kill -TERM "$helper" 2>/dev/null || true
    fi
    wait "$helper" || true
    exit 130
}
cancelled=0
trap 'cancelled=1' INT TERM HUP
dotnet "$bootstrap/bin/BuildHelper/debug/BuildHelper.dll" "$@" <&0 &
helper=$!
trap cancel_helper INT TERM HUP
if ((cancelled)); then cancel_helper; fi
wait "$helper"
