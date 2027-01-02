# Changelog

## [0.29.0-alpha]

### Added

- Eligible More Games demos can open full screen in the system web view on iOS and Android. The native close control stays available while the page loads. A failed first page or a 20-second wait offers Retry. The system browser presentation remains available when the renderer cannot start.
- On Android, the store button and the demo can use the same public install link for a Google Play shelf card when the host has recorded the player's separate Play attribution choice. Without a current grant or a code, the store button opens the direct listing. A demo opening alone does not report a store click.
- The Android build hook adds a private activity for the demo. On iOS the package links WebKit and SafariServices.

### Changed

- The examples now use the development environment created by the setup wizard. The quickstart keeps the active client when the menu scene loads again, so returning to the menu no longer starts a second session.
