#!/usr/bin/env bash
# Renders the app icon from jobradar.svg, the master, into the files the builds use:
#   jobradar.ico        Windows executable icon: 16, 24, 32, 48, 64, 128 and 256 px.
#   JobRadar.iconset/   the ten PNGs macOS iconutil expects; the release workflow turns
#                       them into JobRadar.icns.
#   jobradar-256.png    the app window icon, embedded as an Avalonia resource.
#
# The renders are committed. Run this script again whenever jobradar.svg changes, and
# commit the SVG and the renders together.
#
# Needs rsvg-convert (librsvg) and ImageMagick 7 (magick). Run it from anywhere:
#   packaging/icons/render.sh
set -euo pipefail

cd "$(dirname "$0")"
for tool in rsvg-convert magick; do
  if ! command -v "$tool" > /dev/null; then
    echo "render.sh: $tool isn't installed." >&2
    exit 1
  fi
done

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

# Each size is rendered from the SVG directly, so small sizes stay sharp.
render() {
  rsvg-convert --width "$1" --height "$1" --keep-aspect-ratio jobradar.svg --output "$2"
}

ico_images=()
for size in 16 24 32 48 64 128 256; do
  render "$size" "$work/$size.png"
  ico_images+=("$work/$size.png")
done
# -strip leaves out timestamps, so the same SVG always gives the same file. The 256 px image is
# stored as PNG, as Windows allows, which keeps the icon (and the executable) about 250 KB smaller.
magick "${ico_images[@]}" -strip -define icon:png-compression-size=256 jobradar.ico

rm -rf JobRadar.iconset
mkdir JobRadar.iconset
for size in 16 32 128 256 512; do
  render "$size" "JobRadar.iconset/icon_${size}x${size}.png"
  render "$((size * 2))" "JobRadar.iconset/icon_${size}x${size}@2x.png"
done

render 256 jobradar-256.png
echo "Rendered jobradar.ico, JobRadar.iconset/ and jobradar-256.png from jobradar.svg."
