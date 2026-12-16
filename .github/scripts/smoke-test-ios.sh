#!/usr/bin/env bash
set -euo pipefail

project=${1:?Expected project path}
configuration=${2:?Expected build configuration}

apps=()
while IFS= read -r path; do
  apps+=("$path")
done < <(find "$(dirname "$project")/bin/$configuration" -type d -path '*/iossimulator-arm64/*.app' -prune)

if [[ ${#apps[@]} -ne 1 ]]; then
  echo "Expected 1 arm64 simulator app, found ${#apps[@]}: ${apps[*]:-none}" >&2
  exit 1
fi
app=${apps[0]}
bundle_id=$(/usr/libexec/PlistBuddy -c 'Print CFBundleIdentifier' "$app/Info.plist")
/usr/libexec/PlistBuddy -c 'Print UIApplicationSceneManifest' "$app/Info.plist"

runtime_json=$(xcrun simctl list runtimes -j | jq -c '[.runtimes[] | select(.isAvailable and (.identifier | startswith("com.apple.CoreSimulator.SimRuntime.iOS-27-2")))][0] // empty')
runtime=$(jq -r '.identifier // empty' <<< "$runtime_json")
device_type=$(jq -r '[.supportedDeviceTypes[]? | select(.identifier | startswith("com.apple.CoreSimulator.SimDeviceType.iPhone-"))][-1].identifier // empty' <<< "$runtime_json")
if [[ -z "$device_type" ]]; then
  device_type=$(xcrun simctl list devicetypes -j | jq -r '[.devicetypes[] | select(.identifier | startswith("com.apple.CoreSimulator.SimDeviceType.iPhone-"))][-1].identifier // empty')
fi
if [[ -z "$runtime" || -z "$device_type" ]]; then
  echo "Missing iOS 27.2 simulator runtime ($runtime) or iPhone device type ($device_type)." >&2
  xcrun simctl list runtimes >&2
  exit 1
fi

scratch=$(mktemp -d)
udid=$(xcrun simctl create DatasyncSmoke "$device_type" "$runtime")
cleanup() {
  xcrun simctl shutdown "$udid" >/dev/null 2>&1 || true
  xcrun simctl delete "$udid" >/dev/null 2>&1 || true
  rm -rf "$scratch"
}
trap cleanup EXIT

xcrun simctl boot "$udid"
xcrun simctl bootstatus "$udid" -b
xcrun simctl install "$udid" "$app"
xcrun simctl launch --stdout="$scratch/stdout.log" --stderr="$scratch/stderr.log" "$udid" "$bundle_id"

# Let UIKit connect the scene before checking that the app is still running.
sleep 5
if ! xcrun simctl terminate "$udid" "$bundle_id"; then
  echo "Simulator app failed to stay running ($bundle_id)." >&2
  [[ -s "$scratch/stdout.log" ]] && { echo "--- stdout ---" >&2; cat "$scratch/stdout.log" >&2; }
  [[ -s "$scratch/stderr.log" ]] && { echo "--- stderr ---" >&2; cat "$scratch/stderr.log" >&2; }
  xcrun simctl spawn "$udid" log show --last 2m --style compact --predicate 'eventMessage CONTAINS "Exception" OR eventMessage CONTAINS "Scene" OR process == "SpringBoard"' 2>/dev/null | tail -n 80 >&2 || true
  exit 1
fi
