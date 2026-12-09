#!/usr/bin/env bash
# build-app.sh - builds the macOS app (Release, arm64 + x86_64), ad-hoc signed, for testing on a Mac.
#
#   bash mac/scripts/build-app.sh
#
# Needs: Xcode, XcodeGen, and the engine from mac/scripts/build-engine.sh (mac/build/dist/IVRTOPSip.xcframework).
# Output: mac/build/dist/IVRTOPDialer-unsigned.zip. Not for distribution: App Store builds are signed with the
# owner's Apple certificate in a later release workflow (keys stay in Codemagic, never in Git).
# To open the test build on a Mac: unzip, then System Settings > Privacy & Security > "Open Anyway" (it is not notarized).
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
MAC="$ROOT/mac"
B="$MAC/build"
DIST="$B/dist"
DERIVED="$B/app"

[ -d "$DIST/IVRTOPSip.xcframework" ] && [ -f "$DIST/THIRD-PARTY-NOTICES.txt" ] \
  || { echo "engine missing: run mac/scripts/build-engine.sh first"; exit 1; }

echo "==> strings (windows/scripts/generate-resw.py also writes mac/App/Resources/*.xcstrings)"
python3 -I "$ROOT/windows/scripts/generate-resw.py"
git -C "$ROOT" diff --exit-code -- mac/App/Resources windows/src/IVRTOP.Dialer.App/Strings >/dev/null \
  || { echo "generated strings differ from Git: run windows/scripts/generate-resw.py and commit"; exit 1; }

echo "==> project (XcodeGen)"
( cd "$MAC" && xcodegen generate --quiet )

echo "==> build"
xcodebuild -project "$MAC/IVRTOPDialer.xcodeproj" -scheme IVRTOPDialer -configuration Release \
  -destination 'generic/platform=macOS' -derivedDataPath "$DERIVED" \
  ARCHS="arm64 x86_64" ONLY_ACTIVE_ARCH=NO \
  CODE_SIGN_IDENTITY="-" CODE_SIGN_STYLE=Manual DEVELOPMENT_TEAM="" \
  -quiet build

APP="$DERIVED/Build/Products/Release/IVRTOP Dialer.app"
[ -d "$APP" ] || { echo "app not found: $APP"; exit 1; }

echo "==> checks"
lipo -info "$APP/Contents/MacOS/IVRTOP Dialer"
codesign -d --entitlements - "$APP" 2>/dev/null | grep -E "app-sandbox|audio-input|network" || { echo "entitlements missing"; exit 1; }
/usr/libexec/PlistBuddy -c "Print :CFBundleURLTypes" "$APP/Contents/Info.plist" | grep -q "ivrtop-dialer" || { echo "URL scheme missing"; exit 1; }
[ -f "$APP/Contents/Resources/AppIcon.icns" ] || { echo "app icon missing (App/Assets.xcassets)"; exit 1; }
/usr/libexec/PlistBuddy -c "Print :CFBundleIconName" "$APP/Contents/Info.plist" >/dev/null || { echo "CFBundleIconName missing"; exit 1; }
for lang in he en; do
  [ -d "$APP/Contents/Resources/$lang.lproj" ] || { echo "no $lang.lproj in the app"; exit 1; }
done
# the licence notices the BSD and Apache licences require (Settings > About)
cmp -s "$DIST/THIRD-PARTY-NOTICES.txt" "$APP/Contents/Resources/THIRD-PARTY-NOTICES.txt" \
  || { echo "THIRD-PARTY-NOTICES.txt missing from the app (or not the engine's)"; exit 1; }

rm -f "$DIST/IVRTOPDialer-unsigned.zip"
( cd "$(dirname "$APP")" && ditto -c -k --keepParent "IVRTOP Dialer.app" "$DIST/IVRTOPDialer-unsigned.zip" )
echo "app: $DIST/IVRTOPDialer-unsigned.zip ($(du -h "$DIST/IVRTOPDialer-unsigned.zip" | cut -f1))"
