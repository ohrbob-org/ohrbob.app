#!/bin/bash
# Builds dist/Ohrbob.app — the macOS bundle for the desktop head. The bundle's
# Info.plist (Ohrbob.App.Desktop/Info.plist) declares CFBundleURLTypes so macOS
# routes ohrbob:// links to this app.
#
# Run this on macOS: producing the Mach-O executable needs the Apple toolchain,
# so it cannot be cross-built from Linux/Windows.
#
# Signing:
#   By default the bundle is signed ad hoc (identity "-"). Apple Silicon refuses
#   to run unsigned arm64 code at all, so this is what makes a locally built
#   bundle startable; Gatekeeper still rejects it on other machines.
#
#   Set MACOS_SIGNING_IDENTITY to a "Developer ID Application: ..." identity for
#   a distributable build. Every nested Mach-O is signed with that identity and
#   the hardened runtime, and the bundle gets Ohrbob.App.Desktop/
#   Ohrbob.App.entitlements (the JIT and camera need them).
#
# Notarization (Developer ID builds only):
#   Either MACOS_NOTARY_PROFILE (a `xcrun notarytool store-credentials` profile)
#   or MACOS_NOTARY_APPLE_ID + MACOS_NOTARY_TEAM_ID + MACOS_NOTARY_PASSWORD.
#   A successful run leaves dist/Ohrbob.zip with a stapled ticket.
set -euo pipefail

# Run from the repository root so the project and dist/ paths resolve.
cd "$(dirname "$0")/.."

RID="${1:-osx-arm64}" # pass osx-x64 for Intel Macs
VERSION="$(git describe --tags --abbrev=0 2>/dev/null | sed 's/^v//' || true)"
VERSION="${VERSION:-0.0.0}"

APP_NAME="Ohrbob"
EXECUTABLE="Ohrbob.App.Desktop"
BUNDLE="dist/${APP_NAME}.app"
ENTITLEMENTS="Ohrbob.App.Desktop/Ohrbob.App.entitlements"
IDENTITY="${MACOS_SIGNING_IDENTITY:-}"

# Remove the previous bundle so no file or signature from an older build
# survives into this one.
rm -rf "${BUNDLE}"

echo "=> Publishing the desktop head for ${RID}..."
dotnet publish Ohrbob.App.Desktop/Ohrbob.App.Desktop.csproj \
    -c Release -r "${RID}" --self-contained true \
    -p:OhrbobVersion="${VERSION}" \
    -o "${BUNDLE}/Contents/MacOS"

echo "=> Assembling the bundle..."
mkdir -p "${BUNDLE}/Contents/Resources"
install -m644 Ohrbob.App.Desktop/Info.plist "${BUNDLE}/Contents/Info.plist"

# Finder, the Dock and Launch Services read the icon from the bundle (see
# CFBundleIconFile in Info.plist). AppIcon.icns is generated from the 1024 px
# artwork with:
#   iconutil -c icns <iconset> -o Ohrbob.App.Desktop/AppIcon.icns
install -m644 Ohrbob.App.Desktop/AppIcon.icns "${BUNDLE}/Contents/Resources/AppIcon.icns"

# Launch Services and Finder read the version from the bundle, not the assembly.
/usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString ${VERSION}" \
    "${BUNDLE}/Contents/Info.plist"
/usr/libexec/PlistBuddy -c "Set :CFBundleVersion ${VERSION}" \
    "${BUNDLE}/Contents/Info.plist"

chmod +x "${BUNDLE}/Contents/MacOS/${EXECUTABLE}"

if [ -n "${IDENTITY}" ]; then
    echo "=> Signing for distribution as '${IDENTITY}'..."

    # Sign from the inside out: nested Mach-O code (the OpenCV/Skia/SoundFlow
    # libraries) must be signed before the bundle that contains it. `--deep` is
    # deprecated by Apple and does not apply the hardened runtime reliably.
    while IFS= read -r -d '' file; do
        if file -b "${file}" | grep -q "Mach-O"; then
            codesign --force --options runtime --timestamp \
                --sign "${IDENTITY}" "${file}"
        fi
    done < <(find "${BUNDLE}/Contents" -type f -depth -print0)

    codesign --force --options runtime --timestamp \
        --entitlements "${ENTITLEMENTS}" \
        --sign "${IDENTITY}" "${BUNDLE}"
else
    echo "=> Ad-hoc signing (set MACOS_SIGNING_IDENTITY for a distributable build)..."
    # An ad-hoc signature cannot carry entitlements or a timestamp, and the
    # bundle must be sealed as a whole, so --deep is the right tool here.
    codesign --force --deep --sign - "${BUNDLE}"
fi

# Fail the build rather than ship a bundle whose signature is inconsistent.
codesign --verify --strict --verbose=2 "${BUNDLE}"

if [ -n "${IDENTITY}" ] && { [ -n "${MACOS_NOTARY_PROFILE:-}" ] || [ -n "${MACOS_NOTARY_APPLE_ID:-}" ]; }; then
    echo "=> Notarizing..."
    rm -f dist/Ohrbob.zip
    ditto -c -k --keepParent "${BUNDLE}" dist/Ohrbob.zip

    if [ -n "${MACOS_NOTARY_PROFILE:-}" ]; then
        xcrun notarytool submit dist/Ohrbob.zip \
            --keychain-profile "${MACOS_NOTARY_PROFILE}" --wait
    else
        : "${MACOS_NOTARY_TEAM_ID:?MACOS_NOTARY_TEAM_ID is required with MACOS_NOTARY_APPLE_ID}"
        : "${MACOS_NOTARY_PASSWORD:?MACOS_NOTARY_PASSWORD is required with MACOS_NOTARY_APPLE_ID}"
        xcrun notarytool submit dist/Ohrbob.zip \
            --apple-id "${MACOS_NOTARY_APPLE_ID}" \
            --team-id "${MACOS_NOTARY_TEAM_ID}" \
            --password "${MACOS_NOTARY_PASSWORD}" --wait
    fi

    # The ticket must be stapled to the bundle and then re-archived, so the zip
    # that ships already carries it for first-launch checks while offline.
    xcrun stapler staple "${BUNDLE}"
    xcrun stapler validate "${BUNDLE}"
    rm -f dist/Ohrbob.zip
    ditto -c -k --keepParent "${BUNDLE}" dist/Ohrbob.zip
elif [ -n "${IDENTITY}" ]; then
    echo "=> Skipping notarization (set MACOS_NOTARY_PROFILE, or MACOS_NOTARY_APPLE_ID + MACOS_NOTARY_TEAM_ID + MACOS_NOTARY_PASSWORD)."
fi

echo "========================================================"
echo "=> Built ${BUNDLE}"
if [ -n "${IDENTITY}" ] && { [ -n "${MACOS_NOTARY_PROFILE:-}" ] || [ -n "${MACOS_NOTARY_APPLE_ID:-}" ]; }; then
    echo "=> Notarized archive: dist/Ohrbob.zip"
fi
echo "=> Check where macOS stands on it with:"
echo "   spctl -a -vv '${BUNDLE}'"
echo "=> Verify the scheme registration with:"
echo "   /usr/libexec/PlistBuddy -c 'Print :CFBundleURLTypes' '${BUNDLE}/Contents/Info.plist'"
echo "=> Then cold- and warm-start a link with:"
echo "   open 'ohrbob://connect?server=x&token=y'"
