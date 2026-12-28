# Changelog

## [0.27.2-alpha]

### Added

- Session starts now include `props.crash_reporting` when the SDK knows
  whether crash reports can arrive. A background check respects the
  existing crash setting. A session can start before it completes and
  omit the field. Confirmed results last up to seven days. Temporary
  upload failures leave a confirmed status intact. See
  [session reporting status](Documentation~/sdk-reference.md#session-reporting-status).
