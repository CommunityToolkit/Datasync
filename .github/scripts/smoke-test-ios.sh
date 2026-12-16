#!/usr/bin/env bash
set -euo pipefail

project=${1:?Expected project path}
configuration=${2:?Expected build configuration}
app=$(find "$(dirname "$project")/bin/$configuration" -type d -path '*/iossimulator-arm64/*.app' -prune -print -quit)
if [[ -z "$app" ]]; then
  echo 'No arm64 simulator app was built.' >&2
  exit 1
fi
bundle_id=$(/usr/libexec/PlistBuddy -c 'Print CFBundleIdentifier' "$app/Info.plist")
/usr/libexec/PlistBuddy -c 'Print UIApplicationSceneManifest' "$app/Info.plist"

udid=$(xcrun simctl create DatasyncSmoke com.apple.CoreSimulator.SimDeviceType.iPhone-17 com.apple.CoreSimulator.SimRuntime.iOS-27-2)
trap 'xcrun simctl shutdown "$udid" || true; xcrun simctl delete "$udid" || true' EXIT
xcrun simctl boot "$udid"
xcrun simctl bootstatus "$udid" -b
xcrun simctl install "$udid" "$app"
xcrun simctl launch "$udid" "$bundle_id"
# Let UIKit connect the scene before checking that the app is still running.
sleep 5
xcrun simctl terminate "$udid" "$bundle_id"
