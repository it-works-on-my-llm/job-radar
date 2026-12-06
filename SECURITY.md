# Security policy

## Reporting a vulnerability

Please report security issues privately through GitHub's
[private vulnerability reporting](https://github.com/it-works-on-my-llm/job-radar/security/advisories/new).
Don't open a public issue for them.

## Supported versions

Only the latest release gets security fixes.

## In scope

- The local API: it must stay loopback-only, behind its Host/Origin
  guard and its token.
- Source definitions and how they are fetched and validated.
- Update checks and download verification.

## Out of scope

- Malware already running as the same user. It can read the token
  file like any other file you own.
- Sites blocking or rate-limiting Job Radar.
