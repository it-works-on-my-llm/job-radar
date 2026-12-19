#!/usr/bin/env bash
# Builds THIRD-PARTY-NOTICES.txt for a release from its CycloneDX SBOM.
#
#   build-notices.sh <sbom.cdx.json> <project.assets.json> <runtime ids> <native.txt> <output>
#
# The release workflow runs it after the CycloneDX tool writes the SBOM for src/JobRadar.App.
# It checks that the restore covered every runtime id (a semicolon-separated list, as in the
# project's RuntimeIdentifiers), so the SBOM includes each platform's native-asset packages.
# Then it writes a short header, one entry per package the app ships (name, version,
# license and project URL; a license the package carries as a file is printed in full), and
# finally the hand-curated native.txt. It fails, naming the packages, if any shipped package
# has no license. Packages the SBOM marks "excluded" are build-only and aren't listed.
# Needs jq 1.6 or later.
set -euo pipefail

if [ "$#" -ne 5 ]; then
  echo "usage: $0 <sbom.cdx.json> <project.assets.json> <runtime ids> <native.txt> <output>" >&2
  exit 2
fi
sbom=$1 assets=$2 rids=$3 native=$4 output=$5

IFS=';' read -r -a rid_list <<< "$rids"
for rid in "${rid_list[@]}"; do
  if ! jq -e --arg rid "$rid" '.targets | keys | any(endswith("/" + $rid))' "$assets" > /dev/null; then
    echo "error: the restore has no target for $rid, so its packages would be missing." >&2
    exit 1
  fi
done

shipped='[.components[] | select(.scope != "excluded")] | sort_by(.name | ascii_downcase)'
missing=$(jq -r "$shipped | .[] | select((.licenses // []) | length == 0) | \"\(.name) \(.version)\"" "$sbom")
if [ -n "$missing" ]; then
  echo "error: these packages have no license in the SBOM:" >&2
  echo "$missing" >&2
  exit 1
fi

{
  version=$(jq -r '.metadata.component.version' "$sbom")
  cat <<HEADER
THIRD-PARTY NOTICES FOR JOB RADAR $version

Job Radar is released under the MIT License (see LICENSE). It includes the third-party
components below. This file is generated for each release from the release's CycloneDX
SBOM, JobRadar-$version-sbom.cdx.json, which lists every NuGet package the app resolves on
any of its six platforms. Packages used only to build the app aren't listed.

MANAGED PACKAGES

HEADER
  jq -r "$shipped"' | .[] |
    "\(.name) \(.version)",
    "  License: \([.licenses[] | .expression // .license.id // (if .license.url then "\(.license.name // "License"): \(.license.url)" else .license.name end)] | join(", "))",
    "  Project: \([(.externalReferences // [])[] | select(.type == "website" or .type == "vcs") | .url] | first // "-")",
    ([.licenses[] | .license.text? // empty | if .encoding == "base64" then (.content | @base64d) else .content end] | .[] | "  License text:", (split("\n") | map("    " + .) | join("\n"))),
    ""' "$sbom"
  cat "$native"
} > "$output"

echo "Wrote $output ($(wc -l < "$output") lines) from $(jq "$shipped | length" "$sbom") packages."
