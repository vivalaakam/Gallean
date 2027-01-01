#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
if [[ -z "${JAVA_HOME:-}" ]]; then
  for candidate in \
    /opt/homebrew/opt/openjdk@21/libexec/openjdk.jdk/Contents/Home \
    /opt/homebrew/opt/openjdk@25/libexec/openjdk.jdk/Contents/Home
  do
    if [[ -x "$candidate/bin/java" ]]; then
      JAVA_HOME="$candidate"
      break
    fi
  done
fi

if [[ -z "${JAVA_HOME:-}" || ! -x "$JAVA_HOME/bin/java" ]]; then
  echo "Android builds need JDK 21, 22, 23, 24, or 25. Install one with: brew install openjdk@21" >&2
  exit 1
fi
export JAVA_HOME
export ANDROID_HOME="${ANDROID_HOME:-$HOME/Library/Android/sdk}"
export ANDROID_SDK_ROOT="$ANDROID_HOME"
export PATH="$JAVA_HOME/bin:$ANDROID_HOME/platform-tools:$PATH"

PROJECT="$ROOT/src/Gallean.Client.Android/Gallean.Client.Android.csproj"
PACKAGE=org.gallean.client
ACTIVITY=org.gallean.client.MainActivity
ADB="$ANDROID_HOME/platform-tools/adb"
ASSET_SRC="${GALLEAN_ASSET_PACK:-$HOME/Downloads/assets.galleanpack}"
REMOTE_DIR=/sdcard/Gallean
REMOTE_ASSET="$REMOTE_DIR/Assets/assets.galleanpack"

require_device() {
  local serial
  serial="$("$ADB" devices | awk 'NR>1 && $2=="device" { print $1; exit }')"
  if [[ -z "${serial}" ]]; then
    echo "No authorized Android device. Connect the RG Slide, enable USB debugging, and accept the prompt." >&2
    "$ADB" devices -l >&2 || true
    exit 1
  fi
}

cmd_build() {
  dotnet build "$PROJECT" -c Debug
}

cmd_install() {
  require_device
  dotnet build "$PROJECT" -c Debug -t:Install
}

cmd_appops() {
  require_device
  "$ADB" shell appops set "$PACKAGE" MANAGE_EXTERNAL_STORAGE allow
}

cmd_assets() {
  require_device
  if [[ ! -f "$ASSET_SRC" ]]; then
    echo "Asset pack not found: $ASSET_SRC" >&2
    exit 1
  fi

  local local_size remote_size
  local_size="$(stat -f %z "$ASSET_SRC")"
  "$ADB" shell mkdir -p "$REMOTE_DIR/Assets" "$REMOTE_DIR/Saves" "$REMOTE_DIR/Logs" "$REMOTE_DIR/Leaders" "$REMOTE_DIR/Scenarios" "$REMOTE_DIR/Downloads"
  remote_size="$("$ADB" shell stat -c %s "$REMOTE_ASSET" 2>/dev/null || true)"
  remote_size="${remote_size//$'\r'/}"
  remote_size="${remote_size// /}"

  if [[ "$remote_size" == "$local_size" ]]; then
    echo "Asset pack already on device ($local_size bytes): $REMOTE_ASSET"
    return 0
  fi

  echo "Pushing $ASSET_SRC ($local_size bytes) to $REMOTE_ASSET"
  "$ADB" push "$ASSET_SRC" "$REMOTE_ASSET.partial"
  "$ADB" shell mv "$REMOTE_ASSET.partial" "$REMOTE_ASSET"
}

cmd_launch() {
  require_device
  "$ADB" shell am start -n "$PACKAGE/$ACTIVITY"
}

cmd_log() {
  require_device
  "$ADB" logcat -s Gallean
}

usage() {
  echo "usage: android.sh build|install|appops|assets|launch|log|all" >&2
  exit 2
}

command="${1:-}"
case "$command" in
  build) cmd_build ;;
  install) cmd_install ;;
  appops) cmd_appops ;;
  assets) cmd_assets ;;
  launch) cmd_launch ;;
  log) cmd_log ;;
  all)
    cmd_build
    cmd_install
    cmd_appops
    cmd_assets
    cmd_launch
    ;;
  *) usage ;;
esac
