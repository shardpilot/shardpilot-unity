# Changelog

## [0.25.0-alpha]

### Added

- **The first consent-policy request sent to the network in each launch carries
  `"launch": "first"` automatically in memory, with no caller option.** Later
  and concurrent requests omit the field and keep their existing request body.
  Needs the ShardPilot service of 23 December 2026 or later; an older
  self-hosted copy answers 400 to the first request.
