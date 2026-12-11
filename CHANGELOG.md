# Changelog

## [0.20.0-alpha]

### Added

- Opt-in Promotions lineup support for App Store and Google Play. A registered scope uses its publishable key, with ETag revalidation and bounded offline retention.
- Ordered creative prefetch and a 30 MB local cache for verified creatives and the lineup. The More Games shelf displays verified local icons and opens storefront listings.
- Public lineup, display and store actions, plus a separate counter-consent toggle. The shelf uses no device counters. Visible, clicked and closed card events require analytics consent and use the existing spool.
- `Supports("promotions_shelf")` detects the SDK capability. Import the More Games Shelf sample for setup and a button handler.
- Opt-in purchase references. `ShardPilotSdk.FetchPurchaseReference` requests an opaque reference for the installation and delivers it to its callback; the game passes it to its store checkout as Google Play's obfuscated account ID or the App Store's app account token. Verified store purchases can then be attributed without signing the player in. It is off by default (`PurchaseReferenceEnabled`) and requires granted analytics consent.

### Fixed

- Analytics events, crash reports and consent records are retried after an HTTP `404` or `421` response that carries no ShardPilot error code. They keep their delivery identifiers and limits.
