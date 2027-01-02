# ShardPilot for Unity

Send analytics events, crash reports, and Remote Config requests from Unity games to ShardPilot with zero third-party runtime dependencies. The SDK starts closed to analytics until the player chooses, manages sessions, and saves eligible events for retry after a restart.

**With an AI coding tool:** give Claude Code, Cursor or another one this link, and it does all of the below: [`.claude/skills/connect-a-game/SKILL.md`](.claude/skills/connect-a-game/SKILL.md).

## Installation

Requires Unity `2022.3` or later. Add the package to your project's Packages/manifest.json:

```json
{
  "dependencies": {
    "com.shardpilot.unity": "https://github.com/shardpilot/shardpilot-unity.git#v0.29.0-alpha"
  }
}
```

## Send your first event

Copy the workspace and app keys and one publishable SDK key for each environment from the setup wizard, replace the placeholders below, and attach the component to a GameObject in your startup scene. Set `IngestUrl` only if your wizard gives a host other than `https://ingest.shardpilot.com`.

If you initialize the SDK again when a player returns to the menu, the current session ends and the sample starts another.

The block below is a verbatim copy of `Samples~/BasicTelemetry/ShardPilotQuickstart.cs`:

```csharp
using ShardPilot;
using UnityEngine;
using Debug = UnityEngine.Debug;

public sealed class ShardPilotQuickstart : MonoBehaviour
{
#if UNITY_EDITOR || DEVELOPMENT_BUILD
    // For your own local test, set this to true and press Play.
    // Use a test environment and restore null before shipping.
    private static readonly bool? AnswerWhileTesting = null;
#endif

    private bool analyticsReady;

    private void Awake()
    {
        // Returning to the menu keeps the current visit.
        if (ShardPilotSdk.Client != null) return;

        ShardPilotSdk.Initialize(new ShardPilotConfig
        {
            WorkspaceKey = "workspace_example",
            AppKey = "app_example",
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            // Use the environment key shown in the setup wizard.
            EnvironmentKey = "development",
            PublishableKey = "sp_replace_me",
#else
            // The builds that players get.
            EnvironmentKey = "production",
            PublishableKey = "sp_replace_me",
#endif
            AppVersion = Application.version
        });

        var choice = ShardPilotSdk.ConsentState;
        if (choice == ShardPilotConsentState.Granted)
        {
            StartFirstSession();
        }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        else if (choice == ShardPilotConsentState.Unknown && AnswerWhileTesting.HasValue)
        {
            OnAnalyticsConsentChanged(AnswerWhileTesting.Value);
        }
#endif
    }

    // Connect both choices in your consent dialog to this method.
    public void OnAnalyticsConsentChanged(bool granted)
    {
        var consent = ShardPilotSdk.SetConsent(granted);
        foreach (var warning in consent.Warnings)
        {
            Debug.LogWarning("ShardPilot: consent warning (" + warning + ").");
        }

        if (!consent.Success || !granted)
        {
            analyticsReady = false;
            if (!consent.Success)
            {
                Debug.LogWarning("ShardPilot: consent decision refused (" + consent.Error + ").");
            }
            return;
        }

        StartFirstSession();
    }

    private void StartFirstSession()
    {
        if (analyticsReady) return;
        analyticsReady = ShardPilotSdk.SessionStart();
    }
}
```

For a quick local check in the Unity Editor or a development build, change `AnswerWhileTesting` to `true` and press Play. The SDK remembers that choice, and a remembered choice hides your question: use a test installation, with a product name of its own, and restore `null` afterward. Release builds ignore the test toggle. In your game, connect your consent dialog's allow and decline buttons to `OnAnalyticsConsentChanged(bool granted)`.

Only an accepted grant starts a session. **`SessionStart()` is yours to call**, at every start that finds a yes and after a new one, as the component does. It sends `app.session_started`; without it a player who only opens the game is not counted. A second call begins a second visit. The first admitted event goes out without waiting for the regular flush interval. In some places a game may start without asking the player's age: see [Start without the age question](Documentation~/sdk-reference.md#start-without-the-age-question).

## See the event

Open **Settings → Events → DebugView** in the same app and environment and look for `app.session_started`. Keep Play mode running briefly so the consent receipt and first batch finish sending.

## Report crashes

Add the crash address and its own key to the configuration:

```csharp
CrashUrl = "https://crash.example.com",
CrashKey = "sp_replace_me",
```

Uncaught exceptions are reported from then on. They do not wait for the answer about analytics; without a yes they carry no player ID. To send them only after a yes, call `ShardPilotSdk.SetCrashReportingEnabled(ShardPilotSdk.ConsentState == ShardPilotConsentState.Granted)` right after `Initialize` and after every answer. See [crash capture](Documentation~/sdk-reference.md#crash-capture).

## If nothing arrives

- Check the Unity Console for initialization, consent, or transport warnings. While no choice is recorded, this component waits for your consent dialog. A stored denial stays closed until the player grants consent.
- In the Unity Editor and development builds, the SDK logs once when an event is held for a missing choice, once when the first events arrive, and once on the first refused request. Release builds keep these onboarding notices off.
- Check that `PublishableKey`, `WorkspaceKey`, `AppKey`, and `EnvironmentKey` match the app and environment you are viewing. Never place a server token in a client build.
- An HTTP 202 response can still contain rejected events. Check [batch verdicts](Documentation~/sdk-reference.md#batch-verdicts) if the request succeeded but the event is missing.

## Reference

- [Full SDK reference](Documentation~/sdk-reference.md) — configuration, wire contract, consent, core helpers (`ScreenView`, `FeatureUsed`, `StartTutorial`), optional `ShardPilot.Unity.Gameplay` assembly, offline spools, crash capture, Remote Config, Promotions, and compatibility
- [iOS privacy manifest](Documentation~/ios-privacy.md) · [Pause delivery](Documentation~/pause-delivery.md) · [Android exit history](Documentation~/android-exit-history.md) · [Play install attribution](Documentation~/play-install-attribution.md) · [Apple attribution](Documentation~/apple-attribution.md)
- [AI-assisted integration skill](.claude/skills/shardpilot-unity-integration/SKILL.md)
- [Release notes](CHANGELOG.md) · [Security](SECURITY.md) · [License](LICENSE)
