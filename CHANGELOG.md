# Changelog

## [0.22.0-alpha]

### Added

- In iOS development builds, you can test capturing an AdServices token in memory and sending conversion updates to Apple. Both options are off by default and require separate attribution permission. Keep them off in shipped apps. See the [Apple attribution preview](Documentation~/apple-attribution.md).

### Fixed

- If a player renews permission before the server accepts a Google Play install report, the SDK now retries that report even after an app restart. It keeps the original first-open ID and the 72-hour deadline from the first permitted open. Withdrawing permission still discards the pending report.
