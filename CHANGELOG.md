# Changelog

## [0.20.2-alpha]

### Fixed

- Mode A retries consent receipts after HTTP 401 or 403. Correcting the server configuration lets a pending grant resume analytics without another player decision.
- Promotions reclaim interrupted creative writes on the next cache update and count only newly required counter rows.
- A refused analytics session replacement keeps the current Promotions caps. Events that open a new session cannot predate its start.
