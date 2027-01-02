# Changelog

## [0.28.0-alpha]

### Added

- The More Games shelf can show **Play** alongside the store action. A demo opens in a Safari sheet on iOS or a Custom Tab on Android when supported. Closing the demo returns to the game. Play does not count as a store click.
- Custom presenters can use `HasPromotionDemo` and `OpenPromotionDemo`. Play requires an eligible card and a lineup confirmed less than five minutes ago. Promotions remain off by default.

### Changed

- New lineup fields are ignored, including those inside a card. Known fields remain validated.
- A child context passed to either demo method clears the saved promotion counters and the previous counter grant. An unavailable browser bridge returns false without retrying the launch. Android games that shrink code should keep the demo bridge as described in the SDK reference.
- The guide for AI coding tools explains how to check the game's consent choices, use separate test and player keys and verify the connection.
