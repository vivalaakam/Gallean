#!/usr/bin/env bash
# Sync an asset pack (*.galleanpack) to a Thor device.
#
# Usage: just thor-armada-assets <ipv4> [src]
#   src defaults to THOR_ASSETS_SRC, then $HOME/Downloads/assets.galleanpack.
# Skips the transfer when the remote copy already has the same sha256 hash.
set -euo pipefail

ip="${1:-}"
src="${2:-${THOR_ASSETS_SRC:-$HOME/Downloads/assets.galleanpack}}"

if [[ ! "$ip" =~ ^([0-9]{1,3}\.){3}[0-9]{1,3}$ ]]; then
    echo "usage: just thor-armada-assets <ipv4> [src]" >&2
    exit 2
fi

IFS=. read -r o1 o2 o3 o4 <<<"$ip"
for octet in "$o1" "$o2" "$o3" "$o4"; do
    if ((octet > 255)); then
        echo "usage: just thor-armada-assets <ipv4> [src]" >&2
        exit 2
    fi
done

if [[ ! -f "$src" ]]; then
    echo "asset pack not found: $src (pass as 2nd arg or THOR_ASSETS_SRC=<path>)" >&2
    exit 1
fi
src="$(cd "$(dirname "$src")" && pwd)/$(basename "$src")"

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

name="$(basename "$src")"
dest_dir="Games/Gallean-arm64/Assets"
local_hash="$(shasum -a 256 "$src" | awk '{print $1}')"

remote_hash="$(ssh_try "sha256sum \"\$HOME/$dest_dir/$name\" 2>/dev/null || true" | awk 'NF {print $1}')"
if [[ -n "$remote_hash" && "$remote_hash" == "$local_hash" ]]; then
    echo "asset pack ${local_hash} already installed on ${remote} — skipping transfer"
    exit 0
fi

# macOS ships openrsync (no --info=progress2); use Homebrew rsync 3.x when present.
rsync_bin="$(command -v rsync)"
if ! "$rsync_bin" --info=progress2 /dev/null / >/dev/null 2>&1 && [[ -x /opt/homebrew/bin/rsync ]]; then
    rsync_bin=/opt/homebrew/bin/rsync
fi

echo "stopping Gallean on the device"
ssh_try 'pkill -x Gallean || true; sleep 1; if pgrep -x Gallean >/dev/null; then kill -9 $(pgrep -x Gallean); fi'

home="$(ssh_try 'printf %s "$HOME"')"
size="$(du -h "$src" | cut -f1 | tr -d ' ')"
if [[ -n "$remote_hash" ]]; then
    echo "syncing $name ($size, hash changed: ${remote_hash:0:12} → ${local_hash:0:12}) to ${home}/${dest_dir}"
else
    echo "syncing $name ($size) to ${home}/${dest_dir}"
fi

synced=0
for attempt in 1 2 3 4 5 6 7 8; do
    if "$rsync_bin" --partial --inplace --timeout=120 --info=progress2 \
        -e "ssh ${ssh_base[*]} -o ServerAliveInterval=15 -o ServerAliveCountMax=4" \
        "$src" "${remote}:${home}/${dest_dir}/${name}"; then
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

remote_hash="$(ssh_try "sha256sum \"\$HOME/$dest_dir/$name\"" | awk 'NF {print $1}')"
if [[ "$local_hash" != "$remote_hash" ]]; then
    echo "hash mismatch local=${local_hash} remote=${remote_hash}" >&2
    exit 1
fi

echo "asset pack ${local_hash}"
echo "installed $name on ${remote}"
