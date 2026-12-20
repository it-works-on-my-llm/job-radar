#!/usr/bin/env bash
# Fails if a package folder holds anything that would start Job Radar by itself.
#
# Usage: packaging/checks/no-autostart.sh <folder>
#
# Job Radar runs only while it's open. The release workflow runs this on the contents of every
# package before upload: the zip or tar.gz folder, the app the Windows installer installed, the
# macOS .app after signing, and the AppImage's AppDir. It fails, naming each offending path
# relative to <folder>, if it finds:
#   - an xdg autostart folder (etc/xdg/autostart or .config/autostart), or a .desktop file with
#     X-GNOME-Autostart or X-KDE-autostart keys;
#   - a systemd unit (*.service, *.timer or *.socket) anywhere;
#   - a LaunchAgents, LaunchDaemons or LoginItems folder anywhere, Contents/Library included;
#   - a property list other than Contents/Info.plist, or any property list (Info.plist included)
#     with a RunAtLoad, KeepAlive or SMLoginItem key. Property lists are checked as XML text, and
#     one that isn't XML (a binary property list) fails because it can't be checked.
# Names are matched without regard to case, as on the default macOS and Windows file systems.
#
# Written for bash 3.2 too, which is /bin/bash on macOS.
set -euo pipefail
shopt -s nocasematch

if [ $# -ne 1 ] || [ ! -d "$1" ]; then
  echo "Usage: $0 <folder>" >&2
  exit 2
fi
root="${1%/}"

prefix=""
if [ -n "${GITHUB_ACTIONS:-}" ]; then
  prefix="::error::"
fi
found=0
report() {
  echo "${prefix}Autostart entry: $1 ($2)"
  found=$((found + 1))
}

files=0
folders=0
while IFS= read -r -d '' path; do
  rel="${path#"$root"/}"
  name="${path##*/}"

  if [ -d "$path" ]; then
    folders=$((folders + 1))
  else
    files=$((files + 1))
  fi

  if [[ "/$rel" == */etc/xdg/autostart || "/$rel" == */.config/autostart ]]; then
    report "$rel" "xdg autostart folder"
  fi
  if [[ "$name" == LaunchAgents || "$name" == LaunchDaemons || "$name" == LoginItems ]]; then
    report "$rel" "$name folder"
  fi
  if [[ "$name" == *.service || "$name" == *.timer || "$name" == *.socket ]]; then
    report "$rel" "systemd unit"
  fi
  if [ ! -f "$path" ]; then
    continue
  fi

  if [[ "$name" == *.desktop ]] && grep -qiE '^[[:space:]]*X-(GNOME|KDE)-Autostart' "$path"; then
    report "$rel" "desktop entry with an X-GNOME-Autostart or X-KDE-autostart key"
  fi
  if [[ "$name" == *.plist ]]; then
    if [[ "$rel" != Contents/Info.plist ]]; then
      report "$rel" "property list other than Contents/Info.plist"
    fi
    if ! grep -q '<plist' "$path"; then
      report "$rel" "property list that isn't XML, so it can't be checked"
    elif grep -qiE '<key>[[:space:]]*(RunAtLoad|KeepAlive|SMLoginItem)' "$path"; then
      report "$rel" "property list with a RunAtLoad, KeepAlive or SMLoginItem key"
    fi
  fi
done < <(find "$root" -mindepth 1 -print0)

echo "Checked $files files and $folders folders in $root for xdg autostart folders and entries,"
echo "systemd units, LaunchAgents, LaunchDaemons and LoginItems folders, and property lists other"
echo "than Contents/Info.plist or with RunAtLoad, KeepAlive or SMLoginItem keys."
if [ "$found" -gt 0 ]; then
  echo "${prefix}Found $found autostart entries in $root."
  exit 1
fi
echo "No autostart entries"
