#!/usr/bin/env bash
set -euo pipefail

ip="${1:-}"

if [[ ! "$ip" =~ ^([0-9]{1,3}\.){3}[0-9]{1,3}$ ]]; then
    echo "usage: just thor-armada <ipv4>" >&2
    exit 2
fi

IFS=. read -r o1 o2 o3 o4 <<<"$ip"
for octet in "$o1" "$o2" "$o3" "$o4"; do
    if ((octet > 255)); then
        echo "usage: just thor-armada <ipv4>" >&2
        exit 2
    fi
done

root="$(cd "$(dirname "$0")/.." && pwd)"
cd "$root"

ssh_base=(
    -i "$HOME/.ssh/id_ed25519"
    -o BatchMode=yes
    -o StrictHostKeyChecking=no
    -o UserKnownHostsFile=/dev/null
    -o LogLevel=ERROR
)
ssh_cmd=(ssh "${ssh_base[@]}" -o ConnectTimeout=5 -o ServerAliveInterval=15 -o ServerAliveCountMax=4)
remote="armada@${ip}"
publish="$root/src/Gallean.Client.Linux/bin/Release/net11.0/linux-arm64/publish"

# macOS ships openrsync (no --info=progress2); use Homebrew rsync 3.x when present.
rsync_bin="$(command -v rsync)"
if ! "$rsync_bin" --info=progress2 /dev/null / >/dev/null 2>&1 && [[ -x /opt/homebrew/bin/rsync ]]; then
    rsync_bin=/opt/homebrew/bin/rsync
fi

echo "checking ${remote}"
arch=""
for attempt in 1 2 3 4 5 6 7 8; do
    if ping -c 1 -t 2 "$ip" >/dev/null && arch="$("${ssh_cmd[@]}" "$remote" 'uname -m' 2>/dev/null)"; then
        break
    fi
    echo "device attempt ${attempt} failed" >&2
    arch=""
    sleep 10
done
if [[ "$arch" != "aarch64" ]]; then
    echo "expected aarch64, got ${arch:-no answer}" >&2
    exit 1
fi

ssh_try() {
    local attempt output status
    for attempt in 1 2 3 4 5 6 7 8; do
        set +e
        output="$("${ssh_cmd[@]}" "$remote" "$@" 2>&1)"
        status=$?
        set -e
        if ((status == 0)); then
            printf '%s\n' "$output"
            return 0
        fi
        echo "ssh attempt ${attempt} failed" >&2
        sleep 10
    done
    printf '%s\n' "$output" >&2
    return 1
}

if [[ "${THOR_SKIP_PUBLISH:-}" == 1 ]]; then
    echo "reusing existing publish"
else
echo "publishing linux-arm64"
podman run --rm --platform linux/arm64 \
    -v "$root":/src -w /src \
    -v "$HOME/.nuget/packages":/root/.nuget/packages \
    -e NUGET_PACKAGES=/root/.nuget/packages \
    -e DEBIAN_FRONTEND=noninteractive \
    mcr.microsoft.com/dotnet/sdk:11.0 \
    bash -lc 'apt-get update -qq && apt-get install -y -qq clang zlib1g-dev lld &&
        dotnet publish src/Gallean.Client.Linux/Gallean.Client.Linux.csproj -c Release \
            -p:CreatePackage=false -p:IlcSingleThreaded=true -p:IlcUseServerGc=false'
fi

if ! file "$publish/Gallean" | grep -q 'ARM aarch64'; then
    echo "publish did not produce an arm64 Gallean binary" >&2
    exit 1
fi

echo "stopping Gallean on the device"
ssh_try 'pkill -x Gallean || true; sleep 1; if pgrep -x Gallean >/dev/null; then kill -9 $(pgrep -x Gallean); fi'
ssh_try 'mkdir -p "$HOME/Games/Gallean-arm64" "$HOME/Games/.gallean-new"'

home="$(ssh_try 'printf %s "$HOME"')"
echo "syncing to ${home}/Games/Gallean-arm64"
synced=0
for attempt in 1 2 3 4 5 6 7 8; do
    if "$rsync_bin" -a --partial --timeout=60 --info=progress2 \
        --exclude .DS_Store \
        --exclude '*.pdb' \
        --exclude '*.dbg' \
        --exclude Assets \
        --exclude '*.galleanpack' \
        -e "ssh ${ssh_base[*]} -o ServerAliveInterval=15 -o ServerAliveCountMax=4" \
        "$publish/" "${remote}:${home}/Games/.gallean-new/"; then
        synced=1
        break
    fi
    echo "rsync attempt ${attempt} failed" >&2
    sleep 15
done

if ((synced != 1)); then
    echo "rsync failed" >&2
    exit 1
fi

ssh_try 'set -eu
dest="$HOME/Games/Gallean-arm64"
stage="$HOME/Games/.gallean-new"
find "$stage" -mindepth 1 -maxdepth 1 ! -name Assets ! -name "*.galleanpack" -exec cp -a {} "$dest/" \;
chmod +x "$dest/Gallean"
rm -rf "$stage"'

local_hash="$(shasum -a 256 "$publish/Gallean" | awk '{print $1}')"
remote_hash="$(ssh_try 'sha256sum "$HOME/Games/Gallean-arm64/Gallean"' | awk '{print $1}')"
if [[ "$local_hash" != "$remote_hash" ]]; then
    echo "hash mismatch local=${local_hash} remote=${remote_hash}" >&2
    exit 1
fi

echo "binary ${local_hash}"
echo "smoke"
smoke=""
smoke_status=0
for attempt in 1 2 3 4 5 6 7 8; do
    set +e
    smoke="$("${ssh_cmd[@]}" "$remote" 'cd "$HOME/Games/Gallean-arm64" && env -u DISPLAY timeout -k 2 8 ./Gallean' 2>&1)"
    smoke_status=$?
    set -e
    if grep -q 'XOpenDisplay failed' <<<"$smoke" || ((smoke_status != 255)); then
        break
    fi
    echo "ssh attempt ${attempt} failed" >&2
    sleep 10
done

echo "installed ${local_hash} on ${remote}"
