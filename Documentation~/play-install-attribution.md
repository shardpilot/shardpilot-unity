# Google Play install attribution

This optional Android feature is off by default. It uses the game's separate
attribution decision for this anonymous installation. Analytics consent, an
advisory region, and an advertising preference do not grant that purpose.

## Android build

For builds that use this feature, include Google's
[Play Install Referrer library](https://developer.android.com/google/play/installreferrer/library)
in the Unity library Gradle dependencies. Use Google's Maven repository.

```gradle
implementation 'com.android.installreferrer:installreferrer:2.2'
```

The bridge looks up these Java methods by name. For minified builds add this
rule to the app's custom ProGuard file.

```
-keep class com.android.installreferrer.api.** { *; }
```

## Record the screen decision

Set `PlayInstallReferrerEnabled = true` before initializing with the scoped
publishable key over HTTPS. On Unity's main thread after the game's screen,
call `ShardPilotSdk.SetPlayAttributionConsent(true, choiceId, policyVersion, evidenceRef)`.
Use the accepted policy and an opaque screen reference. Unknown regions require
opt-in. Never infer a grant from region or ordinary analytics permission.
For withdrawal call `ShardPilotSdk.SetPlayAttributionConsent(false, choiceId)` immediately.

Use a new opaque ID for each choice. References start with a letter or digit and
use up to 128 ASCII letters, digits, periods, underscores or hyphens. Persist the
choice in the game and reassert it unchanged after each launch. Check the result
for local recording failures. A previous grant receipt alone cannot start a read.
The SDK queues one install with the allowed link proof, the names of known keys
and Play server times, never the raw query. Transport errors, throttling and
server failures back off.
If the server replies with `{"error":"attribution_not_enabled"}` to the
decision, the SDK keeps the choice pending and retries the same bytes after
backoff. It honors `Retry-After` across restarts. This response grants no
permission to read the Play referrer. Other terminal client errors end the
grant attempt.

Pending grant retries and install reporting stop after 72 hours from the
first permitted open. This deadline does not cancel a withdrawal. When a
decision response is lost, the game must still confirm that exact choice on
restart. A retry can use a replayed acknowledgement only for a grant the SDK
previously submitted. A refused withdrawal stays pending. After correcting
credentials, reassert the original denial before recording any new grant.

If the player grants permission again before the server accepts a captured
install, the SDK waits for the new decision receipt. It keeps the original
first-open ID, timestamp, release labels, Play result and retry deadline.
Only the grant receipt can change. Retries under the same receipt keep the
exact body. Withdrawal discards the pending report. If the server already
accepted the first attempt but its reply was lost, a conflict ends the retry
without creating another install.

## Identify the release

Set `AppVersion` before initialization or let the SDK use Unity's
`Application.version`. Set `AppBuild` to identify the build separately.
The SDK saves both values with the first permitted open and includes them
as `app_version` and `app_build` in the install report. Each value is optional.
The SDK omits unknown or invalid labels, including those longer than 128 UTF-8
bytes. An update before the Play read or a retry preserves the original labels.
The SDK sends no country or location field in the install report.

## Interpret the Play result

Each install reports one `play.referrer_state`. Only `token` carries a proof.
The SDK never sends the query, Google click ID, partner payload or label.
The result describes the available evidence and awards no campaign credit.

| State | Meaning |
| --- | --- |
| `token` | One well-formed `sp_token` after a single form decode |
| `google_click` | A nonblank `gclid` without a proof |
| `partner_data` | An encrypted payload hint in `utm_content` without a higher-priority match |
| `label` | Other nonempty text |
| `empty` | Play successfully returned an empty string |
| `malformed` | Invalid encoding, an oversized query, an invalid or duplicate proof, or inconsistent proof times |
| `read_failed` | A missing answer, read exception or exhausted connection attempts |
| `not_supported` | Play explicitly reported that the feature is unsupported |

The parser checks the entire form for encoding errors before emitting a proof.
It recognizes partner hints from a JSON object containing nonempty `data` and
`nonce` strings directly or inside `source`. The SDK does not decrypt them.
Retries send the same result, key names and first-open ID without another Play
read.

### Names of the keys

With `token`, `google_click`, `partner_data` and `label` the report also says
which known keys the text had. `play.referrer_keys` holds their names only. The
value of such a key is never sent, stored or logged. The list is closed, and the
names always come in this order:

`gclid`, `gbraid`, `wbraid`, `gad_source`, `gad_campaignid`, `utm_source`,
`utm_medium`, `utm_campaign`, `utm_content`, `utm_term`, `other`

`other` stands once for all keys outside the list. Their names are not sent. For
example, `utm_campaign=spring&utm_source=news&ref=7` gives the state `label` and
`["utm_source", "utm_campaign", "other"]`.

A key is the text before the first `=` of a field, form-decoded once. It is
compared exactly, and it counts without a value too. `sp_token` is never named.
The member is absent when the text had no other key, and with `empty`,
`malformed`, `read_failed` and `not_supported`.

The names are part of the same report and need the same attribution decision of
the player as before. Withdrawal discards them with the pending report. There is
no new setting and no new Android permission.

## Verify on a physical phone

1. Use a dedicated test application, a fresh install from a Play test track,
   a synthetic campaign link, a development build and a test ingestion endpoint.
   Disable any other referrer readers. Attach the debugger before initialization.
   Set hit counters at the connection constructor and at the call to
   `getInstallReferrer` in `ShardPilotPlayReferrer.Read`. Never log payloads.
2. Leave the option off. Exercise normal startup and resume. Both counters
   must stay zero. Repeat with the option on and the opt-in screen unanswered.
   Grant ordinary analytics only, background and resume. Both must still be zero.
3. Choose denial and restart. Reassert denial and verify zero connections,
   zero reads and no install submission. Start a separate fresh test install.
4. Grant attribution and hold the grant response on the test service. Verify
   both counters remain zero. Release the successful response. Require one
   connection, one read and one matching synthetic install at the receiver.
   This positive control verifies the instrumentation and Play dependency.
5. Return HTTP 503 with Retry-After for the install, terminate the app and
   relaunch. Check that nothing resumes before the game confirms the choice.
   After confirmation and the retry deadline, compare the first-open IDs and
   body bytes at the receiver. Repeat with an app update between attempts
   and confirm the original version and build. Acknowledge success, restart
   and verify silence. In a separate run, make a fresh grant after the 503.
   Require one renewed receipt, the original ID and unchanged install data.
   Repeat with withdrawal instead and check for zero further install sends.
6. Repeat with withdrawal between connection and read. Expect no read or
   install, including after the stale callback arrives. Record the build,
   Android and Play versions, counter deltas and pass or fail only.
