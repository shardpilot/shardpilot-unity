using System;

namespace ShardPilot
{
    public static partial class ShardPilotSdk
    {
        private static ShardPilotAttributionQueue _playAttribution;

        // Detach with the client under Gate. Never call Java under this lock.
        private static ShardPilotAttributionQueue DetachPlayLocked()
        {
            var previous = _playAttribution;
            _playAttribution = null;
            return previous;
        }

        private static void RetirePlay(ShardPilotAttributionQueue work)
        {
            if (work == null) return;
            if (ShardPilotHostLifecycle.IsMainThread) work.Stop();
            else ShardPilotDispatcher.RunOnMainThread(work.Stop);
        }

        internal static void TickPlayAttribution()
        {
            var work = _playAttribution;
            if (work != null && !work.Tick(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) && work == _playAttribution)
                _playAttribution = null;
        }

        /// <summary>On the main thread, attest the game's current attribution choice for this
        /// anonymous installation. Call again after each launch. Success means locally recorded,
        /// never permission for another purpose or proof of delivery.</summary>
        public static ShardPilotResult SetPlayAttributionConsent(bool granted, string choiceId, string policyVersion = null, string evidenceRef = null)
        {
            if (!ShardPilotHostLifecycle.IsMainThread)
                return new ShardPilotResult(false, "main_thread_required", false);
            var previous = _playAttribution;
            if (previous != null && !previous.IsWithdrawal)
            {
                previous.Stop();
                _playAttribution = null;
            }
            var client = Client;
            if (client == null) return new ShardPilotResult(false, "not_initialized", false);
#if UNITY_ANDROID && !UNITY_EDITOR
            var result = client.BeginPlayAttribution(granted, choiceId, policyVersion, evidenceRef, () => Client == client,
                () => new ShardPilotPlayReferrer(), out var next);
            if (!result.Success) return result;
            lock (Gate)
            {
                if (client != _client) return new ShardPilotResult(false, "shutdown", false);
                _playAttribution = next;
            }
            previous?.Stop();
            return result;
#else
            return new ShardPilotResult(false, "play_unavailable", false);
#endif
        }
    }

    public sealed partial class ShardPilotClient
    {
        internal ShardPilotResult BeginPlayAttribution(bool granted, string choiceId, string policyVersion, string evidenceRef,
            Func<bool> installed, Func<IPlayReferrerConnection> connect, out ShardPilotAttributionQueue work)
        {
            work = null;
            if (!_config.PlayInstallReferrerEnabled) return new ShardPilotResult(false, "play_disabled", false);
            if (_tokenManager != null || string.IsNullOrEmpty(_config.PublishableKey) ||
                _config.Source != ShardPilotSource.Client || _consentConfiguredActorInvalid ||
                string.IsNullOrWhiteSpace(_config.AnonymousId) || System.Text.Encoding.UTF8.GetByteCount(_config.AnonymousId) > 512 ||
                !_config.IngestUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return new ShardPilotResult(false, "play_scope_invalid", false);
            if (!ShardPilotAttributionWire.Reference(choiceId) || (granted && (!ShardPilotAttributionWire.Reference(policyVersion) || !ShardPilotAttributionWire.Reference(evidenceRef))))
                return new ShardPilotResult(false, "attribution_choice_invalid", false);
            long epoch;
            lock (_gate) epoch = _consentDenialEpoch;
            bool current()
            {
                if (!installed()) return false;
                lock (_gate)
                    return !_closed && !_closeRequested && !_closeStarted && !HostRetiring &&
                        !_consentOutbox.IsDisowned && (!granted || (_consentDenialEpoch == epoch &&
                        _consentState != ShardPilotConsentState.DeniedForcedMinor && !ConsentPurgeOwed));
            }

            if (!current()) return new ShardPilotResult(false, "play_unavailable", false);
            var queue = new ShardPilotAttributionQueue(_config, _settingsStore, current, connect,
                _httpSender ?? new ShardPilotUnityHttpRequestSender());
            if (!queue.Begin((granted ? "grant:" : "deny:") + choiceId, granted ? policyVersion : null, granted ? evidenceRef : null,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))
                return new ShardPilotResult(false, "play_storage_unavailable", true);
            work = queue;
            return ShardPilotResult.Ok;
        }
    }
}
