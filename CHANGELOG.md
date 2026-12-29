# Changelog

## [0.27.4-alpha]

### Fixed

- **iOS builds with Apple postback copies enabled.** In 0.27.3-alpha the
  optional `ShardPilotApplePostbackBuild` step could write an Info.plist
  that Apple’s tools could not read. The step now writes UTF-8 without a
  byte order mark and preserves the standard property list declaration.
  Export a fresh iOS project after updating. Games that do not use this
  build step are unaffected.
