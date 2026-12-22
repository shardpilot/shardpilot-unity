using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ShardPilot
{
    public sealed partial class ShardPilotClient
    {
        // Settlement may occur after the predecessor is disowned but before
        // construction publishes its successor. Keep pending-record
        // corrections until an active owner can confirm them.
        private readonly Dictionary<string, ShardPilotEvent> _eventSpoolRemovalDebt =
            new Dictionary<string, ShardPilotEvent>(StringComparer.Ordinal);

        internal int EventSpoolRemovalDebtForTesting { get { lock (_gate) return _eventSpoolRemovalDebt.Count; } }

        private void RetryEventSpoolDebts()
        {
            List<ShardPilotEvent> removals;
            lock (_gate) removals = new List<ShardPilotEvent>(_eventSpoolRemovalDebt.Values);
            if (removals.Count > 0) SpoolRemove(removals);
        }

        internal Action EventSpoolOperationCompletedHookForTesting;

        // A selection made before an operation is not an ownership receipt.
        // Retry after transfer, including a transfer during file I/O. A client
        // with no configured spool is distinct from one awaiting its successor.
        private bool WithActiveEventSpool(Func<ShardPilotClient, bool> operation, bool withoutSpool = true)
        {
            return WithActiveEventSpool(operation, withoutSpool, false);
        }

        private T WithActiveEventSpool<T>(Func<ShardPilotClient, T> operation, T withoutSpool, T withoutOwner)
        {
            var owner = this;
            while (owner != null)
            {
                if (owner._spool == null) return withoutSpool;
                if (!owner._spool.IsDisowned)
                {
                    var result = operation(owner);
                    owner.EventSpoolOperationCompletedHookForTesting?.Invoke();
                    if (!owner._spool.IsDisowned) return result;
                }
                owner = owner._spoolSuccessor;
            }
            return withoutOwner;
        }

        private void StampAnalyticsIntake(ShardPilotEvent ev)
        {
            ev.AnalyticsClock = new ShardPilotAnalyticsClock(ShardPilotAnalyticsClock.UnixMs(_ageNow()));
        }

        private void FilterAnalyticsAge(List<ShardPilotEvent> batch)
        {
            var expired = new List<ShardPilotEvent>();
            var notices = new List<string>();
            lock (_gate)
            {
                var now = ShardPilotAnalyticsClock.UnixMs(_ageNow());
                for (var i = batch.Count - 1; i >= 0; i--)
                {
                    var ev = batch[i];
                    var clock = ev.AnalyticsClock;
                    if (clock != null) ev.AnalyticsClock = clock = clock.NotAfter(now);
                    if (clock != null && !clock.IsExpired(now)) continue;
                    if (clock == null) ev.AnalyticsClock = clock = new ShardPilotAnalyticsClock(0);
                    batch.RemoveAt(i);
                    expired.Add(ev);
                    if (clock.MarkExpired())
                    {
                        _stats.RecordSpoolExpired();
                        notices.Add(ev.Id);
                    }
                }
                if (expired.Count > 0) RecordSettlementLocked(expired);
            }
            if (expired.Count == 0) return;
            if (_experiments != null)
                _experiments.OnFactsSettledWithoutDelivery(CollectExperimentFactEventIds(expired));
            SpoolRemove(expired);
            PruneExperimentFactKeys();
            // All members are removed and counted before invoking host logging.
            // The caller rechecks consent after this reentrant surface.
            foreach (var id in notices)
                SafeLog("shardpilot event {0} dropped: code=spool_expired", id);
        }

        // Consent, the basis and the age of each event, judged right before the
        // request leaves. Sending never waits for the disk: a device without
        // free storage is heard too.
        private bool PrepareAnalyticsRequest(
            List<ShardPilotEvent> batch, ConsentEpoch epoch, TransportHandoff handoff, ShardPilotTransportRequest request)
        {
            RetryEventSpoolDebts();
            while (true)
            {
                lock (_gate)
                {
                    DropStaleBasisLocked(batch);
                    if (epoch.Value != _consentDenialEpoch || !AnalyticsAdmittedLocked)
                        return false;
                }
                FilterAnalyticsAge(batch);
                lock (_gate)
                {
                    handoff.SentCount = batch.Count;
                    if (batch.Count == 0 || epoch.Value != _consentDenialEpoch || !AnalyticsAdmittedLocked)
                        return false;
                    if (AnalyticsPreparationIsCurrent(batch, epoch))
                    {
                        request.Payload = ShardPilotJson.SerializeBatch(_config, batch);
                        return true;
                    }
                }
            }
        }

        private bool AnalyticsPreparationIsCurrent(List<ShardPilotEvent> batch, ConsentEpoch epoch)
        {
            lock (_gate)
            {
                if (epoch.Value != _consentDenialEpoch || !AnalyticsAdmittedLocked)
                    return false;
                var now = ShardPilotAnalyticsClock.UnixMs(_ageNow());
                foreach (var ev in batch)
                    if (!BasisEventCurrentLocked(ev) || ev.AnalyticsClock == null || ev.AnalyticsClock.IsExpired(now)) return false;
                return true;
            }
        }

        private Task<bool> PrepareAnalyticsOwnedSend(
            List<ShardPilotEvent> batch, ConsentEpoch epoch, TransportHandoff handoff,
            ShardPilotTransportRequest request)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            // This profile never constructs the durable spool and has no threads.
            return Task.FromResult(PrepareAnalyticsRequest(batch, epoch, handoff, request));
#else
            // The owned transport calls from its frame coroutine. Removing expired
            // events writes the spool, which belongs off that thread.
            return Task.Run(() => PrepareAnalyticsRequest(batch, epoch, handoff, request));
#endif
        }
    }
}
