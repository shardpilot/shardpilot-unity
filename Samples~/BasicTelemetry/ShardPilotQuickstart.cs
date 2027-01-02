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
