# Changelog

## [0.24.0-alpha]

### Changed

- **Events of a player who did not object wait for the service instead of
  being refused.** They are taken from the `RecordNonObjection` call on, saved
  on the device and sent in order, with their own times, once the service has
  recorded the declaration. A definite refusal, a denial or a different
  declaration deletes them. Earlier versions refused every event before the
  acknowledgement, so a launch on a slow network could stay unheard.
- **Waiting events survive the end of the game.** The next launch keeps them
  until your game declares the same for the same player, or that player grants
  consent. Where the service recorded the same declaration in an earlier
  launch, events leave at once.
- After a timeout or another retryable answer, `RecordNonObjection` goes on by
  itself. The callback still runs once, within `HttpTimeout`. Calling again
  with the same declaration keeps the waiting events.
- **`HttpTimeout` is 15 seconds by default instead of 2,** and so is the
  deadline of `PrepareConsentPolicy`, whose `Deadline` now accepts 1 to 15.
  When the service answered later than the old limit, the first batch was sent
  again and again and the later events never left.
- Consent policy requests that differ only in what they ask for no longer end
  each other. One request may set both `Advisory` and `AgeAdsRules`.
- The device clock no longer decides about a consent policy that has just
  arrived, and a clock correction during the request changes nothing.
- Current crash reports can explain that the SDK left out the player
  because they declined analytics. The report contains no player or
  session ID in that case. An unknown choice and an earlier launch's
  report carry no such explanation.

### Fixed

- In the Unity Editor and in development builds, `0.23.1-alpha` counted every
  accepted batch as failed and stopped sending after a refused one. Release
  builds were not affected.
