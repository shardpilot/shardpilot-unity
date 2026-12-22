# Changelog

## [0.24.1-alpha]

### Fixed

- **A device without free storage is heard.** Before each batch of saved events
  the SDK stored the time of the try, and without that write it sent nothing.
  Sending never waits for the disk now.
- **An event stays deliverable for the full seven days.** An event whose first
  try got no answer was deleted 15 minutes later, so a player whose network
  failed for a quarter of an hour lost it. It is repeated under its id now, and
  counts once by it.
- **Saved events survive a device clock that is set back.** When the player or
  the network corrected a clock that was ahead, every event taken before the
  correction counted as expired and was deleted. Its age starts again now.
- **A wait no longer grows when the clock is set back:** the flush interval,
  `Retry-After`, the backoff after an error and the waits of consent receipts,
  crash reports, remote config, experiments and attribution go on by the
  elapsed time. A wait saved by an earlier launch is never longer than its own
  maximum.
- **Times named by a server are judged by the server's clock,** learned from
  the `Date` of its replies: the end of a token, `Retry-After` as a date and
  the end of a promotion holdout. A device a day ahead no longer asks your
  token provider for a new token with every batch.
- A pending install attribution is no longer given up when the clock is set
  back after the first open.
