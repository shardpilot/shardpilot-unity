# Changelog

## [0.21.2-alpha]

### Fixed

- If the server hasn’t enabled attribution yet, the SDK keeps the Google Play install report pending. It retries and sends the report once the server accepts your choice, within 72 hours of the first permitted app open. You can still withdraw permission after that window closes.
