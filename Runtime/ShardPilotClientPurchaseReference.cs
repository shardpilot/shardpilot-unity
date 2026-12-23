#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace ShardPilot
{
    /// <summary>
    /// The outcome of <see cref="ShardPilotSdk.FetchPurchaseReference"/>. On
    /// success, <see cref="Reference"/> is an opaque lowercase UUID that the
    /// game passes unchanged to its store checkout: Google Play's obfuscated
    /// account ID or the App Store's app account token. Otherwise
    /// <see cref="Error"/> is one of the codes below and no reference is given.
    /// </summary>
    public sealed class ShardPilotPurchaseReferenceResult
    {
        /// <summary>The client is closed or shutting down.</summary>
        public const string NotInitialized = "not_initialized";
        /// <summary>Local admission or server verification is missing.</summary>
        public const string ConsentRequired = "consent_required";
        /// <summary>The request did not reach the service.</summary>
        public const string Offline = "offline";
        /// <summary>Purchase references are switched off in this build or on the server.</summary>
        public const string Disabled = "disabled";
        /// <summary>Any other refusal or an unreadable answer.</summary>
        public const string Unavailable = "unavailable";

        public bool Success { get; internal set; }
        public string? Reference { get; internal set; }
        public string? Error { get; internal set; }

        internal static ShardPilotPurchaseReferenceResult Ok(string reference)
        {
            return new ShardPilotPurchaseReferenceResult { Success = true, Reference = reference };
        }

        internal static ShardPilotPurchaseReferenceResult Failure(string error)
        {
            return new ShardPilotPurchaseReferenceResult { Success = false, Error = error };
        }
    }

    // The issuer exchange: one POST with the configured scope keys and the
    // installation's anonymous identifier, answered by one opaque reference.
    internal static class ShardPilotPurchaseReferenceWire
    {
        internal const string Path = "/v1/purchase-references";
        private static readonly Regex CanonicalUuid = new Regex(
            // \A and \z: in .NET, $ also matches before a final newline.
            "\\A[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\\z", RegexOptions.CultureInvariant);

        internal static ShardPilotHttpRequest BuildRequest(ShardPilotConfig config, string actor)
        {
            var body = new StringBuilder("{");
            Append(body, "workspace_key", config.WorkspaceKey);
            Append(body, "app_key", config.AppKey);
            Append(body, "environment_key", config.EnvironmentKey);
            Append(body, "actor_identifier", actor);
            body.Append('}');
            return new ShardPilotHttpRequest
            {
                Method = "POST",
                ContentType = "application/json",
                Url = config.IngestUrl!.TrimEnd('/') + Path,
                Bearer = config.PublishableKey,
                Timeout = config.HttpTimeout,
                Body = body.ToString(),
                RefuseRedirects = true
            };
        }

        private static void Append(StringBuilder builder, string name, string? value)
        {
            if (builder.Length > 1) builder.Append(',');
            ShardPilotJson.AppendQuoted(builder, name);
            builder.Append(':');
            ShardPilotJson.AppendQuoted(builder, value ?? string.Empty);
        }

        // Only a 200 carrying one canonical, nonzero lowercase UUID is a
        // reference. The two named refusals keep their meaning; anything else,
        // including an unreadable body, is unavailable. No server text is kept.
        internal static ShardPilotPurchaseReferenceResult Classify(ShardPilotHttpResponse? response)
        {
            if (response == null || response.TransportError)
                return ShardPilotPurchaseReferenceResult.Failure(ShardPilotPurchaseReferenceResult.Offline);
            if (response.StatusCode == 200)
            {
                var reference = Field(response.Body, "purchase_reference");
                return reference != null && CanonicalUuid.IsMatch(reference) &&
                    reference != "00000000-0000-0000-0000-000000000000"
                    ? ShardPilotPurchaseReferenceResult.Ok(reference)
                    : ShardPilotPurchaseReferenceResult.Failure(ShardPilotPurchaseReferenceResult.Unavailable);
            }

            var error = Field(response.Body, "error");
            if (response.StatusCode == 403 && error == "consent_required")
                return ShardPilotPurchaseReferenceResult.Failure(ShardPilotPurchaseReferenceResult.ConsentRequired);
            if (response.StatusCode == 503 && error == "purchase_reference_disabled")
                return ShardPilotPurchaseReferenceResult.Failure(ShardPilotPurchaseReferenceResult.Disabled);
            return ShardPilotPurchaseReferenceResult.Failure(ShardPilotPurchaseReferenceResult.Unavailable);
        }

        private static string? Field(string? body, string name)
        {
            Dictionary<string, object> values;
            Dictionary<string, string> raw;
            if (string.IsNullOrEmpty(body) || !ShardPilotJsonParser.TryParseUniqueObject(body, out values, out raw))
                return null;
            object value;
            return values.TryGetValue(name, out value) ? value as string : null;
        }
    }

    public sealed partial class ShardPilotClient
    {
        private string? _purchaseReference;
        private long _purchaseReferenceEpoch;
        private NonObjectionAdmission? _purchaseReferenceBasis;

        private bool PurchaseAdmissionCurrentLocked(long epoch, NonObjectionAdmission? basis) =>
            !IntakeClosed && _consentDenialEpoch == epoch &&
            (basis == null ? _consentState == ShardPilotConsentState.Granted :
                ReferenceEquals(basis, _nonObjectionAdmission) && NonObjectionAdmittedLocked && basis.AdultAcknowledged &&
                basis.Kind == "anon" && string.Equals(basis.Actor, _config.AnonymousId, StringComparison.Ordinal));
        private List<Action<ShardPilotPurchaseReferenceResult>>? _purchaseReferenceWaiters;

        /// <summary>
        /// The purchase reference last issued to this client's anonymous
        /// installation, or null. It is held in memory only and is served
        /// only while the original grant or acknowledged non-objection is current.
        /// </summary>
        public string? PurchaseReference
        {
            get
            {
                lock (_gate)
                {
                    return PurchaseAdmissionCurrentLocked(_purchaseReferenceEpoch, _purchaseReferenceBasis) ? _purchaseReference : null;
                }
            }
        }

        /// <summary>
        /// Requests the purchase reference for this installation. Requires
        /// <see cref="ShardPilotConfig.PurchaseReferenceEnabled"/>, a publishable
        /// key, an anonymous identifier and an analytics grant or a current
        /// acknowledged non-objection of an eligible adult. Otherwise the callback gets
        /// <see cref="ShardPilotPurchaseReferenceResult.ConsentRequired"/>. One
        /// request is in flight at a time and a second caller shares its answer;
        /// nothing is retried automatically. The callback runs once on the
        /// captured host thread while this owner is live. Returns false when no
        /// request starts; live refusals still notify.
        /// </summary>
        public bool FetchPurchaseReference(Action<ShardPilotPurchaseReferenceResult>? callback)
        {
            if (!_fetchCallbackHost.IsLive || !FetchOwnerCurrent) return false;
            long epoch = 0;
            NonObjectionAdmission? basis = null;
            // Delivery is queued to the host; a reference reaches game code only
            // while its original admission is still current.
            callback = _fetchCallbackHost.WrapCallback(callback, () => FetchOwnerCurrent, result =>
            {
                if (!result.Success) return result;
                lock (_gate)
                {
                    return PurchaseAdmissionCurrentLocked(epoch, basis)
                        ? result
                        : ShardPilotPurchaseReferenceResult.Failure(ShardPilotPurchaseReferenceResult.ConsentRequired);
                }
            });
            string? refusal = null;
            string actor;
            lock (_gate)
            {
                actor = _config.AnonymousId;
                epoch = _consentDenialEpoch;
                if (_consentState == ShardPilotConsentState.Unknown) basis = _nonObjectionAdmission;
                if (IntakeClosed) refusal = ShardPilotPurchaseReferenceResult.NotInitialized;
                else if (!_config.PurchaseReferenceEnabled) refusal = ShardPilotPurchaseReferenceResult.Disabled;
                else if (!PurchaseAdmissionCurrentLocked(epoch, basis))
                {
                    _purchaseReference = null;
                    refusal = ShardPilotPurchaseReferenceResult.ConsentRequired;
                }
                else if (string.IsNullOrEmpty(actor) || string.IsNullOrEmpty(_config.PublishableKey) ||
                    string.IsNullOrEmpty(_config.IngestUrl) || _httpSender == null)
                    refusal = ShardPilotPurchaseReferenceResult.Unavailable;
                else if (_purchaseReferenceWaiters != null)
                {
                    _purchaseReferenceWaiters.Add(callback);
                    return true;
                }
                else _purchaseReferenceWaiters = new List<Action<ShardPilotPurchaseReferenceResult>> { callback };
            }

            if (refusal != null)
            {
                InvokePurchaseReferenceCallback(callback, ShardPilotPurchaseReferenceResult.Failure(refusal));
                return false;
            }

            // The body carries the installation identifier, so the sender
            // rechecks admission immediately before anything leaves.
            var request = ShardPilotPurchaseReferenceWire.BuildRequest(_config, actor);
            request.BeforeSend = () =>
            {
                lock (_gate)
                {
                    return PurchaseAdmissionCurrentLocked(epoch, basis);
                }
            };
            try
            {
                _httpSender!.Send(request, response => CompletePurchaseReference(epoch, basis, response));
            }
            catch
            {
                CompletePurchaseReference(epoch, basis, null);
            }
            return true;
        }

        // A reference counts only for the consent epoch it was asked in: a
        // later denial, a regrant or a close turns a late answer into a refusal
        // and leaves nothing cached. Only a request that never reached the
        // service keeps an earlier reference.
        private void CompletePurchaseReference(long epoch, NonObjectionAdmission? basis, ShardPilotHttpResponse? response)
        {
            var result = ShardPilotPurchaseReferenceWire.Classify(response);
            List<Action<ShardPilotPurchaseReferenceResult>>? waiters;
            lock (_gate)
            {
                waiters = _purchaseReferenceWaiters;
                _purchaseReferenceWaiters = null;
                if (IntakeClosed)
                    result = ShardPilotPurchaseReferenceResult.Failure(ShardPilotPurchaseReferenceResult.NotInitialized);
                else if (!PurchaseAdmissionCurrentLocked(epoch, basis))
                    result = ShardPilotPurchaseReferenceResult.Failure(ShardPilotPurchaseReferenceResult.ConsentRequired);
                if (result.Success)
                {
                    _purchaseReference = result.Reference;
                    _purchaseReferenceEpoch = epoch;
                    _purchaseReferenceBasis = basis;
                }
                else if (result.Error != ShardPilotPurchaseReferenceResult.Offline) _purchaseReference = null;
            }

            if (waiters == null) return;
            foreach (var waiter in waiters) InvokePurchaseReferenceCallback(waiter, result);
        }

        private static void InvokePurchaseReferenceCallback(
            Action<ShardPilotPurchaseReferenceResult>? callback, ShardPilotPurchaseReferenceResult result)
        {
            if (callback == null) return;
            try
            {
                callback(result);
            }
            catch
            {
                // The callback is game code; never let it break the SDK.
            }
        }
    }
}
