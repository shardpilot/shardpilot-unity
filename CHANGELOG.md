# Changelog

## [0.26.0-alpha]

### New for your game

- **Ready calls for what a game does.** In the core package `ScreenView(name)`
  sends `app.screen_view` and `FeatureUsed(key)` sends `app.feature_used`.
  `StartTutorial(id)` returns an object for the steps and the end of a tutorial.
- **Rounds and resources**, in the optional assembly `ShardPilot.Unity.Gameplay`.
  `ShardPilotGameplay.StartProgression` returns an object for one level, match or
  run. `Finish` needs a result, `Reopen` goes on with the same try, and time in the
  background does not count. `Earn` and `Spend` add equal calls up to one event a
  minute. Scripts without an assembly definition reach the assembly at once; a game
  with its own `.asmdef` adds it to its references.
- **An accepted call is sent, and a refused one changed nothing.** Every call has an
  overload that names the reason. What waits for room in the queue or for the answer
  about consent leaves before its session ends. A call in the background, such as
  the reward of an ad, is saved at once. The chapter "What an answer means" of the
  SDK reference lists every reason.
- A tutorial or a round that begins before the answer about consent sends its start
  with `late: true` after a yes, in the session that the game opens next. So
  `SetConsent(true)` followed by `SessionStart()` gives one visit.
- **Start without the age question, where the service allows it.**
  `decision.AgeAdsRules.StartWithoutAgeQuestion` says so, and `RecordNonObjection`
  takes a second declaration, `age_evidence_class = "not_asked"`. The error
  `age_question_required` means: ask the age now. When the player tells an adult age
  later, declare `"eligible_adult"`: waiting events, the open session, rounds and
  tutorials go on. The chapter "Start without the age question" of the SDK reference
  has the code. `Supports("start_without_age_question")` detects it.
- `decision.AgeAdsRules.MinimumAdMeasurementAge` is the age from which a game may
  measure its own advertising.

### If you update and change nothing

- The calls you use send the same events as before: `Track`, `TrackLevelStart`,
  `TrackLevelComplete`, `TrackLevelFail` and `TrackAdImpressionRevenue`.
- For players who did not object, two losses are gone. Events that waited for the
  declaration could disappear when the game was killed right after its start. A batch
  that left in the instant in which the SDK saved the declaration's receipt was
  counted as sent and lost.
- The first launch no longer logs that offline spools were purged. The message
  appears only when saved events were removed.
- Newer editors no longer report an obsolete call in the dispatcher.

### Needs the new service

- `AgeAdsRules = true` asks for version 3 of the age and ads rules. This needs the
  ShardPilot service of 24 December 2026 or later. An older self-hosted copy answers
  `invalid_request`: the decision then has neither rules nor an advisory, and the
  game asks as if there were no answer. Without `AgeAdsRules` nothing changes.
