# Changelog

## [0.27.3-alpha]

### Changed

- **Request Apple postback copies beside another measurement SDK.** The
  optional iOS build processor (`ShardPilotApplePostbackBuild`) now writes
  both SKAdNetwork and AdAttributionKit postback-copy destinations whenever
  `AppleAttributionEnabled` is on, even while `AppleConversionUpdatesEnabled`
  stays off so another SDK can manage conversion values. See
  [Apple attribution preview](Documentation~/apple-attribution.md).

### Fixed

- **Events refused while the app is closing leave no copy on the device.**
  Undoing a close-raced overflow append now clears pending spool writes so the
  rejected event is never written back to disk or sent on a later launch.

### Documentation

- Updated public setup guides to point to **Settings → Events → DebugView**
  and removed pre-release phrasing.
