#!/bin/sh
# Build HomeNet Pulse (com.kristenadd.HomeNetPulse, the same app as the Firebase ad-hoc release) and
# install it on every paired, available iPhone/iPad. There's one HomeNet Pulse app on iOS devices;
# the separate "(Debug)" app is only for the Mac.
# Usage: scripts/install-ios.sh [--launch] [device-udid ...]
#   --launch  also open the app on each device after installing (off by default)
set -eu
launch=0
if [ "${1:-}" = "--launch" ]; then launch=1; shift; fi
cd "$(dirname "$0")/.."
xcodegen generate -q

if [ $# -gt 0 ]; then
  devices="$*"
else
  # Physical iPhones/iPads that are connected or paired and reachable.
  devices=$(xcrun devicectl list devices 2>/dev/null \
    | awk '/physical/ && /(iPhone|iPad)/ && /(connected|available)/ { for (i=1;i<=NF;i++) if ($i ~ /^[0-9A-F]{8}-[0-9A-F]{16}$/) print $i }')
fi
[ -n "$devices" ] || { echo "No paired iPhone or iPad is available." >&2; exit 1; }

# Built in a throwaway folder and deleted afterwards, so no extra com.kristenadd.HomeNetPulse bundle
# lingers on the Mac next to the notarized app in /Applications.
DD=build/ios-device
trap 'rm -rf "$DD"' EXIT
APP=$DD/Build/Products/Release-iphoneos/HomeNetPulse.app
build() {
  xcodebuild -project HomeNetPulse.xcodeproj -scheme HomeNetPulse -configuration Release \
    -destination "$1" -derivedDataPath "$DD" -allowProvisioningUpdates build -quiet
}
build 'generic/platform=iOS'

# The profile only lists devices registered on the developer account. Building for a generic device
# never registers new ones, but building for a specific device does (and updates the profile), so
# do that for any device the profile is missing, then rebuild for all of them.
profile_devices() {
  security cms -D -i "$APP/embedded.mobileprovision" 2>/dev/null \
    | plutil -extract ProvisionedDevices json -o - - 2>/dev/null || true
}
listed=$(profile_devices)
added=0
for d in $devices; do
  case "$listed" in *"$d"*) ;; *)
    echo "Registering $d with the developer account…"
    build "id=$d"
    added=1 ;;
  esac
done
if [ "$added" = 1 ]; then
  build 'generic/platform=iOS'
  listed=$(profile_devices)
  for d in $devices; do
    case "$listed" in *"$d"*) ;; *) echo "warning: $d still isn't in the provisioning profile" >&2 ;; esac
  done
fi

for d in $devices; do
  echo "Installing on $d…"
  xcrun devicectl device install app --device "$d" "$APP"
  if [ "$launch" = 1 ]; then
    xcrun devicectl device process launch --device "$d" com.kristenadd.HomeNetPulse || true
  fi
done
