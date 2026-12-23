# Security policy

## Reporting a vulnerability

Please report security issues privately through GitHub's
[private vulnerability reporting](https://github.com/it-works-on-my-llm/job-radar/security/advisories/new).
Don't open a public issue for them.

## Supported versions

Only the latest release gets security fixes.

## In scope

What exists today:

- Source definitions, and how boards are fetched: only over https, and
  only from the hosts a definition lists.
- Job descriptions, which are cleaned before they're stored or shown.
- Links, which open in your browser only after you've seen the full
  address and confirmed.
- The data folder, which only your user account should be able to
  read.
- Release downloads, with their checksums and attestations.

Planned, and in scope once they exist:

- The local API: it must stay loopback-only, behind its Host/Origin
  guard and its token.
- Update checks.

## Out of scope

- Malware already running as the same user. It can read Job Radar's
  data like any other file you own.
- Sites blocking or rate-limiting Job Radar.
