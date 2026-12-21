using System.Collections.Generic;
using ShardPilot;
using UnityEngine;
using Debug = UnityEngine.Debug;

public sealed class ShardPilotQuickstart : MonoBehaviour
{
    private void Awake()
    {
        ShardPilotSdk.Initialize(new ShardPilotConfig
        {
            PublishableKey = "sp_replace_me",
            WorkspaceKey = "workspace_example",
            AppKey = "app_example",
            EnvironmentKey = "develop",
            AppVersion = Application.version
        });
    }

    private bool analyticsReady;

    // A configured crash key enables crash reporting separately. To opt out,
    // call ShardPilotSdk.SetCrashReportingEnabled(false). Forced-minor denial
    // suppresses crash capture. Ordinary denial omits analytics context.
    //
    // Call this from the consent UI for both acceptance and withdrawal.
    // A refusal keeps this sample inactive. Warnings can accompany an
    // applied decision and report work such as a pending receipt write.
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

        if (analyticsReady) return;
        analyticsReady = ShardPilotSdk.SessionStart();
        if (!analyticsReady) return;

        ShardPilotSdk.Track("app.screen_view", new Dictionary<string, object>
        {
            {"screen_name", "main_menu"}
        });
    }

    // NO SHUTDOWN CODE, deliberately. The SDK installs its own lifecycle host
    // and, on the quit and pause callbacks Unity raises, SYNCHRONOUSLY retries
    // the writes it still owes — pending events where a spool exists, and the
    // consent receipt. That is one retry, not a guarantee: a backend that is
    // still refusing writes leaves the receipt in memory and quitting destroys
    // it, which is why SetConsent's return value is checked above. For the
    // ordinary case a quickstart owes nothing here.
    //
    // Calling CloseAsync from OnApplicationQuit would be worse than nothing:
    // that callback returns void, so the first await hands control back to
    // Unity and the continuation may never run.
    //
    // Holding the quit open for the final NETWORK flush is a real thing to
    // want, and it is genuinely harder than it looks — see "Shutdown" in the
    // README for the contract and the four cases such a barrier has to get
    // right before it is an improvement on this.
}
