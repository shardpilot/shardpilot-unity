# Apple attribution preview

Both settings default to false. Keep them off in shipped games. This preview
can capture a token in memory and submit a conversion update to iOS. Token
exchange, campaign reporting and receipt of Apple postback copies are separate
server features. The preview does not configure a postback endpoint.

## Choose one writer

If a mobile measurement partner owns attribution and conversion updates for
your app, leave both settings off. When your app owns these updates, make
sure no other SDK or game code submits them. Use a development build with
one agreed mapping of player actions to values. Never encode a player or
device identifier in a conversion value.

## Record a choice

For an iOS test, set `AppleAttributionEnabled` on the configuration before
initialization. Enable `AppleConversionUpdatesEnabled` separately only if
this SDK is the sole conversion writer. Neither setting records consent.

On the main thread, after the player has made a separate
`cross_source_attribution` choice and the game has confirmed a completed
adult age declaration, call the following method with your existing choice
and notice references.

```csharp
var result = ShardPilotSdk.SetAppleAttributionConsent(
    true, choiceId, policyVersion, evidenceRef, confirmedAdult: true);
```

Check `result.Success` for local acceptance. Persist the choice in your
game and reassert the same references on each launch. Capture and updates
require a fresh grant acknowledgement. A replayed receipt settles the
request but leaves both operations disabled, including after a restart or
a lost reply. Keep the original choice ID on retries. Only a new player
decision gets a new ID. An analytics grant alone cannot start either operation. Withhold the grant
for unknown, provisional or minor age. If eligibility changes, stop updates
and record withdrawal immediately.

```csharp
var withdrawal = ShardPilotSdk.SetAppleAttributionConsent(false, withdrawalId);
```

Use a new reference for a changed choice. Reassert a pending withdrawal on
restart. A grant cannot replace an outstanding withdrawal. Withdrawal stops
future submissions and drops any outstanding token. It cannot recall a
conversion already handed to iOS.

## Update a conversion

Call from the main thread after confirmation, for example when the player
finishes a tutorial. Use the value from your app's mapping.

```csharp
bool submitted = ShardPilotSdk.UpdateAppleConversionValue(
    1, ShardPilotAppleCoarseValue.Low);
```

Fine values run from 0 through 63. Choose Low, Medium or High. The optional
`lockWindow` argument defaults to false. Set it only when you intend to
finalize the window. A false return means no update was submitted. The
SDK does not queue it for later consent. A true return confirms native
dispatch only. Apple determines eligibility and the reported value.

This path requires iOS 16.1 or later for the StoreKit coarse-value API.
StoreKit [mirrors conversion updates to AdAttributionKit](https://developer.apple.com/documentation/adattributionkit/adattributionkit-skadnetwork-interoperability)
on supported systems. Do not submit a duplicate update.

## Token handling and validation

[AdServices token capture](https://developer.apple.com/documentation/adservices/aaattribution/attributiontoken())
requires iOS 14.3 or later. Capture runs off the Unity thread. The SDK
keeps the opaque token in memory for at most 24 hours of eligibility,
rejects a clock rollback and never writes it into the consent record or an
analytics event. The token stays internal. This preview sends only the
purpose decision to the service. It never requests an attribution answer
directly from Apple or substitutes a device identifier.

Before enabling in a release, verify the exported Xcode project, the
[privacy report](ios-privacy.md), an eligible device and Apple's test
postbacks through the configured receiver. Headless tests use a synthetic
adapter and cannot confirm device delivery.
