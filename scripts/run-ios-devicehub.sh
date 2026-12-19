#!/usr/bin/env bash
#
# Build and run Ohrbob.App.iOS in an iPhone simulator, shown in Xcode's Device
# Hub (or the legacy Simulator.app on older Xcode releases).
#
#   ./scripts/run-ios-devicehub.sh
#       Build the Debug simulator app and run it on the first available iPhone.
#
#   ./scripts/run-ios-devicehub.sh "iPhone 17 Pro"
#       Pick a simulator by name or UDID (OHRBOB_IOS_DEVICE also works).
#
#   ./scripts/run-ios-devicehub.sh --list
#       Show the available iPhone simulators and exit.
#
#   ./scripts/run-ios-devicehub.sh --no-build
#       Reuse the last simulator build instead of rebuilding it.
#
#   ./scripts/run-ios-devicehub.sh --device "iPhone 17 Pro" \
#       --url 'ohrbob://connect?server=https://example.com&token=…'
#       Launch the app and then send a deep link to it.
#
# Notes:
#   * Xcode 27 replaces Simulator.app with DeviceHub.app. We open the device
#     with the devices://device/open?id=<udid> URL, which is what Xcode itself
#     uses; older Xcodes fall back to Simulator.app -CurrentDeviceUDID.
#   * `xcrun simctl bootstatus <udid> -b` boots the device if needed and waits
#     for SpringBoard, so a cold simulator works as well.
#   * The simulator build is Debug and does not need a signing identity. A
#     physical iPhone needs a provisioning profile and is not handled here.
set -euo pipefail

DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PROJECT="$DIR/Ohrbob.App.iOS/Ohrbob.App.iOS.csproj"
TFM="net10.0-ios"

usage() {
    sed -n '2,29p' "$0" | sed 's/^# \{0,1\}//'
}

die() {
    echo "error: $*" >&2
    exit 1
}

DEVICE_ARG="${OHRBOB_IOS_DEVICE:-}"
URL=""
BUILD=1
LIST=0

while [ "$#" -gt 0 ]; do
    case "$1" in
        --list) LIST=1; shift ;;
        --device|-d)
            [ "$#" -ge 2 ] || die "$1 needs a device name or UDID"
            DEVICE_ARG="$2"; shift 2 ;;
        --url|-u)
            [ "$#" -ge 2 ] || die "$1 needs a URL"
            URL="$2"; shift 2 ;;
        --no-build) BUILD=0; shift ;;
        -h|--help) usage; exit 0 ;;
        --*) die "unknown option: $1 (try --help)" ;;
        *) DEVICE_ARG="$1"; shift ;;
    esac
done

command -v xcrun >/dev/null 2>&1 || die "xcrun not found; install Xcode"
command -v dotnet >/dev/null 2>&1 || die "dotnet not found"

if ! DEVICES_JSON="$(xcrun simctl list devices available -j)"; then
    echo "error: xcrun simctl could not reach CoreSimulator." >&2
    echo "       Open Device Hub (Xcode > Open Developer Tool > Device Hub) once, then retry." >&2
    exit 1
fi

if [ "$LIST" = "1" ]; then
    printf '%s' "$DEVICES_JSON" | python3 -c '
import json, sys

try:
    data = json.load(sys.stdin)
except Exception as exc:
    print(f"error: could not parse simctl output: {exc}", file=sys.stderr)
    sys.exit(2)
rows = []
for runtime, items in data.get("devices", {}).items():
    label = runtime.rsplit(".", 1)[-1].replace("iOS-", "iOS ").replace("-", ".")
    for item in items:
        if item.get("isAvailable") is False:
            continue
        name = item.get("name", "")
        if name.startswith("iPhone"):
            rows.append((name, item.get("udid", ""), item.get("state", "Unknown"), label))
if not rows:
    print("No available iPhone simulators.")
    sys.exit(4)
for name, udid, state, label in rows:
    print(f"{name:<28} {udid:<38} {state:<10} {label}")
' || exit $?
    exit 0
fi

SELECTED="$(printf '%s' "$DEVICES_JSON" | python3 -c '
import json, sys

requested = sys.argv[1] if len(sys.argv) > 1 else ""
try:
    data = json.load(sys.stdin)
except Exception as exc:
    print(f"error: could not parse simctl output: {exc}", file=sys.stderr)
    sys.exit(2)
devices = []
for runtime, items in data.get("devices", {}).items():
    label = runtime.rsplit(".", 1)[-1].replace("iOS-", "iOS ").replace("-", ".")
    for item in items:
        if item.get("isAvailable") is False:
            continue
        name = item.get("name", "")
        if not name.startswith("iPhone"):
            continue
        devices.append({
            "name": name,
            "udid": item.get("udid", ""),
            "state": item.get("state", "Unknown"),
            "runtime": label,
        })

if not devices:
    print("error: no available iPhone simulator. Open Device Hub and create one.", file=sys.stderr)
    sys.exit(4)

if requested:
    matches = [d for d in devices
               if requested == d["udid"] or requested.lower() == d["name"].lower()]
    if not matches:
        matches = [d for d in devices if requested.lower() in d["name"].lower()]
    if not matches:
        names = ", ".join(sorted({d["name"] for d in devices}))
        print(f"error: no available iPhone simulator matches {requested!r}.", file=sys.stderr)
        print(f"Available: {names}", file=sys.stderr)
        sys.exit(3)
else:
    matches = devices

booted = [d for d in matches if d["state"] == "Booted"]
chosen = booted[0] if booted else matches[0]
print("\t".join([chosen["name"], chosen["udid"], chosen["state"], chosen["runtime"]]))
' "$DEVICE_ARG")" || exit $?

IFS=$'\t' read -r DEVICE_NAME DEVICE_UDID DEVICE_STATE DEVICE_RUNTIME <<< "$SELECTED"
[ -n "${DEVICE_UDID:-}" ] || die "could not select a simulator"

echo "=> Using ${DEVICE_NAME} (${DEVICE_RUNTIME}, ${DEVICE_STATE})"

case "$(uname -m)" in
    arm64) RID="iossimulator-arm64" ;;
    *) RID="iossimulator-x64" ;;
esac

if [ "$BUILD" = "1" ]; then
    echo "=> Building the iOS simulator app (${RID})..."
    # The simulator runtime dylibs carry secure timestamps; allow replacement
    # signatures without requiring the timestamp server (whose clock check can
    # fail on a clean build).
    dotnet build "$PROJECT" -c Debug -p:RuntimeIdentifier="$RID" \
        -p:CodesignExtraArgs="--timestamp=none"
fi

APP_DIR="$DIR/Ohrbob.App.iOS/bin/Debug/$TFM/$RID"
APP="$(find "$APP_DIR" -maxdepth 1 -name '*.app' -type d 2>/dev/null | head -n1 || true)"
[ -n "$APP" ] || die "no simulator .app in $APP_DIR; run without --no-build"
[ -d "$APP" ] || die "$APP is not a directory"

BUNDLE_ID="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' "$APP/Info.plist" 2>/dev/null || true)"
[ -n "$BUNDLE_ID" ] || die "could not read CFBundleIdentifier from $APP/Info.plist"

DEVELOPER_DIR="$(xcode-select -p 2>/dev/null || true)"
[ -n "$DEVELOPER_DIR" ] || die "xcode-select -p failed; install Xcode and select it"
SIMULATOR_APP="$DEVELOPER_DIR/Applications/Simulator.app"
DEVICE_HUB_APP="$(cd "$DEVELOPER_DIR/.." && pwd)/Applications/DeviceHub.app"

open_simulator_window() {
    if [ -d "$SIMULATOR_APP" ]; then
        open "$SIMULATOR_APP" --args -CurrentDeviceUDID "$DEVICE_UDID" >/dev/null 2>&1 || true
    elif [ -d "$DEVICE_HUB_APP" ]; then
        open "devices://device/open?id=$DEVICE_UDID" >/dev/null 2>&1 \
            || open "$DEVICE_HUB_APP" >/dev/null 2>&1 || true
    else
        echo "warning: neither Simulator.app nor DeviceHub.app found; the simulator will run headless." >&2
    fi
}

open_simulator_window

echo "=> Booting ${DEVICE_NAME}..."
xcrun simctl bootstatus "$DEVICE_UDID" -b

echo "=> Installing $(basename "$APP")..."
xcrun simctl install "$DEVICE_UDID" "$APP"

xcrun simctl terminate "$DEVICE_UDID" "$BUNDLE_ID" >/dev/null 2>&1 || true
echo "=> Launching $BUNDLE_ID..."
xcrun simctl launch "$DEVICE_UDID" "$BUNDLE_ID"

if [ -n "$URL" ]; then
    sleep 1
    echo "=> Opening $URL"
    xcrun simctl openurl "$DEVICE_UDID" "$URL"
fi

# Bring the simulator window back to the front after the build/install output.
open_simulator_window

echo "=> Ohrbob is running on ${DEVICE_NAME}."
