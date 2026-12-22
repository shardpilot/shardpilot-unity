# Changelog

## [0.23.1-alpha]

### Added

- In the Unity Editor and development builds, the SDK now logs concise onboarding notices once each for the first event blocked by an unknown analytics choice, the first confirmed batch delivery, and the first refused request (using a closed allowlist of refusal codes and sanitized scope names). Release builds stay silent.

### Changed

- Replaced the long root `README.md` with a concise quickstart covering installation, a consent-first session example matching `Samples~/BasicTelemetry/ShardPilotQuickstart.cs`, DebugView verification, and troubleshooting. Moved the complete SDK reference to `Documentation~/sdk-reference.md`.

### Fixed

- Android and iOS now select the pause transport as soon as the app
  enters the background. When `app.backgrounded` fills a batch, even
  at a batch size of one, sending can proceed without another frame
  while the SDK saves pending events. Retry and consent rules still apply.
- After the app resumes, queued batches use the foreground transport again.
  If saving the queue fails during a pause, the SDK still attempts to send
  events held only in memory. Events already saved on disk retain their
  retry protection.
