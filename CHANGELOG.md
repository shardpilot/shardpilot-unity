# Changelog

## [0.24.2-alpha]

### Fixed

- **A player's new answer about analytics is dated after the previous one**, also
  when the device clock was set back in between. The service and the next launch
  keep the later of two answers, so an older one could win: a new consent stayed
  without effect, and a refusal whose own record could not be written was
  forgotten at the next launch.
- **A saved wait ends when the device clock was set back** behind the moment it
  was set. `Retry-After` of crash reports and of the install report, and the
  retry of a refused consent, could hold for up to a day more.
- **Replacing the SDK client in the same session no longer saves events from the
  old non-objection declaration.** Events already picked up to send before the
  replacement could still be written to disk after the old declaration ended.
- **Events taken while a non-objection declaration is being recorded are not
  dropped when the service replies.** The SDK finishes updating its saved
  receipt record before sending the waiting events.
