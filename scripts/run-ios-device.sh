#!/usr/bin/env bash
#
# Build, sign, install and launch Ohrbob.App.iOS on a physical, connected
# iPhone using an Apple Development signing identity and provisioning profile
# previously created by Xcode (see below).
#
#   ./scripts/run-ios-device.sh
#       Use the newest provisioning profile for org.ohrbob.app and its
#       provisioned device, build, install and launch.
#
#   ./scripts/run-ios-device.sh --device <udid-or-name>
#       Pick a specific iPhone (also OHRBOB_IOS_DEVICE).
#
#   ./scripts/run-ios-device.sh --profile <uuid-or-path>
#       Pick a specific provisioning profile (also OHRBOB_IOS_PROVISION).
#
#   ./scripts/run-ios-device.sh --no-build
#       Reuse the last signed ios-arm64 .app instead of rebuilding it.
#
#   ./scripts/run-ios-device.sh --console
#       Stay attached to the app's stdout/stderr after launch (useful for
#       diagnosing startup crashes or a black screen; Ctrl-C detaches).
#
#   ./scripts/run-ios-device.sh --logs
#       After launching, copy the app's log file from the device to
#       logs/ios-device-app.log and print it (combine with --no-build to skip
#       rebuilding).
#
# Prerequisites (one-time, in the Xcode GUI):
#   * Add your Apple ID under Xcode > Settings > Accounts.
#   * Open a minimal iOS app project whose bundle id is org.ohrbob.app
#     (the temporary SigningHelper project works), select your Team under
#     Signing & Capabilities, connect and trust the iPhone, then press Run.
#     Xcode creates the Apple Development certificate, App ID, device
#     registration and iOS Team Provisioning Profile.
#   * Enable Developer Mode on the iPhone (iOS 16+).
#
# Notes:
#   * Free Personal Team profiles expire after 7 days. Re-run the SigningHelper
#     project in Xcode to renew, then run this script again.
#   * Signing assets stay on your Mac; nothing team- or device-specific is
#     stored in the repository.
#   * The device build links the real ios-arm64 miniaudio framework from the
#     SoundFlow NuGet package. Do not retarget the cached copy to the simulator.
set -euo pipefail

DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PROJECT="$DIR/Ohrbob.App.iOS/Ohrbob.App.iOS.csproj"
BUNDLE_ID="org.ohrbob.app"
TFM="net10.0-ios"
RID="ios-arm64"

usage() {
    sed -n '2,48p' "$0" | sed 's/^# \{0,1\}//'
}

die() {
    echo "error: $*" >&2
    exit 1
}

DEVICE_ARG="${OHRBOB_IOS_DEVICE:-}"
PROFILE_ARG="${OHRBOB_IOS_PROVISION:-}"
BUILD=1
BUILD_ONLY=0
CONSOLE=0
FETCH_LOGS=0

while [ "$#" -gt 0 ]; do
    case "$1" in
        --device|-d)
            [ "$#" -ge 2 ] || die "$1 needs a device UDID or name"
            DEVICE_ARG="$2"; shift 2 ;;
        --profile|-p)
            [ "$#" -ge 2 ] || die "$1 needs a profile UUID or path"
            PROFILE_ARG="$2"; shift 2 ;;
        --no-build) BUILD=0; shift ;;
        --build-only) BUILD_ONLY=1; shift ;;
        --console) CONSOLE=1; shift ;;
        --logs) FETCH_LOGS=1; shift ;;
        -h|--help) usage; exit 0 ;;
        --*) die "unknown option: $1 (try --help)" ;;
        *) die "unexpected argument: $1 (try --help)" ;;
    esac
done

command -v xcrun >/dev/null 2>&1 || die "xcrun not found; install Xcode"
command -v dotnet >/dev/null 2>&1 || die "dotnet not found"
if [ "$BUILD_ONLY" = "0" ]; then
    command -v xcrun >/dev/null 2>&1 || die "xcrun not found"
    xcrun devicectl help >/dev/null 2>&1 || die "xcrun devicectl is not available; install Xcode"
fi

# Locate the provisioning profile and extract the signing metadata we need.
PROFILE_INFO="$(python3 - "$BUNDLE_ID" "$PROFILE_ARG" "$HOME" <<'PY'
import glob, os, plistlib, subprocess, sys

bundle_id, requested, home = sys.argv[1:4]
dirs = [
    os.path.join(home, "Library/Developer/Xcode/UserData/Provisioning Profiles"),
    os.path.join(home, "Library/MobileDevice/Provisioning Profiles"),
]
paths = []
for d in dirs:
    paths.extend(glob.glob(os.path.join(d, "*.mobileprovision")))

def read_profile(path):
    try:
        out = subprocess.run(
            ["security", "cms", "-D", "-i", path],
            check=True, capture_output=True,
        ).stdout
        return plistlib.loads(out)
    except Exception:
        out = subprocess.run(
            ["openssl", "smime", "-inform", "der", "-verify", "-noverify", "-in", path],
            check=True, capture_output=True,
        ).stdout
        return plistlib.loads(out)

candidates = []
for path in paths:
    try:
        pl = read_profile(path)
    except Exception:
        continue
    app_id = pl.get("Entitlements", {}).get("application-identifier", "")
    team = (pl.get("TeamIdentifier") or [""])[0]
    if app_id not in (f"{team}.{bundle_id}", f"{team}.*"):
        continue
    profiles = pl.get("ProvisionedDevices") or []
    candidates.append({
        "path": path,
        "uuid": pl.get("UUID", ""),
        "name": pl.get("Name", ""),
        "team": team,
        "devices": profiles,
        "mtime": os.path.getmtime(path),
        "created": pl.get("CreationDate"),
    })

def cert_fingerprints(der_certs):
    hashes = []
    for c in der_certs:
        p = subprocess.run(
            ["openssl", "x509", "-inform", "der", "-noout", "-fingerprint", "-sha1"],
            input=c, check=True, capture_output=True,
        )
        line = p.stdout.decode()
        if "=" in line:
            hashes.append(line.split("=", 1)[1].strip().replace(":", "").upper())
    return hashes

def load_cert_hashes(path):
    pl = read_profile(path)
    return cert_fingerprints(pl.get("DeveloperCertificates") or [])

def pick(req):
    if not req:
        return None
    if os.path.isfile(req):
        return req
    for c in candidates:
        if req in (c["uuid"], c["name"]):
            return c["path"]
    if os.path.isfile(req):
        return req
    return None

selected = None
if requested:
    p = pick(requested)
    if not p:
        print(f"no provisioning profile matches {requested!r} for {bundle_id}", file=sys.stderr)
        sys.exit(2)
    # Load the explicitly requested profile even if its app id did not match above.
    try:
        pl = read_profile(p)
    except Exception as exc:
        print(f"could not read provisioning profile {p}: {exc}", file=sys.stderr)
        sys.exit(2)
    team = (pl.get("TeamIdentifier") or [""])[0]
    selected = {
        "path": p,
        "uuid": pl.get("UUID", ""),
        "name": pl.get("Name", ""),
        "team": team,
        "devices": pl.get("ProvisionedDevices") or [],
        "mtime": os.path.getmtime(p),
        "created": pl.get("CreationDate"),
    }
else:
    matching = [c for c in candidates if c["devices"]]
    if not matching:
        print(f"no provisioning profile with registered devices found for {bundle_id}", file=sys.stderr)
        print("Run the SigningHelper project on your iPhone in Xcode first.", file=sys.stderr)
        sys.exit(2)
    matching.sort(key=lambda c: (c["mtime"], str(c["created"])), reverse=True)
    selected = matching[0]

hashes = set(load_cert_hashes(selected["path"]))
print(selected["uuid"])
print(selected["name"])
print(selected["team"])
print(selected["path"])
print(",".join(selected["devices"]))
print(",".join(sorted(hashes)))
PY
)" || exit $?

{
    IFS= read -r PROFILE_UUID
    IFS= read -r PROFILE_NAME
    IFS= read -r TEAM_ID
    IFS= read -r PROFILE_PATH
    IFS= read -r PROFILE_DEVICES
    IFS= read -r PROFILE_CERT_HASHES
} <<< "$PROFILE_INFO"
[ -n "${PROFILE_UUID:-}" ] && [ -n "${PROFILE_CERT_HASHES:-}" ] || die "could not parse provisioning profile metadata"

echo "=> Profile: ${PROFILE_NAME} (${PROFILE_UUID})"
echo "=> Team: ${TEAM_ID}"

# Find the Apple Development identity whose certificate is embedded in the profile.
IDENTITY="${OHRBOB_IOS_CODESIGN_KEY:-}"
if [ -z "$IDENTITY" ]; then
    IDENTITIES="$(security find-identity -v -p codesigning 2>/dev/null || true)"
    [ -n "$IDENTITIES" ] || die "no code-signing identities found; add your Apple ID in Xcode and run SigningHelper on the iPhone"
    IDENTITY="$(IDENTITIES="$IDENTITIES" PROFILE_CERT_HASHES="$PROFILE_CERT_HASHES" python3 - <<'PY'
import os, re, sys
out = os.environ.get("IDENTITIES", "")
wanted = {h.upper() for h in os.environ.get("PROFILE_CERT_HASHES", "").split(",") if h}
for line in out.splitlines():
    m = re.match(r'\s*\d+\)\s+([0-9A-Fa-f]{40})\s+"([^"]+)"', line)
    if m and m.group(1).upper() in wanted:
        print(m.group(2))
        break
PY
)"
    [ -n "$IDENTITY" ] || die "no code-signing identity matches the certificate in ${PROFILE_PATH}; re-run SigningHelper in Xcode to refresh the profile and certificate"
fi
echo "=> Signing identity: ${IDENTITY}"

if [ "$BUILD" = "1" ]; then
    echo "=> Building the iOS device app (${RID})..."
    dotnet build "$PROJECT" -c Debug \
        "-p:RuntimeIdentifier=$RID" \
        "-p:CodesignKey=$IDENTITY" \
        "-p:CodesignProvision=$PROFILE_UUID" \
        "-p:EnableCodeSigning=true"
fi

APP="$DIR/Ohrbob.App.iOS/bin/Debug/$TFM/$RID/Ohrbob.App.iOS.app"
[ -d "$APP" ] || die "no device .app at $APP; run without --no-build"
[ -f "$APP/embedded.mobileprovision" ] || die "app at $APP is not signed with a provisioning profile; rebuild without --no-build"
/usr/bin/codesign --verify --deep --strict "$APP" || die "code signature verification failed for $APP"

BUILT_BUNDLE_ID="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' "$APP/Info.plist" 2>/dev/null || true)"
[ "$BUILT_BUNDLE_ID" = "$BUNDLE_ID" ] || die "built app has bundle id ${BUILT_BUNDLE_ID:-unknown}, expected $BUNDLE_ID"

if [ "$BUILD_ONLY" = "1" ]; then
    echo "=> Signed app ready at $APP"
    exit 0
fi

if [ -n "$DEVICE_ARG" ]; then
    DEVICE="$DEVICE_ARG"
else
    IFS=',' read -r -a DEVICES <<< "$PROFILE_DEVICES"
    [ "${#DEVICES[@]}" -gt 0 ] || die "profile has no provisioned devices; pass --device or re-run SigningHelper in Xcode"
    if [ "${#DEVICES[@]}" -gt 1 ]; then
        die "profile has multiple devices; pass --device <udid-or-name> or set OHRBOB_IOS_DEVICE"
    fi
    DEVICE="${DEVICES[0]}"
fi
echo "=> Device: ${DEVICE}"

echo "=> Installing $(basename "$APP")..."
xcrun devicectl device install app --device "$DEVICE" "$APP"

echo "=> Launching $BUNDLE_ID..."
if [ "$CONSOLE" = "1" ]; then
    xcrun devicectl device process launch --device "$DEVICE" --terminate-existing --console "$BUNDLE_ID"
    exit 0
fi
xcrun devicectl device process launch --device "$DEVICE" --terminate-existing "$BUNDLE_ID"

if [ "$FETCH_LOGS" = "1" ]; then
    sleep 2
    mkdir -p "$DIR/logs"
    LOG_FILE="$DIR/logs/ios-device-app.log"
    echo "=> Copying device log to $LOG_FILE..."
    if xcrun devicectl device copy from \
        --device "$DEVICE" \
        --domain-type appDataContainer \
        --domain-identifier "$BUNDLE_ID" \
        --source "Documents/logs/ios-app.log" \
        --destination "$LOG_FILE"; then
        echo "--- device log ---"
        cat "$LOG_FILE"
        echo "--- end device log ---"
    else
        echo "warning: could not copy Documents/logs/ios-app.log; listing app data container:" >&2
        xcrun devicectl device info files --device "$DEVICE" \
            --domain-type appDataContainer --domain-identifier "$BUNDLE_ID" || true
    fi
fi

echo "=> Ohrbob is running on your iPhone."
