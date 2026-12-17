# Changelog

## [0.21.1-alpha]

### Changed

- Fetch purchase references after an analytics grant or an eligible adult's acknowledged non-objection. An expired or replaced acknowledgement cannot release a pending reference.
- Keep the app version and build from the first permitted open in Google Play install reports, including after an app update or retry.
- Report the Google Play referrer outcome separately from the optional link proof. Failed and unsupported reads remain distinct from successful empty reads.

### Added

- Add optional [Google Play install attribution](Documentation~/play-install-attribution.md) with a separate permission decision and durable first-open retry.

### Fixed

- Accept ad impression revenue after an eligible adult’s acknowledged non-objection or an analytics grant. Discard queued revenue when its acknowledgement is replaced or withdrawn.
- Count age-band request fields in Unicode code points and reject blank values before consent policy preparation sends a request.
