#nullable disable annotations
using NonObjectionRecord = System.Collections.Generic.IDictionary<string, object>;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ShardPilot
{
    public sealed partial class ShardPilotClient
    {
        private long _nonObjectionRecordingGeneration;

#nullable enable annotations
        /// <summary>Submits one host declaration. The latest host call supersedes any pending one,
        /// which completes with non_objection_superseded. Events are taken from this call on and wait, saved on the device,
        /// until the service has recorded the declaration. A recorded acknowledgement does not grant consent.
        /// The declaration names an eligible adult, or says that nobody asked the player's age. The second form is for places whose
        /// rules allow a start without the question (<see cref="ShardPilotAgeAdsRules.StartWithoutAgeQuestion"/>). The error
        /// age_question_required then means: ask the age now. Declare an adult who tells the age later in the same way: nothing that
        /// was taken before is lost.</summary>
        public void RecordNonObjection(NonObjectionRecord? record, Action<ShardPilotResult> callback)
#nullable restore annotations
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            var elapsed = Stopwatch.StartNew();
            var snapshot = ShardPilotNonObjection.Snapshot(record, out var error);
            var declaration = snapshot == null ? null : ShardPilotJson.CaptureMap(snapshot.ToMap());
            var ageNotAsked = snapshot != null && snapshot.AgeNotAsked;
            long generation, denialEpoch;
            string user, anonymous, workspace, app, environment, endpoint, publishable;
            TimeSpan budget;
            lock (_gate)
            {
                _ = NonObjectionAdmittedLocked; // An episode whose player, scope or choice has changed ends here.
                generation = ++_nonObjectionRecordingGeneration; denialEpoch = _consentDenialEpoch;
                // The same declaration made again goes on with the same episode: its events wait for this answer. So does that of an
                // adult whom nobody had asked before: the service keeps both records.
                var episode = _nonObjectionAdmission;
                if (declaration != null && episode != null && (episode.Declaration == declaration || (episode.AgeNotAsked && !ageNotAsked)))
                {
                    episode.Generation = generation; episode.Declaration = declaration; episode.AgeNotAsked = ageNotAsked;
                }
                else RetireNonObjectionAdmissionLocked();
                _nonObjectionRetryNotBefore = DateTime.MinValue;
                user = _config.UserId; anonymous = _config.AnonymousId;
                workspace = _config.WorkspaceKey; app = _config.AppKey; environment = _config.EnvironmentKey;
                endpoint = _consentEndpoint; publishable = _config.PublishableKey; budget = _config.HttpTimeout;
            }
            var finished = 0; var lastRetryAfter = TimeSpan.Zero;
            Action<string> cancel = null; var ended = new CancellationTokenSource();
            ShardPilotConsentOutboxEntry retained = null;
            void finish(ShardPilotResult result)
            {
                if (Interlocked.Exchange(ref finished, 1) != 0) return;
                try { callback(result); } catch { /* Host callbacks cannot break completion. */ }
            }
            // The submission is over. A callback that ran out of time was answered earlier, and the submission went on without it.
            void leave(ShardPilotResult result)
            {
                Interlocked.CompareExchange(ref _nonObjectionCancel, null, cancel);
                lock (_gate) if (generation == _nonObjectionRecordingGeneration) _nonObjectionRetryNotBefore = DateTime.MinValue;
                finish(result);
            }
            string refusal()
            {
                lock (_gate)
                {
                    if (_closed || _closeRequested || _closeStarted || HostRetiring) return "shutdown";
                    if (_consentConfiguredActorInvalid) return "non_objection_invalid";
                    if (generation != _nonObjectionRecordingGeneration || denialEpoch != _consentDenialEpoch || _consentOutbox.IsDisowned ||
                        (retained != null && !_consentOutbox.OwnScope.Contains(retained.IdempotencyKey)) ||
                        _consentState != ShardPilotConsentState.Unknown || ConsentPurgeOwed ||
                        !string.Equals(user, _config.UserId, StringComparison.Ordinal) ||
                        !string.Equals(anonymous, _config.AnonymousId, StringComparison.Ordinal) ||
                        !string.Equals(workspace, _config.WorkspaceKey, StringComparison.Ordinal) ||
                        !string.Equals(app, _config.AppKey, StringComparison.Ordinal) ||
                        !string.Equals(environment, _config.EnvironmentKey, StringComparison.Ordinal)) return "non_objection_superseded";
                }
                return null;
            }
            ShardPilotResult refused(string reason) => new ShardPilotResult(false, reason, reason == "non_objection_timeout", reason == "non_objection_timeout" ? lastRetryAfter : TimeSpan.Zero);
            cancel = code => { finish(refused(code)); try { ended.Cancel(); } catch (ObjectDisposedException) { } };
            Action<string> previous = null;
            lock (_gate) if (generation == _nonObjectionRecordingGeneration) { previous = _nonObjectionCancel; _nonObjectionCancel = cancel; }
            previous?.Invoke("non_objection_superseded");
            var reason = refusal(); if (reason != null) { leave(refused(reason)); return; }
            if (snapshot == null) { leave(refused(error)); return; }
            var provider = _tokenManager != null;
            var player = NonObjectionPlayer(user, anonymous, out var actor, out var kind);
            Queue<ShardPilotConsentOutboxEntry> receipts = null;
            // A declaration without the age is one of an installation. The events of a signed-in player are not covered by it.
            if (ageNotAsked && kind != "anon") error = "non_objection_ineligible";
            else receipts = RetainNonObjection(snapshot, generation, actor, kind, anonymous, workspace, app, environment, out error);
            if (receipts == null)
            {
                // A storage that failed may heal, and the events wait for it. The events of an ineligible player go.
                if (error == "non_objection_ineligible") EndNonObjection(generation);
                leave(new ShardPilotResult(false, error, error == "consent_outbox_write_failed")); return;
            }
            // Takes up the next receipt. The episode of this call begins with its first one, or anew when a receipt before was refused.
            bool next()
            {
                if (receipts.Count == 0) return false;
                retained = receipts.Dequeue();
                var mark = NonObjectionBasis.MarkOf(player, declaration, ageNotAsked);
                var recordedBefore = NonObjectionRecordedBefore(mark);
                lock (_gate)
                    if (refusal() == null && _nonObjectionAdmission == null)
                        _nonObjectionAdmission = new NonObjectionAdmission(mark, declaration, ageNotAsked, generation, denialEpoch,
                            user, anonymous, workspace, app, environment, actor, kind)
                            { Acknowledged = recordedBefore, AdultAcknowledged = recordedBefore && !ageNotAsked };
                return true;
            }
            next();
            WakeWorker();
            _ = submit();

            async Task submit()
            {
                var minting = provider; var retryAttempt = 0;
                using (ended)
                using (var answer = new CancellationTokenSource(TimeSpan.FromMilliseconds(Math.Max(1, (budget - elapsed.Elapsed).TotalMilliseconds))))
                using (answer.Token.Register(() => finish(refused(refusal() ?? "non_objection_timeout"))))
                    try
                    {
                        while (true)
                        {
                            var current = refusal(); if (current != null) { leave(refused(current)); return; }
                            // The WebGL player has no timer threads, so the callback's time is also looked at here.
                            if (elapsed.Elapsed >= budget) finish(refused("non_objection_timeout"));
                            bool deferred; lock (_gate) deferred = ShardPilotWaitClock.UtcNow < _nonObjectionRetryNotBefore;
                            if (deferred) await WaitNonObjectionRetry(generation, ended.Token).ConfigureAwait(false);
                            ShardPilotHttpResponse response = null;
                            using (var attempt = CancellationTokenSource.CreateLinkedTokenSource(ended.Token))
                            {
                                var age = Stopwatch.StartNew(); attempt.CancelAfter(budget);
                                var completion = new TaskCompletionSource<ShardPilotHttpResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
                                using (attempt.Token.Register(() => completion.TrySetCanceled()))
                                    try
                                    {
                                        minting = provider;
                                        var bearer = provider ? await _tokenManager.GetTokenAsync(attempt.Token).ConfigureAwait(false) : publishable;
                                        minting = false;
                                        current = refusal(); if (current != null) { leave(refused(current)); return; }
                                        var request = new ShardPilotHttpRequest
                                        {
                                            Method = "POST", Url = endpoint, Bearer = bearer, ContentType = "application/json", Body = retained.NonObjectionBody,
                                            Timeout = budget - age.Elapsed, RefuseRedirects = true
                                        };
                                        request.BeforeSend = () =>
                                        {
                                            if (completion.Task.IsCompleted) return false;
                                            var blocked = refusal();
                                            if (blocked != null) { cancel(blocked); return false; }
                                            lock (_gate) if (ShardPilotWaitClock.UtcNow < _nonObjectionRetryNotBefore) return false;
                                            request.Timeout = TimeSpan.FromMilliseconds(Math.Max(1, (budget - age.Elapsed).TotalMilliseconds));
                                            return true;
                                        };
                                        try { (_httpSender ?? new ShardPilotUnityHttpRequestSender()).Send(request, answered => completion.TrySetResult(answered)); }
                                        catch { completion.TrySetResult(new ShardPilotHttpResponse { TransportError = true }); }
                                        response = await completion.Task.ConfigureAwait(false);
                                    }
                                    catch (OperationCanceledException) when (!ended.IsCancellationRequested) { /* Out of time: the next attempt follows. */ }
                                    catch (Exception) when (minting && !ended.IsCancellationRequested)
                                    {
                                        if (!attempt.IsCancellationRequested)
                                            finish(refusal() is string blocked ? refused(blocked) : new ShardPilotResult(false, "token_unavailable", true));
                                    }
                            }
                            current = refusal(); if (current != null) { leave(refused(current)); return; }
                            var status = response == null || response.TransportError ? 0 : response.StatusCode;
                            if (status >= 200 && status < 300)
                            {
                                var valid = false;
                                try
                                {
                                    System.Collections.Generic.Dictionary<string, object> decoded;
                                    valid = response.Body != null && new System.Text.UTF8Encoding(false, true).GetByteCount(response.Body) <= 1024 &&
                                        ShardPilotJsonParser.TryParseUniqueObject(response.Body, out decoded, out _) &&
                                        ShardPilotNonObjection.Response(decoded, out _) != null;
                                }
                                catch { /* Invalid acknowledgement encoding is terminal. */ }
                                if (valid)
                                {
                                    var withoutTheAge = ShardPilotNonObjectionReceipt.AgeNotAsked(retained.NonObjectionBody);
                                    var mark = NonObjectionBasis.MarkOf(player, ShardPilotNonObjectionReceipt.HostKey(retained.NonObjectionBody), withoutTheAge);
                                    // Retire and persist the outbox entry before opening the batch gate
                                    // and waking the worker: a save that fails keeps the gate closed.
                                    if (!RetireNonObjection(retained, refusal))
                                    {
                                        current = refusal() ?? "non_objection_superseded";
                                    }
                                    else
                                    {
                                        retained = null;
                                        lock (_gate)
                                        {
                                            current = refusal();
                                            // Events of an episode with an earlier answer were sent already: a wait of theirs is the server's own.
                                            if (current == null && _nonObjectionAdmission?.Acknowledged == false)
                                                _nonObjectionAdmission.Acknowledged = _nonObjectionAcknowledgedNow = true;
                                            if (current == null && _nonObjectionAdmission != null && !withoutTheAge)
                                                _nonObjectionAdmission.AdultAcknowledged = true;
                                        }
                                        if (current == null)
                                        {
                                            RememberNonObjection(mark);
                                            // A denial that came meanwhile has cleared this, and it must stay cleared.
                                            if (denialEpoch != Interlocked.Read(ref _consentDenialEpoch)) RememberNonObjection(string.Empty);
                                            WakeWorker();
                                        }
                                    }
                                }
                                else
                                {
                                    lock (_gate) current = refusal();
                                    if (current == null)
                                    {
                                        EndNonObjection(generation);
                                        if (!RetireNonObjection(retained, refusal)) current = refusal() ?? "non_objection_superseded";
                                    }
                                }
                                if (current == null && next()) continue;
                                leave(current != null ? refused(current) : valid ? ShardPilotResult.Ok : refused("non_objection_response_invalid"));
                                return;
                            }
                            if (status == 401 && provider) { _tokenManager.Invalidate(); lock (_gate) _consentAuthEpoch++; }
                            var transient = status == 408 || status == 429 || status >= 500 ||
                                ShardPilotUnityWebRequestTransport.IsUntypedRoutingResponse(status, response?.Body);
                            var retryable = status == 0 || transient || (status == 401 && provider);
                            var code = status == 401 ? "unauthorized"
                                : status == 403 && ForbiddenFor(response.Body, "age_evidence_class", "age_question_required") ? "age_question_required"
                                : (transient ? "transient_" : "http_") + status;
                            var retryAfter = status == 429 || status >= 500 ? Math.Min(86400, Math.Max(0, response.RetryAfterSeconds)) : 0;
                            if (!retryable)
                            {
                                EndNonObjection(generation);
                                var retired = RetireNonObjection(retained, refusal);
                                if (retired && next()) continue;
                                leave(retired ? new ShardPilotResult(false, code, false) : refused(refusal() ?? "non_objection_superseded")); return;
                            }
                            lastRetryAfter = TimeSpan.FromSeconds(retryAfter);
                            lock (_gate)
                            {
                                var wait = lastRetryAfter > TimeSpan.Zero ? lastRetryAfter : PublishBackoffWait(++retryAttempt, _consentBackoffJitter.NextDouble());
                                var next = ShardPilotWaitClock.UtcNow + wait;
                                if (generation == _nonObjectionRecordingGeneration && next > _nonObjectionRetryNotBefore)
                                    _nonObjectionRetryNotBefore = next;
                            }
                        }
                    }
                    catch (OperationCanceledException) { leave(refused(refusal() ?? "non_objection_superseded")); }
                    catch { leave(refusal() is string blocked ? refused(blocked) : new ShardPilotResult(false, "http_0", true)); }
            }
        }

        // The service refused the declaration, or the player is not eligible: what was taken under it goes.
        private void EndNonObjection(long generation)
        {
            lock (_gate)
            {
                if (generation != _nonObjectionRecordingGeneration) return;
                RetireNonObjectionAdmissionLocked();
                // The worker may not have taken over yet what an earlier launch left waiting.
                var parked = _nonObjectionBacklog; _nonObjectionBacklog = null;
                if (parked != null) { SettleBasisDropsLocked(parked); WakeWorker(); }
            }
            RememberNonObjection(string.Empty);
        }

        // The last declaration the service recorded. The decisions of a player are global, so there is one value for the installation: a
        // denial clears it for every scope. Written by the worker of a request, so it is kept in the file store.
        internal const string NonObjectionRecordedKey = "shardpilot.consent.non_objection";
        private string NonObjectionRecordedValue(string mark) =>
            ShardPilotConsentOutbox.ScopeHash(_config.WorkspaceKey, _config.AppKey, _config.EnvironmentKey) + "." + mark;

        // The service keeps a recorded declaration, so the next launch that declares the same sends at once. Its own receipt still goes out.
        private bool NonObjectionRecordedBefore(string mark)
        {
            try { return _settingsStore != null && string.Equals(_settingsStore.Get(NonObjectionRecordedKey), NonObjectionRecordedValue(mark), StringComparison.Ordinal); }
            catch { return false; }
        }

        // An empty mark forgets: a refusal, a denial, a choice that cannot be read.
        private void RememberNonObjection(string mark)
        {
            if (_settingsStore == null) return;
            var value = mark.Length == 0 ? string.Empty : NonObjectionRecordedValue(mark);
            try { if (string.Equals(_settingsStore.Get(NonObjectionRecordedKey), value, StringComparison.Ordinal)) return; }
            catch { /* An unreadable value is written over. */ }
            try { _settingsStore.Set(NonObjectionRecordedKey, value); }
            catch { /* The next launch waits for its own receipt. */ }
        }
    }
}
