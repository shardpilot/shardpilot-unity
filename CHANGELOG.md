# Changelog

## [0.23.0-alpha]

### Added

- The first admitted event in a client session triggers delivery without
  waiting for the flush interval. Subsequent events use normal batching.
- A pause during an admitted client session reports `app.backgrounded`
  with the session's active seconds unless the host already reported it.
  After saving eligible events, the worker attempts pending batches
  immediately. Android and iOS can upload without another frame.
  Delivery remains subject to consent, retry deadlines and OS limits.
  Replay keeps event IDs and withdrawal still discards pending analytics.
- The Pause Delivery sample measures the last 20 synthetic events on a phone.

### Changed

- The Basic Telemetry sample waits for the player's analytics choice and
  starts its first session only after the SDK accepts a grant.

- Spool replay tests now verify accepted counts for both single-event and
  multi-event batches. SDK behavior is unchanged.

- The token recovery test now observes the failed dispatch and its diagnostic
  together before checking receipt retention. SDK behavior is unchanged.

- Receipt tests now coordinate simulated write failures with store recovery.
  Runtime consent and delivery behavior are unchanged.

- WebGL players now receive completed Promotions requests by callback, removing repeated browser checks while a lineup or creative downloads.
- Android exit history now uses a Java source plug-in compiled with Android SDK Platform 30 or newer. See the [Android exit history guide](Documentation~/android-exit-history.md) for minified builds.

### Fixed

- A Promotions impression shown while a replacement session is being saved
  now counts toward the new session's cap when the replacement succeeds.
  A refused replacement keeps the previous session's cap.
