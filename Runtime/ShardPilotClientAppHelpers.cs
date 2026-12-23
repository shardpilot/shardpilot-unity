#nullable disable annotations
using EventProperties = System.Collections.Generic.IDictionary<string, object>;
#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace ShardPilot
{
    /// <summary>Optional parameters for <see cref="ShardPilotClient.StartTutorial(string, ShardPilotTutorialOptions?)"/>.</summary>
    public sealed class ShardPilotTutorialOptions
    {
        /// <summary>The player goes on with a tutorial of an earlier launch: no <c>tutorial_start</c> is sent.</summary>
        public bool Resumed { get; set; }

        /// <summary>The active time before this launch, in milliseconds.</summary>
        public long ElapsedMs { get; set; }

        /// <summary>The step the player had reached, which <c>Skip</c> reports until there is a new one.</summary>
        public string? LastStepId { get; set; }

        /// <summary>The studio's own properties of the start.</summary>
        public EventProperties? Props { get; set; }
    }

    /// <summary>How much of what waits goes out now: sums of resources, and starts that are not sent yet.</summary>
    internal enum GameplayFlush
    {
        /// <summary>What is due: the sums whose minute is over, the starts that found the queue full, and the starts from
        /// before the answer once a session is open or a minute has passed without one.</summary>
        Due,

        /// <summary>The game asked for it: the sums whose minute is over, and every start.</summary>
        Requested,

        /// <summary>Everything, as far as the queue takes it.</summary>
        All,

        /// <summary>Everything, past the queue's size and without touching storage: the client is about to end.</summary>
        Last
    }

    /// <summary>What a gameplay call was made under. However long the call waits, it goes out under the same.</summary>
    internal readonly struct GameplayAdmission
    {
        /// <summary>The declaration of a player who did not object, or null under a yes.</summary>
        internal readonly object? Origin;
        internal readonly long DenialEpoch;
        internal readonly long Decision;

        /// <summary>The session that was open. Null when there was none: then the call goes into the next one.</summary>
        internal readonly string? SessionId;

        /// <summary>When the call was made, and never later than the end of its session.</summary>
        internal readonly DateTime MadeAtUtc;

        internal GameplayAdmission(object? origin, long denialEpoch, long decision, string? sessionId, DateTime madeAtUtc)
        {
            Origin = origin;
            DenialEpoch = denialEpoch;
            Decision = decision;
            SessionId = sessionId;
            MadeAtUtc = madeAtUtc;
        }

        /// <summary>The same for an event of now, which joins the session like any other event.</summary>
        internal GameplayAdmission WithoutSession() => new GameplayAdmission(Origin, DenialEpoch, Decision, null, default);
    }

    /// <summary>The start of a tutorial or a progression that was taken over and is not sent yet.</summary>
    internal sealed class GameplayStart
    {
        internal const int SchemaVersion = 1;
        internal readonly string EventName;
        internal readonly Dictionary<string, object> Props;

        /// <summary>Made before the answer: it goes out with <c>late: true</c> under the answer that allows it. Any other
        /// start found the queue full, and goes out only under what it was made under.</summary>
        internal readonly bool Late;
        internal readonly GameplayAdmission Admission;

        internal GameplayStart(string eventName, Dictionary<string, object> props, bool late, in GameplayAdmission admission)
        {
            EventName = eventName;
            Props = props;
            Late = late;
            Admission = admission;
        }

        /// <summary>The same start for the next client of the same player.</summary>
        internal GameplayStart For(in GameplayAdmission next) => new GameplayStart(EventName, Props, Late, next.WithoutSession());
    }

    /// <summary>What waits in one client, counted by kind.</summary>
    internal struct GameplayWaiting
    {
        internal int Starts;
        internal int LateStarts;
        internal int Sums;

        /// <summary>When the oldest sum was opened, on the monotonic clock.</summary>
        internal long? FirstSumMs;

        internal void Add(GameplayStart? start)
        {
            if (start == null) return;
            if (start.Late) LateStarts++;
            else Starts++;
        }
    }

    /// <summary>The optional gameplay assembly, as the client it belongs to sees it. The client calls the first three under
    /// its own gate.</summary>
    internal interface IGameplayLayer
    {
        void OnConsentLost();
        void OnNonObjectionRetired();
        void CountWaiting(ref GameplayWaiting waiting);

        /// <summary>False when the queue did not take all of it: the rest goes on waiting.</summary>
        bool Flush(GameplayFlush flush);
    }

    /// <summary>Stateful tutorial/onboarding handle owned by the core SDK.
    /// Emits <c>tutorial_start</c>, <c>tutorial_step_complete</c>, <c>tutorial_complete</c>, and
    /// <c>tutorial_skip</c> v1, tracks active foreground time excluding background intervals,
    /// respects consent transitions, and never throws.</summary>
    public sealed class ShardPilotTutorial
    {
        private const string TutorialStepEventName = "tutorial_step_complete";
        private const string TutorialCompleteEventName = "tutorial_complete";
        private const string TutorialSkipEventName = "tutorial_skip";
        private const int TutorialSchemaVersion = 1;

        // One sender at a time for the start that waits. Taken before _lock, and never under the client's gate.
        private readonly object _startFlushGate = new object();
        private readonly object _lock = new object();
        private ShardPilotClient? _client;
        private readonly bool _resumed;
        private long _baseElapsedMs;
        private long _startedActiveMs;
        private long _lastStepActiveMs;
        private string? _lastStepId;
        private bool _ended;
        private bool _finishing;
        private long _finalDurationMs;
        // The start, while it is not sent yet.
        private GameplayStart? _start;
        // Why this object refuses for good, or null while it works.
        private string? _refusal;
        private long _createdDenialEpoch;
        private string? _lastError;
        internal Action? PreActiveClockReadHookForTesting;

        internal ShardPilotTutorial(
            ShardPilotClient? client,
            string tutorialId,
            bool resumed,
            string? initialLastStepId,
            long baseElapsedMs,
            long startedActiveMs,
            bool isValid,
            string? refusal,
            long createdDenialEpoch,
            GameplayStart? start,
            string? initialError)
        {
            _client = client;
            TutorialId = tutorialId;
            _resumed = resumed;
            _lastStepId = initialLastStepId;
            _baseElapsedMs = baseElapsedMs;
            _startedActiveMs = startedActiveMs;
            _lastStepActiveMs = startedActiveMs;
            IsValid = isValid;
            _refusal = refusal;
            _createdDenialEpoch = createdDenialEpoch;
            _start = start;
            _lastError = initialError;
        }

        internal void CountWaiting(ref GameplayWaiting waiting)
        {
            lock (_lock)
            {
                if (!_ended && _refusal == null) waiting.Add(_start);
            }
        }

        /// <summary>Sends the start that waits. False while it goes on waiting, and when the object refuses. A start that
        /// belongs to an earlier answer is dropped, and the object goes on without it.</summary>
        internal bool TryFlushStart(GameplayFlush flush, out string? error)
        {
            lock (_startFlushGate)
            {
                GameplayStart? start;
                ShardPilotClient? client;
                long createdEpoch;
                lock (_lock)
                {
                    start = _ended || _refusal != null ? null : _start;
                    client = _client;
                    createdEpoch = _createdDenialEpoch;
                }

                error = null;
                if (start == null || client == null) return true;
                var over = client.SendWaitingStart(start, createdEpoch, flush, out error);
                if (!over && ShardPilotClient.StillWaits(error)) return false;
                lock (_lock)
                {
                    _start = null;
                    // A denial, or a start that can never be sent: an end without a start would follow.
                    if (!over && _refusal == null) _refusal = error;
                }
                if (!over) client.UnregisterOpenTutorial(this);
                return over;
            }
        }

        internal void OnNonObjectionRetiredLocked()
        {
            lock (_lock)
            {
                if (_start?.Admission.Origin != null) _start = null;
            }
        }

        internal static ShardPilotTutorial CreateUninitialized(string? id, string error)
        {
            return new ShardPilotTutorial(null, id ?? string.Empty, false, null, 0, 0, false, null, 0, null, error);
        }

        /// <summary>The id given to <c>StartTutorial</c>.</summary>
        public string TutorialId { get; }

        /// <summary>False when the start was refused: every call on this object is refused then, and <see cref="LastError"/>
        /// says why.</summary>
        public bool IsValid { get; }

        /// <summary>The last step the player has done, or null.</summary>
        public string? LastStepId
        {
            get
            {
                lock (_lock) return _lastStepId;
            }
        }

        /// <summary>Whether it was completed or skipped.</summary>
        public bool IsEnded
        {
            get
            {
                lock (_lock) return _ended;
            }
        }

        /// <summary>Why the last call on this object was refused, or null when it was taken.</summary>
        public string? LastError
        {
            get
            {
                lock (_lock) return _lastError;
            }
        }

        /// <summary>The active time since the start, without the time in the background.</summary>
        public long ElapsedMs
        {
            get
            {
                lock (_lock) return _ended ? _finalDurationMs : ComputeTotalElapsedMsLocked();
            }
        }

        /// <summary>The player has done a step. <paramref name="index"/> is its place in the tutorial. False when it was refused;
        /// after <c>queue_full</c> it can be called again.</summary>
        public bool Step(string name, int index, EventProperties? props = null, long? durationMs = null)
        {
            return Step(name, index, props, durationMs, out _);
        }

        public bool Step(string name, int index, EventProperties? props, long? durationMs, out string? error)
        {
            if (!IsValid)
            {
                error = LastError ?? "invalid_tutorial_id";
                return false;
            }

            if (!ShardPilotClient.TryNormalizeText128(name, required: true, out var cleanStep))
            {
                error = "invalid_step_id";
                SetLastError(error);
                return false;
            }

            if (index < 0)
            {
                error = "invalid_step_index";
                SetLastError(error);
                return false;
            }

            if (durationMs.HasValue && durationMs.Value < 0)
            {
                error = "invalid_duration_ms";
                SetLastError(error);
                return false;
            }

            if (!ShardPilotClient.TryCopyCallerProps(props, out var payload, out error))
            {
                SetLastError(error);
                return false;
            }

            ShardPilotClient? preClient;
            long preCreatedEpoch;
            lock (_lock)
            {
                if (_refusal != null)
                {
                    error = _refusal;
                    _lastError = error;
                    return false;
                }

                if (_ended)
                {
                    error = "already_ended";
                    _lastError = error;
                    return false;
                }

                preClient = _client;
                preCreatedEpoch = _createdDenialEpoch;
            }

            if (preClient == null)
            {
                error = "client_not_initialized";
                SetLastError(error);
                return false;
            }

            if (!preClient.CheckGameplayHandleAdmission(preCreatedEpoch, out var preRefusal))
            {
                if (string.Equals(preRefusal, "consent_denied", StringComparison.Ordinal))
                {
                    OnConsentLostLocked();
                }
                error = preRefusal;
                SetLastError(error);
                return false;
            }

            // What is done before the answer is never sent, only remembered: the next step counts from this one.
            if (!TryFlushStart(GameplayFlush.Requested, out error) && error != "consent_pending")
            {
                SetLastError(error);
                return false;
            }

            long nowActive;
            long stepDuration;
            ShardPilotClient? client;
            long createdEpoch;
            lock (_lock)
            {
                if (_refusal != null)
                {
                    error = _refusal;
                    _lastError = error;
                    return false;
                }

                if (_ended)
                {
                    error = "already_ended";
                    _lastError = error;
                    return false;
                }

                client = _client;
                createdEpoch = _createdDenialEpoch;
                nowActive = ReadActiveElapsedMsFromClientLocked(client, _lastStepActiveMs);
                var delta = nowActive - _lastStepActiveMs;
                stepDuration = durationMs ?? (delta > 0 ? delta : 0);
            }

            if (client == null)
            {
                error = "client_not_initialized";
                SetLastError(error);
                return false;
            }

            if (error == null && !client.IsAnalyticsAdmittedInternal) error = client.ConsentRefusalCodeInternal;
            if (error == null)
            {
                payload["tutorial_id"] = TutorialId;
                payload["step_id"] = cleanStep!;
                payload["step_order"] = index;
                payload["duration_ms"] = stepDuration;
                client.EnqueueGameplayEvent(TutorialStepEventName, TutorialSchemaVersion, payload, out error, createdEpoch);
            }
            lock (_lock)
            {
                if (error == null || (error == "consent_pending" && !_ended && _refusal == null))
                {
                    _lastStepActiveMs = nowActive;
                    _lastStepId = cleanStep;
                }
                else if (error == "consent_denied")
                {
                    _start = null;
                    _refusal = error;
                }
                _lastError = error;
            }
            return error == null;
        }

        /// <summary>The player has done the tutorial. False when it was refused; after <c>queue_full</c> the tutorial stays open and
        /// this can be called again.</summary>
        public bool Complete(EventProperties? props = null, long? durationMs = null)
        {
            return Complete(props, durationMs, out _);
        }

        public bool Complete(EventProperties? props, long? durationMs, out string? error)
        {
            return Finish(skipped: false, props, durationMs, out error);
        }

        /// <summary>The player has left the tutorial without finishing it. Refused like <see cref="Complete(EventProperties?, long?)"/>.</summary>
        public bool Skip(EventProperties? props = null, long? durationMs = null)
        {
            return Skip(props, durationMs, out _);
        }

        public bool Skip(EventProperties? props, long? durationMs, out string? error)
        {
            return Finish(skipped: true, props, durationMs, out error);
        }

        internal void OnConsentLostLocked()
        {
            lock (_lock)
            {
                _start = null;
                _refusal = "consent_denied";
            }
        }

        internal void RebindClient(ShardPilotClient nextClient, bool samePerson)
        {
            nextClient.TryCaptureGameplayAdmission(out var next, out var refusal, closing: true);
            lock (_lock)
            {
                var currentTotal = ComputeTotalElapsedMsLocked();
                var currentStepElapsed = _client != null ? Math.Max(0, _client.ReadActiveElapsedMs() - _lastStepActiveMs) : 0;
                _client = nextClient;
                var nextActive = nextClient.ReadActiveElapsedMs();
                _baseElapsedMs = currentTotal;
                _startedActiveMs = nextActive;
                _lastStepActiveMs = nextActive - currentStepElapsed;
                if (refusal == "consent_denied")
                {
                    _start = null;
                    _refusal = refusal;
                    return;
                }
                _createdDenialEpoch = next.DenialEpoch;
                // A start from before the answer goes on waiting for one. A start that found the queue full keeps the
                // person and the yes it was made under.
                if (_start != null && !_start.Late)
                {
                    _start = samePerson && refusal == null && _start.Admission.Origin == null && next.Origin == null
                        ? _start.For(next) : null;
                }
            }
        }

        private bool Finish(bool skipped, EventProperties? props, long? durationMs, out string? error)
        {
            if (!IsValid)
            {
                error = LastError ?? "invalid_tutorial_id";
                return false;
            }

            if (durationMs.HasValue && durationMs.Value < 0)
            {
                error = "invalid_duration_ms";
                SetLastError(error);
                return false;
            }

            if (!ShardPilotClient.TryCopyCallerProps(props, out var payload, out error))
            {
                SetLastError(error);
                return false;
            }

            ShardPilotClient? preClient;
            long preCreatedEpoch;
            lock (_lock)
            {
                if (_refusal != null)
                {
                    error = _refusal;
                    _lastError = error;
                    return false;
                }

                if (_ended)
                {
                    error = "already_ended";
                    _lastError = error;
                    return false;
                }

                preClient = _client;
                preCreatedEpoch = _createdDenialEpoch;
            }

            if (preClient == null)
            {
                error = "client_not_initialized";
                SetLastError(error);
                return false;
            }

            if (!preClient.CheckGameplayHandleAdmission(preCreatedEpoch, out var preRefusal))
            {
                if (string.Equals(preRefusal, "consent_denied", StringComparison.Ordinal))
                {
                    OnConsentLostLocked();
                }
                error = preRefusal;
                SetLastError(error);
                return false;
            }

            long computed;
            long? totalDuration;
            string? lastStep;
            ShardPilotClient? client;
            long createdEpoch;
            lock (_lock)
            {
                if (_refusal != null)
                {
                    error = _refusal;
                    _lastError = error;
                    return false;
                }

                if (_ended || _finishing)
                {
                    error = "already_ended";
                    _lastError = error;
                    return false;
                }

                computed = ComputeTotalElapsedMsLocked();
                totalDuration = durationMs ?? (_resumed ? (long?)null : computed);
                lastStep = _lastStepId;
                client = _client;
                createdEpoch = _createdDenialEpoch;
                _finishing = true;
            }

            var ok = false;
            var over = false;
            try
            {
                if (client == null)
                {
                    error = "client_not_initialized";
                    return false;
                }

                if (!TryFlushStart(GameplayFlush.Requested, out error)) return false;
                if (!client.IsAnalyticsAdmittedInternal)
                {
                    error = client.ConsentRefusalCodeInternal;
                    return false;
                }

                payload["tutorial_id"] = TutorialId;
                if (totalDuration.HasValue) payload["duration_ms"] = totalDuration.Value;
                else payload.Remove("duration_ms");
                if (skipped)
                {
                    if (lastStep != null) payload["step_id"] = lastStep;
                    else payload.Remove("step_id");
                }
                else
                {
                    payload.Remove("step_id");
                }

                var eventName = skipped ? TutorialSkipEventName : TutorialCompleteEventName;
                ok = client.EnqueueGameplayEvent(
                    eventName,
                    TutorialSchemaVersion,
                    payload,
                    out error,
                    createdEpoch);
            }
            finally
            {
                lock (_lock)
                {
                    _finishing = false;
                    // Ended before the answer: over like one that was started here, and never sent.
                    over = ok || string.Equals(error, "consent_pending", StringComparison.Ordinal);
                    if (over)
                    {
                        _finalDurationMs = durationMs ?? computed;
                        _ended = true;
                        _start = null;
                    }
                    else if (string.Equals(error, "consent_denied", StringComparison.Ordinal))
                    {
                        _refusal = error;
                    }
                    _lastError = ok ? null : error;
                }
                if (over) client?.UnregisterOpenTutorial(this);
            }
            return ok;
        }

        private long ReadActiveElapsedMsFromClientLocked(ShardPilotClient? client, long fallback)
        {
            if (client == null) return fallback;
            PreActiveClockReadHookForTesting?.Invoke();
            return client.ReadActiveElapsedMs();
        }

        private long ComputeTotalElapsedMsLocked()
        {
            if (_client == null) return _baseElapsedMs;
            var delta = ReadActiveElapsedMsFromClientLocked(_client, _startedActiveMs) - _startedActiveMs;
            return _baseElapsedMs + (delta > 0 ? delta : 0);
        }

        private void SetLastError(string? error)
        {
            lock (_lock) _lastError = error;
        }
    }

    public sealed partial class ShardPilotClient
    {
        private const string ScreenViewEventName = "app.screen_view";
        private const string FeatureUsedEventName = "app.feature_used";
        private const string TutorialStartEventName = "tutorial_start";

        // Active foreground clock accumulator shared by core tutorials and optional Gameplay Layer.
        // Guarded ONLY by leaf lock _activeClockLock (never nested above _gate or handle locks)
        // so reading active elapsed time from a handle never inverts lock order with consent loss.
        private readonly object _activeClockLock = new object();
        private bool _activeClockInitialized;
        private bool _activeClockPaused;
        private long _activeClockBaseTicks;
        private long _activeClockSegmentStartTicks;
        private string? _lastScreenName;
        private readonly List<ShardPilotTutorial> _openTutorials = new List<ShardPilotTutorial>();

        /// <summary>How long a sum adds up, and how long a start from before the answer waits for a session.</summary>
        internal const long GameplayWaitMs = 60000L;

        // The optional gameplay assembly attaches itself here.
        private static Action<ShardPilotClient, ShardPilotClient>? _gameplayHandoffHook;
        private IGameplayLayer? _gameplayLayer;
        // How many events the worker has taken out of the queue. Guarded by _gate.
        private long _takenFromQueue;
        // How often the queue refused what waits in a row, when it is asked again, and how many events the worker had taken
        // before the last refusal. Guarded by _gate.
        private int _gameplayRefusals;
        private long _gameplayRetryAtMs;
        private long _gameplayRefusedAt;
        // Since when starts from before the answer wait for a session. Guarded by _gate.
        private long? _lateStartsHeldFromMs;
        // How many events a last flush queued past the queue's size, and the last of them. Guarded by _gate.
        private int _lastFlushQueued;
        private long _lastFlushThrough = -1;
        internal Action? PreConsentLossClearHookForTesting;
        internal Action? PreScreenHistoryPublishHookForTesting;
        internal Action? PreTutorialRegisterHookForTesting;

        internal static void RegisterGameplayHandoffHook(Action<ShardPilotClient, ShardPilotClient> hook)
        {
            _gameplayHandoffHook = hook;
        }

        internal void RegisterGameplayLayer(IGameplayLayer layer)
        {
            lock (_gate) _gameplayLayer = layer;
        }

        // The same player in the same app: what waits for that player may move from client to client.
        internal bool IsSamePersonAs(ShardPilotClient other) =>
            string.Equals(_config.UserId, other._config.UserId, StringComparison.Ordinal) &&
            string.Equals(_config.AnonymousId, other._config.AnonymousId, StringComparison.Ordinal) &&
            string.Equals(_config.WorkspaceKey, other._config.WorkspaceKey, StringComparison.Ordinal) &&
            string.Equals(_config.AppKey, other._config.AppKey, StringComparison.Ordinal) &&
            string.Equals(_config.EnvironmentKey, other._config.EnvironmentKey, StringComparison.Ordinal);

        internal void AdoptAppAndGameplayStateFromPredecessor(ShardPilotClient previous)
        {
            if (previous == null || ReferenceEquals(previous, this)) return;

            string? prevScreen;
            ShardPilotTutorial[] prevTutorials;
            lock (previous._gate)
            {
                prevScreen = previous._lastScreenName;
                previous._lastScreenName = null;
                prevTutorials = previous._openTutorials.Count > 0 ? previous._openTutorials.ToArray() : Array.Empty<ShardPilotTutorial>();
                previous._openTutorials.Clear();
            }

            var samePerson = IsSamePersonAs(previous);
            for (var i = 0; i < prevTutorials.Length; i++)
            {
                prevTutorials[i].RebindClient(this, samePerson);
            }
            lock (_gate)
            {
                // Under a denial nothing of the time before it stays, and nothing is open.
                if (!ShardPilotConsent.IsDeniedState(_consentState))
                {
                    if (_lastScreenName == null) _lastScreenName = prevScreen;
                    _openTutorials.AddRange(prevTutorials);
                }
            }

            _gameplayHandoffHook?.Invoke(previous, this);
            // An answer this client already has sends the starts that have waited for one.
            WakeWorker();
        }

        internal ShardPilotConsentState CurrentConsentStateInternal
        {
            get
            {
                lock (_gate) return _consentState;
            }
        }

        internal bool IsAnalyticsAdmittedInternal
        {
            get
            {
                lock (_gate) return AnalyticsAdmittedLocked;
            }
        }

        internal string ConsentRefusalCodeInternal
        {
            get
            {
                lock (_gate)
                {
                    return _consentState == ShardPilotConsentState.Unknown ? "consent_pending" : "consent_denied";
                }
            }
        }

        internal bool IsClosedOrClosingInternal
        {
            get
            {
                lock (_gate) return _closed || _closeRequested || _closeStarted;
            }
        }

        internal bool CheckGameplayHandleAdmission(long createdDenialEpoch, out string? refusalError)
        {
            lock (_gate)
            {
                if (_closed || _closeRequested || _closeStarted)
                {
                    refusalError = "shutdown";
                    return false;
                }

                if (createdDenialEpoch != _consentDenialEpoch || ShardPilotConsent.IsDeniedState(_consentState))
                {
                    refusalError = "consent_denied";
                    return false;
                }

                refusalError = null;
                return true;
            }
        }

        /// <summary>Whether a refusal only says "later": there was no room, the client closes, or no answer allows it yet.</summary>
        internal static bool StillWaits(string? error) =>
            error == "queue_full" || error == "shutdown" || error == "consent_pending";

        // Null while no session is open, its start is still owed, or storage has not taken its start yet.
        private string? OpenSessionIdLocked()
        {
            var session = _sessionState;
            return string.IsNullOrEmpty(session.Id) || session.OwesStart || session.Lifecycle.PendingStartThreadId != 0
                ? null : session.Id;
        }

        // The server ends a session with its last event. A pause that lasts too long has ended the session at its deadline, so
        // what still comes in while the app is away belongs to that session and carries no later time.
        private DateTime GameplayCallTimeLocked()
        {
            var now = _utcNow();
            if (_backgroundedAtUtc == default(DateTime) || _sessionPause == null ||
                !ReferenceEquals(_sessionPause.Lifecycle, _sessionState.Lifecycle)) return now;
            var ended = ExpiredPauseEndLocked(_sessionPause);
            return ended == default(DateTime) || ended > now ? now : ended;
        }

        /// <summary>Reads in one step whether a call is admitted now, and under what. <paramref name="closing"/> leaves out the
        /// fence of a close.</summary>
        internal bool TryCaptureGameplayAdmission(out GameplayAdmission admission, out string? refusal, bool closing = false)
        {
            lock (_gate)
            {
                var admitted = AnalyticsAdmittedLocked;
                var session = OpenSessionIdLocked();
                admission = new GameplayAdmission(
                    _consentState == ShardPilotConsentState.Granted ? null : _nonObjectionAdmission,
                    _consentDenialEpoch,
                    _consentDecisionGeneration,
                    session,
                    session == null ? default : GameplayCallTimeLocked());
                refusal = !closing && (IntakeClosed || _closeRequested || _closeStarted) ? "shutdown"
                    : admitted ? null
                    : _consentState == ShardPilotConsentState.Unknown ? "consent_pending" : "consent_denied";
                return refusal == null;
            }
        }

        // Why what was made under this can never go out any more, or null.
        private string? GameplayAdmissionOverLocked(object? origin, long denialEpoch)
        {
            if (denialEpoch != _consentDenialEpoch || ShardPilotConsent.IsDeniedState(_consentState)) return "consent_denied";
            return origin == null || (ReferenceEquals(origin, _nonObjectionAdmission) &&
                NonObjectionEpisodeCurrentLocked(_nonObjectionAdmission)) ? null : "non_objection_retired";
        }

        internal bool IsGameplayAdmissionStillCurrent(object? origin, long denialEpoch)
        {
            lock (_gate) return GameplayAdmissionOverLocked(origin, denialEpoch) == null;
        }

        internal void WakeWorkerForGameplayResource()
        {
            WakeWorker();
        }

        internal long ReadMonotonicMs()
        {
            var ticks = _monotonicTicks();
            if (ticks <= 0) return 0;
            return (long)Math.Round(ticks * 1000.0 / Stopwatch.Frequency);
        }

        internal long ReadActiveElapsedMs()
        {
            lock (_activeClockLock)
            {
                var now = _monotonicTicks();
                if (!_activeClockInitialized)
                {
                    _activeClockInitialized = true;
                    _activeClockPaused = false;
                    _activeClockBaseTicks = 0;
                    _activeClockSegmentStartTicks = now;
                }

                var totalTicks = _activeClockBaseTicks;
                if (!_activeClockPaused && now > _activeClockSegmentStartTicks)
                {
                    totalTicks += now - _activeClockSegmentStartTicks;
                }

                if (totalTicks <= 0) return 0;
                return (long)Math.Round(totalTicks * 1000.0 / Stopwatch.Frequency);
            }
        }

        private void UpdateActiveClockOnPauseLocked(bool paused)
        {
            lock (_activeClockLock)
            {
                var now = _monotonicTicks();
                if (!_activeClockInitialized)
                {
                    _activeClockInitialized = true;
                    _activeClockPaused = paused;
                    _activeClockBaseTicks = 0;
                    _activeClockSegmentStartTicks = now;
                    return;
                }

                if (paused)
                {
                    if (!_activeClockPaused)
                    {
                        if (now > _activeClockSegmentStartTicks)
                        {
                            _activeClockBaseTicks += now - _activeClockSegmentStartTicks;
                        }
                        _activeClockPaused = true;
                    }
                }
                else if (_activeClockPaused)
                {
                    _activeClockSegmentStartTicks = now;
                    _activeClockPaused = false;
                }
            }
        }

        private void ClearAppAndGameplayStateOnConsentLossLocked()
        {
            PreConsentLossClearHookForTesting?.Invoke();
            _lastScreenName = null;
            for (var i = 0; i < _openTutorials.Count; i++)
            {
                _openTutorials[i].OnConsentLostLocked();
            }
            _openTutorials.Clear();
            _gameplayLayer?.OnConsentLost();
        }

        private void ClearGameplayResourcesOnNonObjectionRetireLocked()
        {
            for (var i = 0; i < _openTutorials.Count; i++)
            {
                _openTutorials[i].OnNonObjectionRetiredLocked();
            }
            _gameplayLayer?.OnNonObjectionRetired();
        }

        private GameplayWaiting WaitingGameplayLocked()
        {
            var waiting = new GameplayWaiting();
            for (var i = 0; i < _openTutorials.Count; i++)
            {
                _openTutorials[i].CountWaiting(ref waiting);
            }
            _gameplayLayer?.CountWaiting(ref waiting);
            return waiting;
        }

        /// <summary>Runs when sums are taken out and not in the queue yet.</summary>
        internal Action? GameplaySumsTakenHookForTesting;

        /// <summary>How many accepted calls are not in the queue yet. A start from before the answer is one from the answer on.</summary>
        internal int WaitingGameplayCallsForTesting()
        {
            lock (_gate)
            {
                var waiting = WaitingGameplayLocked();
                return waiting.Starts + waiting.Sums + (waiting.LateStarts > 0 && AnalyticsAdmittedLocked ? waiting.LateStarts : 0);
            }
        }

        /// <summary>What was accepted leaves before its session ends: ahead of a new session, a session's end, a sign-in, a quit
        /// and a close, and when the app goes to the background.</summary>
        internal void FlushGameplay(GameplayFlush flush)
        {
            IGameplayLayer? layer;
            var open = Array.Empty<ShardPilotTutorial>();
            long taken;
            lock (_gate)
            {
                taken = _takenFromQueue;
                layer = _gameplayLayer;
                if (_openTutorials.Count > 0) open = _openTutorials.ToArray();
            }

            var refused = false;
            for (var i = 0; i < open.Length && !refused; i++)
            {
                refused = !open[i].TryFlushStart(flush, out var error) && (error == "queue_full" || error == "shutdown");
            }
            if (!refused && layer != null) refused = !layer.Flush(flush);
            lock (_gate)
            {
                if (refused) PauseGameplayLocked(taken);
                else _gameplayRefusals = 0;
            }
        }

        // The queue took nothing, and neither did the storage behind it. Asking the storage costs a write each time, so what waits
        // is left alone until the worker takes events out of the queue, or else for a second, and for twice as long after each
        // refusal, up to a minute. The count is the one from before the try: room that came during it is not missed.
        private void PauseGameplayLocked(long takenBefore)
        {
            _gameplayRefusedAt = takenBefore;
            _gameplayRetryAtMs = ReadMonotonicMs() + Math.Min(GameplayWaitMs, 1000L << Math.Min(_gameplayRefusals, 6));
            _gameplayRefusals++;
        }

        // A start from before the answer joins the session that the game opens after it, and waits a minute for one.
        private long LateStartsDueMsLocked(long nowMs)
        {
            if (OpenSessionIdLocked() == null) return (_lateStartsHeldFromMs ??= nowMs) + GameplayWaitMs;
            _lateStartsHeldFromMs = null;
            return nowMs;
        }

        private bool LateStartsStillWait()
        {
            lock (_gate)
            {
                var nowMs = ReadMonotonicMs();
                return LateStartsDueMsLocked(nowMs) > nowMs;
            }
        }

        /// <summary>When the worker may try what waits, on the monotonic clock, or null when it has nothing to try. The worker's
        /// tick and its wait both ask here: a wait of nothing is always followed by a try, and a refused try by a pause.</summary>
        private long? NextGameplayTryMs()
        {
            lock (_gate)
            {
                var waiting = WaitingGameplayLocked();
                if (waiting.LateStarts == 0) _lateStartsHeldFromMs = null;
                if (waiting.Starts + waiting.LateStarts == 0 && waiting.FirstSumMs == null) return null;
                if (IntakeClosed || _closeRequested || _closeStarted || !AnalyticsAdmittedLocked) return null;

                // Without storage behind it a full queue gets room only from the worker itself, which then comes by here again.
                var full = _queue.Count >= _config.BufferSize;
                if (full && (_spool == null || _consentState != ShardPilotConsentState.Granted)) return null;

                var nowMs = ReadMonotonicMs();
                var next = waiting.Starts > 0 ? nowMs : long.MaxValue;
                if (waiting.LateStarts > 0) next = Math.Min(next, LateStartsDueMsLocked(nowMs));
                if (waiting.FirstSumMs.HasValue) next = Math.Min(next, waiting.FirstSumMs.Value + GameplayWaitMs);
                var paused = _gameplayRefusals > 0 && _takenFromQueue == _gameplayRefusedAt;
                return paused ? Math.Max(next, _gameplayRetryAtMs) : next;
            }
        }

        private bool GameplayIsDue()
        {
            var next = NextGameplayTryMs();
            return next.HasValue && next.Value <= ReadMonotonicMs();
        }

        /// <summary>True when something was due, and was tried.</summary>
        internal bool MaybeFlushExpiredGameplayResourcesOnWorkerTick()
        {
            if (!GameplayIsDue()) return false;
            FlushGameplay(GameplayFlush.Due);
            // Whatever would still be due at once, for whatever reason, would send the worker round and round.
            if (GameplayIsDue())
            {
                lock (_gate) PauseGameplayLocked(_takenFromQueue);
            }
            // The game may have gone to the background meanwhile, and its pause did not see what was on its way.
            SettleGameplayCall();
            return true;
        }

        internal TimeSpan CapWaitToGameplayResourceDeadline(TimeSpan wait)
        {
            var next = NextGameplayTryMs();
            if (!next.HasValue) return wait;
            var remaining = TimeSpan.FromMilliseconds(Math.Max(0L, next.Value - ReadMonotonicMs()));
            return remaining < wait ? remaining : wait;
        }

        /// <summary>The end of every call that was taken. In the foreground what waits leaves with its minute or with the next
        /// pause. In the background the game may be killed without a word, so it leaves and is saved at once.</summary>
        internal void SettleGameplayCall()
        {
            lock (_gate)
            {
                if (_backgroundedAtUtc == default(DateTime) || IntakeClosed) return;
            }
            FlushGameplay(GameplayFlush.All);
            PersistAndDrainInBackground();
        }

        internal void UnregisterOpenTutorial(ShardPilotTutorial tutorial)
        {
            lock (_gate) _openTutorials.Remove(tutorial);
        }

        // Registers the object and looks at the consent in the same hold: a denial that came since its start has not
        // seen it. Returns why the object cannot be open, or null.
        private string? OpenTutorial(ShardPilotTutorial tutorial, long createdEpoch)
        {
            string? refusal;
            lock (_gate)
            {
                refusal = GameplayAdmissionOverLocked(null, createdEpoch) ??
                    (IntakeClosed || _closeRequested || _closeStarted ? "shutdown" : null);
                if (refusal == null) _openTutorials.Add(tutorial);
            }
            if (refusal == "consent_denied") tutorial.OnConsentLostLocked();
            return refusal;
        }

        /// <summary>Sends the start of a new object, or gives back the start that waits: for the answer, or for room in the queue.
        /// An error it leaves, other than those of the answer, means that the start can never be sent.</summary>
        internal GameplayStart? SendOrKeepStart(string eventName, Dictionary<string, object> props,
            in GameplayAdmission admission, ref string? error)
        {
            if (error == null)
            {
                props.Remove("late");
                if (EnqueueBufferedGameplayEvent(eventName, GameplayStart.SchemaVersion, props, admission.WithoutSession(), out error)) return null;
                if (error == "queue_full")
                {
                    error = null;
                    return new GameplayStart(eventName, props, false, admission);
                }
                // Another declaration took the place of the one it was made under, a moment ago: it waits for that answer.
                if (error == "non_objection_retired") error = "consent_pending";
            }
            if (error != "consent_pending") return null;
            // What can never be sent is refused at the call, and not when the answer comes.
            props["late"] = true;
            string? never = _config.Source != ShardPilotSource.Client ? "source_not_client" : null;
            if (never == null) AdmitEventSize(LongestGameplayEvent(eventName, GameplayStart.SchemaVersion, props, null), code => never = code, retain: false);
            if (never == null) return new GameplayStart(eventName, props, true, default);
            error = never;
            return null;
        }

        /// <summary>Sends a start that waited. True when it waits no more: it was sent, or it belongs to an earlier answer and is
        /// dropped.</summary>
        internal bool SendWaitingStart(GameplayStart start, long createdEpoch, GameplayFlush flush, out string? error)
        {
            var last = flush == GameplayFlush.Last;
            var admission = start.Admission;
            if (start.Late)
            {
                if (!TryCaptureGameplayAdmission(out var now, out error, closing: last)) return false;
                if (flush == GameplayFlush.Due && LateStartsStillWait())
                {
                    error = "consent_pending";
                    return false;
                }
                // The answer of now, unless a denial came between: then the object is withdrawn.
                admission = new GameplayAdmission(now.Origin, createdEpoch, now.Decision, null, default);
            }

            if (EnqueueBufferedGameplayEvent(start.EventName, GameplayStart.SchemaVersion, start.Props, admission, out error,
                sameDecision: !start.Late, last: last)) return true;
            if (error != "consent_renewed" && error != "non_objection_retired") return false;
            error = start.Late ? "consent_pending" : null;
            return !start.Late;
        }

        // The event as it is at its longest: with the last sequence, and with an id like the one the SDK gives a session when
        // none is open yet.
        private ShardPilotEvent LongestGameplayEvent(string eventName, int schemaVersion, Dictionary<string, object> props, string? sessionId)
        {
            return PrepareEventCore(new ShardPilotEvent
            {
                Name = eventName,
                SchemaVersion = schemaVersion,
                Props = props,
                SessionId = sessionId ?? new string('0', 36),
                SessionSequence = uint.MaxValue,
                TimestampUtc = DateTime.MaxValue
            }, normalizedCustomName: eventName);
        }

        /// <summary>Whether an event with these properties can be sent, however long it waits.</summary>
        internal bool FitsGameplayEvent(string eventName, int schemaVersion, Dictionary<string, object> props, string? sessionId)
        {
            return _config.Source == ShardPilotSource.Client && !ShardPilotJson.EventExceedsSizeLimit(
                ShardPilotJson.SerializeEnvelope(_config, LongestGameplayEvent(eventName, schemaVersion, props, sessionId)), out _);
        }

        internal bool EnqueueGameplayEvent(
            string eventName,
            int schemaVersion,
            Dictionary<string, object> props,
            out string? error,
            long? expectedConsentEpoch = null)
        {
            if (EnqueueTypedEvent(
                eventName,
                props,
                out error,
                schemaVersion: schemaVersion,
                expectedConsentEpoch: expectedConsentEpoch,
                retainOnQueueFull: true))
            {
                SettleGameplayCall();
                return true;
            }
            error = GameplayRefusal(error, expectedConsentEpoch);
            return false;
        }

        // The event path names a refusal in its own words, and some of them only in general. This says it in
        // the words of the gameplay calls, so that a caller can tell "again later" from "never".
        private string? GameplayRefusal(string? error, long? expectedEpoch)
        {
            lock (_gate)
            {
                if (error == "queue_full" || error == "shutdown" || error == ShardPilotExperimentApply.EnvelopeTooLarge) return error;
                if ((expectedEpoch.HasValue && expectedEpoch.Value != _consentDenialEpoch) ||
                    ShardPilotConsent.IsDeniedState(_consentState)) return "consent_denied";
                if (!AnalyticsAdmittedLocked) return "consent_pending";
                if (error != "event_rejected" && error != "not_enqueued") return error;
                // Storage took nothing for a full queue, or there was no room for the session's own start:
                // nothing is wrong with the event, so it can be made again.
                return IntakeClosed ? "shutdown" : "queue_full";
            }
        }

        internal bool EnqueueBufferedGameplayEvent(
            string eventName,
            int schemaVersion,
            Dictionary<string, object> props,
            in GameplayAdmission admission,
            out string? error,
            bool sameDecision = false,
            bool last = false)
        {
            lock (_gate)
            {
                error = !last && (IntakeClosed || _closeRequested) ? "shutdown"
                    : GameplayAdmissionOverLocked(admission.Origin, admission.DenialEpoch);
                if (error == null && sameDecision && admission.Decision != _consentDecisionGeneration) error = "consent_renewed";
                if (error == null && (admission.Origin == null
                    ? _consentState != ShardPilotConsentState.Granted : !AnalyticsAdmittedLocked)) error = "consent_pending";
                if (error != null) return false;
            }

            if (EnqueueTypedEvent(
                eventName,
                props,
                out error,
                occurredAt: admission.MadeAtUtc,
                schemaVersion: schemaVersion,
                preserveNonObjectionOrigin: true,
                capturedNonObjectionOrigin: admission.Origin,
                expectedConsentEpoch: admission.DenialEpoch,
                retainOnQueueFull: true,
                closingDrain: last,
                sessionId: admission.SessionId)) return true;
            error = GameplayRefusal(error, admission.DenialEpoch);
            return false;
        }

        /// <summary>Emits <c>app.screen_view</c> v1 with <c>screen_name</c> and
        /// <c>previous_screen_name</c> (omitted on the first screen or after consent denial).
        /// Never emits <c>mobile_screen_view</c>. True: it is sent. False: nothing is kept.</summary>
        public bool ScreenView(string name, EventProperties? props = null)
        {
            return ScreenView(name, props, out _);
        }

        /// <summary>Emits <c>app.screen_view</c> v1 and reports any refusal code via <paramref name="error"/>.</summary>
        public bool ScreenView(string name, EventProperties? props, out string? error)
        {
            if (!TryNormalizeText128(name, required: true, out var cleanName))
            {
                error = "invalid_screen_name";
                return false;
            }

            if (!TryCopyCallerProps(props, out var payload, out error))
            {
                return false;
            }

            string? previous;
            long capturedEpoch;
            lock (_gate)
            {
                if (_closed || _closeRequested || _closeStarted)
                {
                    error = "shutdown";
                    return false;
                }
                if (!AnalyticsAdmittedLocked)
                {
                    error = _consentState == ShardPilotConsentState.Unknown ? "consent_pending" : "consent_denied";
                    return false;
                }
                previous = _lastScreenName;
                capturedEpoch = _consentDenialEpoch;
            }

            payload["screen_name"] = cleanName!;
            if (!string.IsNullOrEmpty(previous))
            {
                payload["previous_screen_name"] = previous!;
            }
            else
            {
                payload.Remove("previous_screen_name");
            }

            if (!EnqueueGameplayEvent(ScreenViewEventName, 1, payload, out error, capturedEpoch))
            {
                return false;
            }

            PreScreenHistoryPublishHookForTesting?.Invoke();
            lock (_gate)
            {
                // A consent lost since the event was taken has cleared the history: it stays cleared.
                if (_consentDenialEpoch == capturedEpoch && AnalyticsAdmittedLocked)
                {
                    _lastScreenName = cleanName;
                }
            }
            return true;
        }

        /// <summary>Emits <c>app.feature_used</c> v1 with <c>feature_key</c>.</summary>
        public bool FeatureUsed(string key, EventProperties? props = null)
        {
            return FeatureUsed(key, props, out _);
        }

        /// <summary>Emits <c>app.feature_used</c> v1 and reports any refusal code via <paramref name="error"/>.</summary>
        public bool FeatureUsed(string key, EventProperties? props, out string? error)
        {
            if (!TryNormalizeText128(key, required: true, out var cleanKey))
            {
                error = "invalid_feature_key";
                return false;
            }

            if (!TryCopyCallerProps(props, out var payload, out error))
            {
                return false;
            }

            if (!IsAnalyticsAdmittedInternal)
            {
                error = ConsentRefusalCodeInternal;
                return false;
            }

            payload["feature_key"] = cleanKey!;
            return EnqueueGameplayEvent(FeatureUsedEventName, 1, payload, out error);
        }

        /// <summary>Starts or resumes a tutorial. Never null. Before the answer about consent the object works too: its start goes
        /// out with <c>late: true</c> in the session that opens after the answer.</summary>
        public ShardPilotTutorial StartTutorial(string id, ShardPilotTutorialOptions? options = null)
        {
            return StartTutorial(id, options, out _);
        }

        /// <summary>Starts or resumes a stateful tutorial/onboarding handle and reports any refusal code via <paramref name="error"/>.</summary>
        public ShardPilotTutorial StartTutorial(string id, ShardPilotTutorialOptions? options, out string? error)
        {
            if (!TryNormalizeText128(id, required: true, out var cleanId))
            {
                error = "invalid_tutorial_id";
                return RefusedTutorial(string.Empty, error);
            }

            var elapsedMs = options != null ? options.ElapsedMs : 0L;
            if (elapsedMs < 0)
            {
                error = "invalid_elapsed_ms";
                return RefusedTutorial(cleanId!, error);
            }

            if (!TryNormalizeText128(options?.LastStepId, required: false, out var cleanLastStep))
            {
                error = "invalid_step_id";
                return RefusedTutorial(cleanId!, error);
            }

            if (!TryCopyCallerProps(options?.Props, out var startProps, out error))
            {
                return RefusedTutorial(cleanId!, error!);
            }

            var resumed = options != null && options.Resumed;
            var startedActiveMs = ReadActiveElapsedMs();
            TryCaptureGameplayAdmission(out var admission, out error);
            GameplayStart? start = null;
            if (!resumed && error != "shutdown")
            {
                startProps["tutorial_id"] = cleanId!;
                start = SendOrKeepStart(TutorialStartEventName, startProps, admission, ref error);
            }
            // Any refusal of the start but one of the answer is one of the object: an end without a start would follow.
            if (error != null && error != "consent_pending" && error != "consent_denied") return RefusedTutorial(cleanId!, error);

            var tutorial = new ShardPilotTutorial(
                this,
                cleanId!,
                resumed,
                cleanLastStep,
                elapsedMs,
                startedActiveMs,
                isValid: true,
                refusal: error == "consent_denied" ? error : null,
                createdDenialEpoch: admission.DenialEpoch,
                start: start,
                initialError: error);
            if (error == "consent_denied") return tutorial;

            PreTutorialRegisterHookForTesting?.Invoke();
            var refusal = OpenTutorial(tutorial, admission.DenialEpoch);
            if (refusal == null)
            {
                if (error == null) SettleGameplayCall();
                return tutorial;
            }
            error = refusal;
            return refusal == "shutdown" ? RefusedTutorial(cleanId!, refusal) : tutorial;
        }

        private ShardPilotTutorial RefusedTutorial(string id, string error)
        {
            return new ShardPilotTutorial(this, id, false, null, 0, 0, false, null, 0, null, error);
        }

        internal static bool HasUnpairedSurrogate(string text)
        {
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1])) return true;
                    i++;
                }
                else if (char.IsLowSurrogate(c))
                {
                    return true;
                }
            }
            return false;
        }

        internal static bool TryNormalizeText128(string? value, bool required, out string? normalized)
        {
            if (value == null)
            {
                normalized = null;
                return !required;
            }

            var trimmed = value.Trim();
            if (trimmed.Length == 0 || trimmed.Length > 128 || HasUnpairedSurrogate(trimmed))
            {
                normalized = null;
                return false;
            }

            normalized = trimmed;
            return true;
        }

        internal static bool TryCopyCallerProps(EventProperties? props, out Dictionary<string, object> result, out string? error)
        {
            result = new Dictionary<string, object>(StringComparer.Ordinal);
            error = null;
            if (props == null)
            {
                return true;
            }

            try
            {
                foreach (var kv in props)
                {
                    if (string.IsNullOrEmpty(kv.Key)) continue;
                    if (kv.Key.StartsWith("sp_", StringComparison.Ordinal))
                    {
                        error = "reserved_prop_prefix";
                        return false;
                    }
                    if (kv.Value != null)
                    {
                        if ((kv.Value is string s && HasUnpairedSurrogate(s)) || !TryDetach(kv.Value, out var value))
                        {
                            error = "invalid_prop_value";
                            return false;
                        }
                        result[kv.Key] = value;
                    }
                }
                return true;
            }
            catch (Exception)
            {
                // The caller's own map or list failed, or changed while it was read. That never reaches the game.
                error = "invalid_prop_value";
                return false;
            }
        }

        // A list, a map or any other object of the caller can change after the call. What an event says, also
        // one that waits, is what they held at the call: the value as the event would have carried it then.
        private static bool TryDetach(object value, out object detached)
        {
            detached = value;
            if (value is string || (value is ValueType && !(value is System.Collections.IEnumerable))) return true;
            var captured = ShardPilotJson.CaptureMap(new Dictionary<string, object>(StringComparer.Ordinal) { { "value", value } });
            if (!ShardPilotJsonParser.TryParseObject(captured, out var map)) return false;
            detached = map["value"];
            return true;
        }
    }
}
