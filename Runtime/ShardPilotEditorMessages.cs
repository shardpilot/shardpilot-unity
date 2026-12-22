using System;
using System.Collections.Generic;

namespace ShardPilot
{
    /// <summary>
    /// Emits concise, once-per-run onboarding notices in the Unity Editor and
    /// development builds so a developer testing the SDK sees why nothing was
    /// sent, when the first events landed, or why the first request was refused.
    /// Silent in release builds and never echoes arbitrary server text or secrets.
    /// </summary>
    internal static class ShardPilotEditorMessages
    {
        private static readonly object Gate = new object();
        private static bool _seenChoice;
        private static bool _seenConnected;
        private static bool _seenRefused;
        // The engine answers this on its main thread only, and batches settle
        // on the worker, so a client reads it once when it is created.
        private static volatile bool _development;

        internal static void ReadBuildKind()
        {
            try { _development = UnityEngine.Debug.isDebugBuild; }
            catch { /* A client created off the main thread prints no notices. */ }
        }

        private static readonly HashSet<string> AllowedReasons = new HashSet<string>(StringComparer.Ordinal)
        {
            "validation_failed",
            "schema_not_found",
            "invalid_event",
            "unauthorized",
            "forbidden",
            "invalid_token",
            "rate_limited",
            "suppressed_no_consent",
            "rejected"
        };

        internal static void NotifyChoice()
        {
            if (!_development) return;
            lock (Gate)
            {
                if (_seenChoice) return;
                _seenChoice = true;
            }

            Emit(
                "ShardPilot sends nothing yet: no analytics choice was made. " +
                "Call ShardPilotSdk.SetConsent(true) from your consent dialog. To test now, call it once yourself.");
        }

        internal static void NotifyConnected(ShardPilotConfig config)
        {
            if (!_development || config == null) return;
            lock (Gate)
            {
                if (_seenConnected) return;
                _seenConnected = true;
            }

            Emit(
                "ShardPilot is connected: the first events reached " +
                Scope(config.AppKey) + ", " + Scope(config.EnvironmentKey) + ".");
        }

        internal static void NotifyRefused(ShardPilotConfig config, int status, string reason)
        {
            if (!_development || config == null) return;
            if (status < 100 || status > 599) return;
            lock (Gate)
            {
                if (_seenRefused) return;
                _seenRefused = true;
            }

            var code = !string.IsNullOrEmpty(reason) && AllowedReasons.Contains(reason)
                ? reason
                : "request_refused";
            Emit(
                "ShardPilot was refused (" + status + ", " + code +
                "): check the SDK key and the environment " + Scope(config.EnvironmentKey) + ".");
        }

        internal static void ResetForTests()
        {
            lock (Gate)
            {
                _seenChoice = false;
                _seenConnected = false;
                _seenRefused = false;
            }
        }

        private static string Scope(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 64 || value.StartsWith("sp_", StringComparison.Ordinal))
                return "(configured)";
            for (var i = 0; i < value.Length; i++)
            {
                var c = value[i];
                var ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                         (c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-';
                if (!ok) return "(configured)";
            }

            return value;
        }

        private static void Emit(string line)
        {
            try
            {
                UnityEngine.Debug.Log(line);
            }
            catch
            {
                // Onboarding log sinks cannot change SDK delivery semantics.
            }
        }
    }
}
