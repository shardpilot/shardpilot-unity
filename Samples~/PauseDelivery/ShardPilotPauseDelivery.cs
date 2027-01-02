using System;
using System.Collections;
using System.Collections.Generic;
using ShardPilot;
using UnityEngine;

// Use an isolated test app. Record only the synthetic run code and outcomes.
public sealed class ShardPilotPauseDelivery : MonoBehaviour
{
    [SerializeField] private string ingestUrl = "https://ingest.example.com";
    [SerializeField] private string publishableKey = "sp_local_placeholder";
    [SerializeField] private string workspaceKey = "workspace_example";
    [SerializeField] private string appKey = "pause-delivery";
    // Use the environment key shown in the setup wizard.
    [SerializeField] private string environmentKey = "development";

    private enum Trial { Home20, Swipe20, Swipe5 }
    [SerializeField] private Trial trial = Trial.Home20;

    private string status = "One test session, 20 numbered events";
    private bool started;

    private void OnGUI()
    {
        int size = Math.Max(18, Math.Min(Screen.width, Screen.height) / 26);
        var label = new GUIStyle(GUI.skin.label) { fontSize = size, alignment = TextAnchor.MiddleCenter, wordWrap = true };
        GUI.Label(new Rect(0, Screen.height * 0.18f, Screen.width, size * 5), status, label);
        if (started) return;

        var button = new GUIStyle(GUI.skin.button) { fontSize = size };
        if (GUI.Button(new Rect(Screen.width * 0.05f, Screen.height * 0.52f, Screen.width * 0.9f, size * 3),
            "Allow test analytics and start", button))
        {
            started = true;
            StartCoroutine(Play());
        }
        if (GUI.Button(new Rect(Screen.width * 0.05f, Screen.height * 0.74f, Screen.width * 0.9f, size * 3),
            "Decline and stop", button))
        {
            started = true;
            status = "Test skipped";
        }
    }

    private IEnumerator Play()
    {
        ShardPilotSdk.Initialize(new ShardPilotConfig
        {
            PublishableKey = publishableKey,
            IngestUrl = ingestUrl,
            WorkspaceKey = workspaceKey,
            AppKey = appKey,
            EnvironmentKey = environmentKey,
            AppVersion = "pause-" + trial,
            BatchSize = 25,
            FlushInterval = TimeSpan.FromMinutes(2),
            SpoolEnabled = true
        });
        var result = ShardPilotSdk.SetConsent(true);
        var run = Guid.NewGuid().ToString("N").Substring(0, 12);
        if (!result.Success || !ShardPilotSdk.SessionStart("pause-" + run))
        {
            status = "Start refused. Check the test configuration.";
            yield break;
        }
        for (var i = 1; i <= 20; i++)
        {
            status = run + "   " + (i - 1) + " / 20";
            if (trial == Trial.Swipe5 && i == 6)
            {
                status += "\nSwipe now";
                yield break;
            }
            yield return new WaitForSecondsRealtime(1);
            if (!ShardPilotSdk.Track("app.feature_used", new Dictionary<string, object>
                { { "feature_key", "pause_probe" }, { "run", run }, { "number", i } }))
            {
                status = run + "   Event refused at " + i;
                yield break;
            }
        }
        status = run + "   20 / 20\nLeave now";
    }
}
