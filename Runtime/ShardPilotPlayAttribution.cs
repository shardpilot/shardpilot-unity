using System;

namespace ShardPilot
{
    public static partial class ShardPilotSdk
    {
        private static ShardPilotAttributionQueue _attribution;

        // Only one platform runs per player. Never call a native API under Gate.
        private static ShardPilotAttributionQueue DetachAttributionLocked()
        {
            var previous = _attribution;
            _attribution = null;
            return previous;
        }

        private static void RetireAttribution(ShardPilotAttributionQueue work)
        {
            if (work == null) return;
            if (ShardPilotHostLifecycle.IsMainThread) work.Stop();
            else ShardPilotDispatcher.RunOnMainThread(work.Stop);
        }

        internal static void TickAttribution()
        {
            var work = _attribution;
            if (work != null && !work.Tick(ShardPilotAnalyticsClock.UnixMs(ShardPilotWaitClock.UtcNow)) && work == _attribution)
                _attribution = null;
        }

        /// <summary>On the main thread, attest the game's current attribution choice for this
        /// anonymous installation. Call again after each launch. Success means locally recorded,
        /// never permission for another purpose or proof of delivery.</summary>
        public static ShardPilotResult SetPlayAttributionConsent(bool granted, string choiceId, string policyVersion = null, string evidenceRef = null)
            => SetAttributionChoice(false, granted, choiceId, policyVersion, evidenceRef, false);

        /// <summary>Reassert the current iOS choice each launch. Only a completed adult
        /// declaration qualifies. Withdrawal never needs an age or notice.</summary>
        public static ShardPilotResult SetAppleAttributionConsent(bool granted, string choiceId,
            string policyVersion = null, string evidenceRef = null, bool confirmedAdult = false)
            => SetAttributionChoice(true, granted, choiceId, policyVersion, evidenceRef, confirmedAdult);

        private static ShardPilotResult SetAttributionChoice(bool apple, bool granted, string choiceId,
            string policyVersion, string evidenceRef, bool confirmedAdult)
        {
            if (!ShardPilotHostLifecycle.IsMainThread)
                return new ShardPilotResult(false, "main_thread_required", false);
#if UNITY_IOS && !UNITY_EDITOR
            if (!apple) return new ShardPilotResult(false, "play_unavailable", false);
#else
            if (apple) return new ShardPilotResult(false, "apple_unavailable", false);
#endif
            var previous = _attribution;
            if (previous != null && !previous.IsWithdrawal)
            {
                previous.Stop();
                _attribution = null;
            }
            var client = Client;
            if (client == null) return new ShardPilotResult(false, "not_initialized", false);
#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
#if UNITY_IOS
            var result = client.BeginAppleAttribution(granted, choiceId, policyVersion, evidenceRef, confirmedAdult,
                () => Client == client, AppleAttributionNative.Instance, out var next);
#else
            var result = client.BeginPlayAttribution(granted, choiceId, policyVersion, evidenceRef, () => Client == client,
                () => new ShardPilotPlayReferrer(), out var next);
#endif
            if (!result.Success) return result;
            lock (Gate)
            {
                if (client != _client) return new ShardPilotResult(false, "shutdown", false);
                _attribution = next;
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
        // The host reasserts this purpose each launch. The referrer job can finish before a tap.
        private Func<bool> _playChoice;
        internal bool PlayAttributionAllowed => _playChoice?.Invoke() == true;

        internal ShardPilotResult BeginPlayAttribution(bool granted, string choiceId, string policyVersion, string evidenceRef,
            Func<bool> installed, Func<IPlayReferrerConnection> connect, out ShardPilotAttributionQueue work)
        {
            _playChoice = null;
            return BeginAttribution(granted, choiceId, policyVersion, evidenceRef, installed, connect, null, out work);
        }

        internal ShardPilotResult BeginAppleAttribution(bool granted, string choiceId, string policyVersion, string evidenceRef,
            bool confirmedAdult, Func<bool> installed, IAppleAttributionNative native, out ShardPilotAttributionQueue work)
        {
            work = null;
            if (!_config.AppleAttributionEnabled) return new ShardPilotResult(false, "apple_disabled", false);
            if (granted && !confirmedAdult) return new ShardPilotResult(false, "apple_ineligible", false);
            return BeginAttribution(granted, choiceId, policyVersion, evidenceRef, installed, null,
                new AppleAttribution(native, _config.AppleConversionUpdatesEnabled), out work);
        }

        private ShardPilotResult BeginAttribution(bool granted, string choiceId, string policyVersion, string evidenceRef,
            Func<bool> installed, Func<IPlayReferrerConnection> connect, AppleAttribution apple, out ShardPilotAttributionQueue work)
        {
            work = null;
            if (apple == null && !_config.PlayInstallReferrerEnabled) return new ShardPilotResult(false, "play_disabled", false);
            if (_tokenManager != null || string.IsNullOrEmpty(_config.PublishableKey) ||
                _config.Source != ShardPilotSource.Client || _consentConfiguredActorInvalid ||
                string.IsNullOrWhiteSpace(_config.AnonymousId) || System.Text.Encoding.UTF8.GetByteCount(_config.AnonymousId) > 512 ||
                !_config.IngestUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return new ShardPilotResult(false, apple == null ? "play_scope_invalid" : "apple_scope_invalid", false);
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

            if (!current()) return new ShardPilotResult(false, apple == null ? "play_unavailable" : "apple_unavailable", false);
            var queue = new ShardPilotAttributionQueue(_config, _settingsStore, current, connect,
                _httpSender ?? new ShardPilotUnityHttpRequestSender(), apple);
            if (!queue.Begin((granted ? "grant:" : "deny:") + choiceId, granted ? policyVersion : null, granted ? evidenceRef : null,
                ShardPilotAnalyticsClock.UnixMs(ShardPilotWaitClock.UtcNow), ShardPilotAnalyticsClock.UnixMs(_utcNow())))
                return new ShardPilotResult(false, apple == null ? "play_storage_unavailable" : "apple_storage_unavailable", true);
            if (apple == null && granted) _playChoice = current;
            work = queue;
            return ShardPilotResult.Ok;
        }
    }
}
