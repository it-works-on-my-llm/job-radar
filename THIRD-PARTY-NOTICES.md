# Third-party notices

Job Radar uses third-party components. Every release ships the full
list with their licenses:

- `THIRD-PARTY-NOTICES.txt`, inside every download, lists every
  package the app uses, with its license, and the full license texts
  for the native libraries and the .NET runtime that ship with it.
- `JobRadar-X.Y.Z-sbom.cdx.json`, a CycloneDX software bill of
  materials, is published with each release.

Both are made for each release from the packages that release
actually uses. The scripts and the hand-checked native notices are
in [`packaging/notices/`](packaging/notices/), and the release
workflow runs them.
