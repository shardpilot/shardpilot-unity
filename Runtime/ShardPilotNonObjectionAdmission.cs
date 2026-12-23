using System;
using System.Collections.Generic;

namespace ShardPilot
{
    // What an event of a player who did not object belongs to. The mark holds two digests, of the player and of the declaration. It
    // stays with the event on disk: a later launch may send the event only when it declares the same again for the same player.
    internal class NonObjectionBasis
    {
        // Stands between the two digests when nobody had asked the player's age.
        private const string AgeNotAsked = "~";
        internal readonly string Mark;
        internal NonObjectionBasis(string mark) { Mark = mark; }
        internal bool Of(string player) => Mark.StartsWith(player, StringComparison.Ordinal);
        internal bool WithoutTheAgeOf(string player) => Of(player + AgeNotAsked);
        internal static string MarkOf(string player, string declaration, bool ageNotAsked) =>
            player + (ageNotAsked ? AgeNotAsked : string.Empty) + ShardPilotSpool.HashText(declaration);
    }

    public sealed partial class ShardPilotClient
    {
        private sealed class NonObjectionAdmission : NonObjectionBasis
        {
            internal readonly long DenialEpoch;
            internal readonly string User, Anonymous;
            internal readonly string Workspace, App, Environment;
            internal readonly string Actor, Kind;
            // All of these change under _gate only. The same declaration made again renews the generation. Until the service has
            // recorded the declaration, events are taken and saved but nothing is sent.
            internal string Declaration;
            internal bool AgeNotAsked;
            internal long Generation;
            internal bool Acknowledged;
            // The service has the record of an adult. Purchase references need that one.
            internal bool AdultAcknowledged;
            internal NonObjectionAdmission(string mark, string declaration, bool ageNotAsked, long generation, long denialEpoch, string user,
                string anonymous, string workspace, string app, string environment, string actor, string kind) : base(mark)
            {
                Declaration = declaration;
                AgeNotAsked = ageNotAsked;
                Generation = generation;
                DenialEpoch = denialEpoch;
                User = user;
                Anonymous = anonymous;
                Workspace = workspace;
                App = app;
                Environment = environment;
                Actor = actor;
                Kind = kind;
            }
        }
        private NonObjectionAdmission _nonObjectionAdmission;

        // The original context remains attached to its events after a grant.
        // Every caller holds _gate; this predicate performs no storage I/O.
        private bool NonObjectionEpisodeCurrentLocked(NonObjectionAdmission basis) =>
            basis != null && !_consentOutbox.IsDisowned && !_consentConfiguredActorInvalid &&
            basis.Generation == _nonObjectionRecordingGeneration &&
            basis.DenialEpoch == _consentDenialEpoch && !ShardPilotConsent.IsDeniedState(_consentState) &&
            string.Equals(basis.User, _config.UserId, StringComparison.Ordinal) &&
            string.Equals(basis.Anonymous, _config.AnonymousId, StringComparison.Ordinal) &&
            string.Equals(basis.Workspace, _config.WorkspaceKey, StringComparison.Ordinal) &&
            string.Equals(basis.App, _config.AppKey, StringComparison.Ordinal) &&
            string.Equals(basis.Environment, _config.EnvironmentKey, StringComparison.Ordinal);
        private bool NonObjectionContextCurrentLocked(NonObjectionAdmission basis) =>
            NonObjectionEpisodeCurrentLocked(basis) &&
            !_consentReadFailureCrashHold && !_consentConfiguredActorInvalid && !ConsentPurgeOwed &&
            !_consentOutbox.IsDisowned && !_consentOutbox.LoadFailed && !_consentOutbox.LoadedRecordMalformed &&
            !(_consentOutbox.HasDurableBackend && _consentOutbox.Dirty && _nonObjectionSaves == 0) &&
            !_consentOutbox.OwnScope.SnapshotEntries().Exists(entry => !entry.IsNonObjection &&
                !entry.AnalyticsGranted && entry.ActorIdentifier == basis.Actor && entry.Kind == basis.Kind);

        private bool NonObjectionAdmittedLocked
        {
            get
            {
                if (_nonObjectionAdmission != null && !NonObjectionEpisodeCurrentLocked(_nonObjectionAdmission))
                    RetireNonObjectionAdmissionLocked();
                return _consentState == ShardPilotConsentState.Unknown && NonObjectionContextCurrentLocked(_nonObjectionAdmission);
            }
        }
        private bool AnalyticsAdmittedLocked
        {
            get { var basis = NonObjectionAdmittedLocked; return _consentState == ShardPilotConsentState.Granted || basis; }
        }
        private bool AnalyticsAdmissionCurrent(long? denialEpoch = null)
        {
            lock (_gate)
                return (!denialEpoch.HasValue || denialEpoch.Value == _consentDenialEpoch) && AnalyticsAdmittedLocked;
        }
        private bool BasisEventOwnedLocked(ShardPilotEvent ev) => ev.NonObjectionOrigin == null ||
            (ReferenceEquals(ev.NonObjectionOrigin, _nonObjectionAdmission) &&
             NonObjectionEpisodeCurrentLocked((NonObjectionAdmission)ev.NonObjectionOrigin));
        private bool BasisEventCurrentLocked(ShardPilotEvent ev) => BasisEventOwnedLocked(ev) &&
            (ev.NonObjectionOrigin == null || _consentState == ShardPilotConsentState.Granted ||
             NonObjectionContextCurrentLocked((NonObjectionAdmission)ev.NonObjectionOrigin));
        private bool BasisBatchCurrent(List<ShardPilotEvent> batch)
        {
            lock (_gate) return batch.TrueForAll(BasisEventCurrentLocked);
        }
        // Events of this player wait here until the service has recorded the declaration they were taken under.
        private bool NonObjectionReceiptPendingLocked => _consentState != ShardPilotConsentState.Granted &&
            _nonObjectionAdmission != null && !_nonObjectionAdmission.Acknowledged;

        // Events of an earlier launch whose declaration this launch has not made yet. They are on disk too, and nothing here is sent.
        private List<ShardPilotEvent> _nonObjectionBacklog;
        private long _nonObjectionBacklogEpoch;
        // The disk still holds events of an episode that ended. The worker removes them on its next pass.
        private volatile bool _nonObjectionRemovalOwed;
        // The answer just came: the worker need not wait out the pause between its looks at the receipt.
        private volatile bool _nonObjectionAcknowledgedNow;

        // They go back to the disk after the purge of a launch without a grant: not the expired ones, and none to a file this client may
        // not write, which is still to be deleted.
        private void KeepNonObjectionBacklog(List<ShardPilotEvent> events)
        {
            FilterAnalyticsAge(events);
            if (events.Count == 0 || _spool.IsDisowned) return;
            _spool.Append(_config, events);
            // The purge has deleted the only copy. The start waits for this one write: a game that is killed next has lost nothing.
            _spool.FlushPendingWritesDurably();
            foreach (var ev in events) _stats.RecordEnqueued();
            lock (_gate)
            {
                _nonObjectionBacklog = events;
                _nonObjectionBacklogEpoch = _consentDenialEpoch;
            }
        }

        private string NonObjectionPlayer(string user, string anonymous, out string actor, out string kind)
        {
            var verified = _tokenManager != null && ShardPilotConsentOutbox.IsValidIdentifier(user);
            actor = verified ? user : anonymous;
            kind = verified ? "user_verified" : "anon";
            return ShardPilotSpool.HashText(string.Join("\n", kind, actor, anonymous, user));
        }

        // The same declaration takes over what an earlier launch could not send. So does a grant of the same player, and that player's
        // declaration as an adult when nobody had asked the age before. Another declaration or another player ends it.
        private void AdoptNonObjectionBacklogLocked()
        {
            var backlog = _nonObjectionBacklog;
            if (backlog == null) return;
            var denied = _nonObjectionBacklogEpoch != _consentDenialEpoch || ShardPilotConsent.IsDeniedState(_consentState);
            var granted = _consentState == ShardPilotConsentState.Granted;
            if (!denied && !granted && _nonObjectionAdmission == null) return;
            _nonObjectionBacklog = null;
            var ended = new List<ShardPilotEvent>();
            var player = NonObjectionPlayer(_config.UserId, _config.AnonymousId, out _, out _);
            foreach (var ev in backlog)
            {
                var basis = (NonObjectionBasis)ev.NonObjectionOrigin;
                if (denied || !(granted ? basis.Of(player) : basis.Mark == _nonObjectionAdmission.Mark ||
                    (!_nonObjectionAdmission.AgeNotAsked && basis.WithoutTheAgeOf(player))))
                {
                    ended.Add(ev);
                    continue;
                }
                ev.NonObjectionOrigin = granted ? null : _nonObjectionAdmission;
                _restoredPending.Enqueue(ev);
            }
            SettleBasisDropsLocked(ended);
        }

        private void RetireNonObjectionAdmissionLocked()
        {
            if (_nonObjectionAdmission == null) return;
            _nonObjectionAdmission = null;
            ClearGameplayResourcesOnNonObjectionRetireLocked();
            var dropped = new List<ShardPilotEvent>();
            foreach (var pending in new[] { _restoredPending, _queue })
                for (var remaining = pending.Count; remaining > 0; remaining--)
                {
                    var ev = pending.Dequeue();
                    if (ev.NonObjectionOrigin != null) dropped.Add(ev); else pending.Enqueue(ev);
                }
            SettleBasisDropsLocked(dropped);
            if (_sessionState.Lifecycle.NonObjectionOrigin != null)
            {
                _sessionState = new SessionState(string.Empty, 0, false);
                _sessionPause = null;
                _owedSessionStartThreadId = 0;
                System.Threading.Monitor.PulseAll(_gate);
            }
            // The worker owns its held list and reconciles it at its safe points.
            WakeWorker();
        }
        private void DropStaleBasisLocked(List<ShardPilotEvent> batch)
        {
            _ = AnalyticsAdmittedLocked;
            var dropped = batch.FindAll(ev => !BasisEventOwnedLocked(ev));
            if (dropped.Count == 0) return;
            batch.RemoveAll(ev => !BasisEventOwnedLocked(ev));
            SettleBasisDropsLocked(dropped);
        }
        private void SettleBasisDropsLocked(List<ShardPilotEvent> dropped)
        {
            if (dropped.Count == 0) return;
            RecordSettlementLocked(dropped);
            _stats.RecordDropped(dropped.Count);
            // A client that handed its file over leaves it to the new owner.
            if (_spool == null || _consentOutbox.IsDisowned) return;
            foreach (var ev in dropped) _eventSpoolRemovalDebt[ev.Id] = ev;
            _nonObjectionRemovalOwed = true;
        }
        private static bool GrantOnlyAnalytics(string name)
        {
            if (name.StartsWith("app.", StringComparison.Ordinal)) name = name.Substring(4);
            return name == "experiment_exposure" || name == "experiment_outcome" ||
                ShardPilotPromotionsEvents.Managed(name);
        }
        private bool TypedAnalyticsAdmittedLocked(string name) => AnalyticsAdmittedLocked &&
            (_consentState == ShardPilotConsentState.Granted || !GrantOnlyAnalytics(name));
        private bool AnalyticsEventAdmittedLocked(ShardPilotEvent ev) => AnalyticsAdmittedLocked &&
            BasisEventCurrentLocked(ev) && (_consentState == ShardPilotConsentState.Granted ||
            (ev.NonObjectionOrigin != null && ev.SealedFact == null && !GrantOnlyAnalytics(ev.Name) &&
             string.Equals(ev.UserId ?? string.Empty, _config.UserId ?? string.Empty, StringComparison.Ordinal) &&
             string.Equals(ev.AnonymousId, _config.AnonymousId, StringComparison.Ordinal)));
    }
}
