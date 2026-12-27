# Changelog

## [0.27.1-alpha]

### Added

- **Report Android exits on the next launch.** On Android 11 or later,
  enable `AndroidExitSummaryEnabled` to report uncaught Java crashes and
  process exits after an ANR. Crash hooks, crash reporting and summaries
  must be enabled on both launches. Only exits marked by the terminating
  process qualify. Summaries omit player and session IDs, breadcrumbs,
  descriptions and traces. They take precedence over detailed ANR reports.
  Leave this option off if your app or another library uses Android's
  process state summary. See [Android exit summaries](Documentation~/android-exit-history.md#exit-summaries).
- **Request Apple postback copies during iOS export.** If your app owns
  conversion updates, add a `ShardPilotApplePostbackBuild` processor and
  enable both Apple settings to configure both destinations in the exported
  app’s property list (Info.plist).
  The processor rejects conflicting destinations. Start with a clean export
  when changing settings. See the [iOS export guide](Documentation~/apple-attribution.md#request-postback-copies-in-an-ios-export).

Both features are off by default.
