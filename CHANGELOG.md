# Changelog

## [0.27.0-alpha]

### Added

- **Google Play install reports now name which known keys the referrer had.**
  Previously, `label` or `google_click` alone could not tell whether a campaign
  link arrived intact or which Google click parameter was present. The optional
  member `play.referrer_keys` now lists the known keys in canonical order (for
  example `["gclid", "utm_source"]`), mapping any unlisted key to `other` once
  and never sending a value. See the
  [Android guide](Documentation~/play-install-attribution.md#names-of-the-keys).
  Requires the same player attribution decision as before, with no new setting
  or Android permission. Requires a ShardPilot service that accepts
  `referrer_keys` (an older self-hosted copy answers HTTP 400 and the SDK does
  not retry a refused report, so update the service first).
- **Short game-integration guide** in `.claude/skills/connect-a-game/SKILL.md`,
  covering the standard calls every game sends and how to verify delivery.

### Removed

- `ShardPilotDestinationProbe`, the development helper that read the current
  scene path for campaign-link checks. No other part of the SDK used it; games
  that need it can read `SceneManager.GetActiveScene().path` directly.
