# Apple attribution preview

Both settings default to false. This preview
can capture a token in memory and submit a conversion update to iOS. Token
exchange, campaign reporting and receipt of Apple postback copies are separate
server features. An optional Editor build step configures postback copies.

## Choose one writer

If a mobile measurement partner updates conversion values, leave
`AppleConversionUpdatesEnabled` off. You can still request postback copies.
When your app owns these updates, make
sure no other SDK or game code submits them. Use a development build with
one agreed mapping of player actions to values. Never encode a player or
device identifier in a conversion value.

## Request postback copies in an iOS export

Use the optional `ShardPilotApplePostbackBuild` processor to request copies.
Installing the package alone leaves the app's property list unchanged.
Before distributing a build, confirm that the receiver accepts both kinds
of winning postback. Copies missed by a shipped build cannot be requested by
changing a runtime setting later.

In the game's `Editor` folder, add one concrete build processor. If your
project uses assembly definitions, reference `ShardPilot.Editor` and
`ShardPilot.Runtime` from the Editor assembly. This example requests copies
while another SDK updates conversion values. Keep conversion updates off
in the player configuration too.

```csharp
using ShardPilot;
using ShardPilot.Editor;

public sealed class GameApplePostbacks : ShardPilotApplePostbackBuild
{
    protected override ShardPilotConfig CreateConfig() => new ShardPilotConfig
    {
        AppleAttributionEnabled = true,
        AppleConversionUpdatesEnabled = false
    };
}
```

Unity calls the processor after exporting iOS. It writes these root strings
in the app’s generated property list (Info.plist) when `AppleAttributionEnabled`
is on. Changing the conversion writer leaves the copy destination unchanged.

| Apple framework | Key | Default value |
| --- | --- | --- |
| [SKAdNetwork](https://developer.apple.com/documentation/bundleresources/information-property-list/nsadvertisingattributionreportendpoint) | `NSAdvertisingAttributionReportEndpoint` | `https://shpl.app` |
| [AdAttributionKit](https://developer.apple.com/documentation/adattributionkit/configuring-an-advertised-app) | `AttributionCopyEndpoint` | `https://shpl.app` |

To receive the copies yourself, add `protected override string PostbackDomain => "example.org";`
inside the class and replace the example with your registered domain.
Use a bare domain without a scheme, subdomain, port or path. Apple determines
the path and uses the registrable domain. Check that you control it. The
processor refuses a conflicting destination instead of replacing it.

Start from a clean export when changing settings, domains or writers. An
unchanged export marked by this processor is rejected after disabling copies.
Other tools can strip XML comments, so always inspect the final archived
app's property list after all build steps. Check a clean disabled build as
well. Neither key grants consent, displays a tracking prompt or sends an
AdServices token. On a device, verify the choice and conversion flow below
and check that the receiver accepts Apple's signed test copies.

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
