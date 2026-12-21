# Pause Delivery on Android and iOS

## Minified Android builds

Add this rule to the app's custom ProGuard file before building with
minification. Unity looks up the pause bridge and its `send` method by name
through JNI. Removing or renaming either prevents the pause request.

```
-keep class com.shardpilot.unity.ShardPilotPausePost { public *; }
```

Run the Home trial below with minification enabled and check for the
background event before relaunching the app.

## Device trials

Import **Pause Delivery** from Package Manager into an isolated test
project. Open `ShardPilotPauseDelivery.unity`, configure the component
locally with the test app's publishable key, scope and HTTPS ingest URL,
and include only this scene in the build. Use an empty test installation
and an environment accepting test analytics. Do not add player identifiers
or save configured scenes to source control.

Select Home20, Swipe20 or Swipe5 in the component. The test build uses
the trial as its app version, for example `pause-Swipe5`. This lets you
group the background events by trial. The button starts one synthetic
session after a tester accepts. Its ID is
`pause-` followed by the displayed run code. The first admitted event should arrive immediately. The scene queues one
`app.feature_used` each second with `feature_key` set to `pause_probe`,
the run code in `run` and a one-based `number`. This works without a
custom event declaration. The short trial stops at five probes. The
other trials stop at 20. A two-minute flush interval
and 25-event batch leave a partial batch pending. The scene never calls
flush or emits its own background event.

1. Check one foreground control first. Let the ordinary flush interval pass
   and verify all 20 numbers in the receiving app. Keep that run separate.
2. Start each trial from a fresh process and record the run code. At
   **20 / 20**, press Home. For swipe trials, immediately remove the app
   from recent apps as well. Do not return to the app.
   For a separate short-session trial, swipe the game away at **5 / 20**.
   Repeat 20 times per OS. Score the first session event before relaunch
   independently of the last probe and the background event. Record both.
3. Within 60 seconds, check the receiving app for that run. For the long trials count success
   only if numbers 1–20 and one `app.backgrounded` arrived in the same
   session before any relaunch. Check that `active_seconds` reflects the
   time played. Record distinct event IDs, excluding duplicate deliveries.
4. Mark the outcome before starting another run. For Home trials, terminate
   the process after scoring. A later spool replay cannot turn a miss into
   a success. Report Home and swipe totals separately for each OS, along
   with the device, OS and package version. The Home target is at least
   19 out of 20 on each OS. A forced termination can interrupt any upload.

Record the run code and pass or miss in each cell. Leave untested cells blank.

| Trial | Android Home | Android swipe | iOS Home | iOS swipe | Android 5 s swipe | iOS 5 s swipe |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | | | | | | |
| 2 | | | | | | |
| 3 | | | | | | |
| 4 | | | | | | |
| 5 | | | | | | |
| 6 | | | | | | |
| 7 | | | | | | |
| 8 | | | | | | |
| 9 | | | | | | |
| 10 | | | | | | |
| 11 | | | | | | |
| 12 | | | | | | |
| 13 | | | | | | |
| 14 | | | | | | |
| 15 | | | | | | |
| 16 | | | | | | |
| 17 | | | | | | |
| 18 | | | | | | |
| 19 | | | | | | |
| 20 | | | | | | |
| Delivered / 20 | | | | | | |
