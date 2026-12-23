#nullable disable annotations
using EventProperties = System.Collections.Generic.IDictionary<string, object>;
#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

[assembly: InternalsVisibleTo("ShardPilot.Tests")]

namespace ShardPilot.Gameplay
{
    /// <summary>Explicit outcome for <see cref="ShardPilotProgression.Finish(ShardPilotProgressionResult, ShardPilotFinishOptions?)"/>.
    /// There is no default result.</summary>
    public enum ShardPilotProgressionResult
    {
        /// <summary>The player reached the goal.</summary>
        Success,

        /// <summary>The player did not reach it.</summary>
        Failure,

        /// <summary>Nobody won.</summary>
        Draw,

        /// <summary>The player left before the end.</summary>
        Abandoned,

        /// <summary>It is over, and there was nothing to win, as in an endless run.</summary>
        Ended
    }

    /// <summary>Optional parameters for <see cref="ShardPilotGameplay.StartProgression"/> and
    /// <see cref="ShardPilotGameplay.RestoreProgression"/>.</summary>
    public sealed class ShardPilotProgressionOptions
    {
        /// <summary>Its fixed place in the game, from 0.</summary>
        public int? Index { get; set; }

        /// <summary>Which try of the player this is, from 1.</summary>
        public int? Attempt { get; set; }

        /// <summary>The mode it is played in, such as <c>campaign</c>.</summary>
        public string? Mode { get; set; }

        /// <summary>The id to give it, a real UUID. Without one the SDK makes it. Only for a start.</summary>
        public string? Uuid { get; set; }

        /// <summary>The progression it is a part of, such as the match of a round.</summary>
        public ShardPilotProgression? Parent { get; set; }

        /// <summary>The same by its id, when the object is not at hand.</summary>
        public string? ParentId { get; set; }

        /// <summary>The active time before this launch, in milliseconds. Only for a restore.</summary>
        public long? ElapsedMs { get; set; }

        /// <summary>The studio's own properties of the start. Only for a start.</summary>
        public EventProperties? Props { get; set; }
    }

    /// <summary>Optional parameters for <see cref="ShardPilotProgression.Finish(ShardPilotProgressionResult, ShardPilotFinishOptions?)"/>.</summary>
    public sealed class ShardPilotFinishOptions
    {
        /// <summary>The points of the player, or any other result as a number.</summary>
        public double? Score { get; set; }

        /// <summary>Why it ended this way, such as <c>no_moves</c>.</summary>
        public string? Reason { get; set; }

        /// <summary>The duration to report instead of the active time that the SDK measured.</summary>
        public long? DurationMs { get; set; }

        /// <summary>The studio's own properties of the end.</summary>
        public EventProperties? Props { get; set; }
    }

    /// <summary>Optional parameters for <see cref="ShardPilotGameplay.Earn"/> and
    /// <see cref="ShardPilotGameplay.Spend"/>.</summary>
    public sealed class ShardPilotResourceOptions
    {
        /// <summary>The kind of item that was bought or sold, such as <c>booster</c>.</summary>
        public string? ItemType { get; set; }

        /// <summary>The item itself.</summary>
        public string? ItemId { get; set; }

        /// <summary>What the player has of the resource now.</summary>
        public double? BalanceAfter { get; set; }

        /// <summary>The progression it was earned or spent in.</summary>
        public ShardPilotProgression? Progression { get; set; }

        /// <summary>The same by its id, when the object is not at hand. The id is taken as it is: only the object knows that a denial
        /// has withdrawn it.</summary>
        public string? ProgressionId { get; set; }

        /// <summary>The studio's own properties. A call with them is not added up: it goes out as its own event at once.</summary>
        public EventProperties? Props { get; set; }
    }

    /// <summary>Stateful progression handle returned by <see cref="ShardPilotGameplay.StartProgression"/>
    /// or <see cref="ShardPilotGameplay.RestoreProgression"/>. Never null; an invalid start returns
    /// an object with <see cref="IsValid"/> false that refuses subsequent calls and states why.</summary>
    public sealed class ShardPilotProgression
    {
        private const string ProgressionEndEventName = "progression_end";
        private const int ProgressionSchemaVersion = 1;

        // One sender at a time for the start that waits. Taken before _lock, and never under the client's gate.
        private readonly object _startFlushGate = new object();
        private readonly object _lock = new object();
        private ShardPilotClient? _client;
        private readonly ShardPilotGameplay.ClientGameplayState? _state;
        private readonly int _createdLosses;
        private long _baseElapsedMs;
        private long _startedActiveMs;
        private bool _ended;
        private bool _finishing;
        private long _finalDurationMs;
        private int _continues;
        // The start, while it is not sent yet.
        private GameplayStart? _start;
        // Why this object refuses for good, or null while it works.
        private string? _refusal;
        private long _createdDenialEpoch;
        private string? _lastError;
        internal Action? PreActiveClockReadHookForTesting;
        internal Action? PreFinishEnqueueHookForTesting;

        internal ShardPilotProgression(
            ShardPilotClient? client,
            ShardPilotGameplay.ClientGameplayState? state,
            long startSequence,
            string id,
            string kind,
            string? name,
            int? index,
            int? attempt,
            string? mode,
            string? parentId,
            long baseElapsedMs,
            long startedActiveMs,
            bool isValid,
            string? initialError,
            string? refusal = null,
            long createdDenialEpoch = 0,
            GameplayStart? start = null)
        {
            _client = client;
            _state = state;
            _createdLosses = state?.Losses ?? 0;
            StartSequence = startSequence;
            Id = id;
            Kind = kind;
            Name = name;
            Index = index;
            Attempt = attempt;
            Mode = mode;
            ParentId = parentId;
            _baseElapsedMs = baseElapsedMs;
            _startedActiveMs = startedActiveMs;
            IsValid = isValid;
            _refusal = refusal;
            _createdDenialEpoch = createdDenialEpoch;
            _start = start;
            Late = start != null && start.Late;
            _lastError = initialError;
        }

        internal void CountWaiting(ref GameplayWaiting waiting)
        {
            lock (_lock)
            {
                if (!_ended && _refusal == null) waiting.Add(_start);
            }
        }

        // A denial since this object was made withdrew it for good, also when it had ended before the denial
        // and also when it moved to the next client in between.
        private bool Withdrawn => _state != null && _state.Losses != _createdLosses;

        /// <summary>Why no other call may name this object, or null while it may be named: the denial that
        /// withdrew it, and otherwise <paramref name="invalid"/> for one that was refused.</summary>
        internal string? NamingRefusal(string invalid)
        {
            string? refusal;
            lock (_lock) refusal = _refusal;
            if (Withdrawn || refusal == "consent_denied") return "consent_denied";
            return IsValid && refusal == null ? null : invalid;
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
                if (!over) _state?.RemoveOpenProgression(this);
                return over;
            }
        }

        internal void OnNonObjectionRetired()
        {
            lock (_lock)
            {
                if (_start?.Admission.Origin != null) _start = null;
            }
        }

        internal long StartSequence { get; }

        /// <summary>Its id, a UUID. Save it to go on with <see cref="ShardPilotGameplay.RestoreProgression(string, string, string?, ShardPilotProgressionOptions?)"/>
        /// after a restart.</summary>
        public string Id { get; }
        public string Kind { get; }
        public string? Name { get; }
        public int? Index { get; }
        public int? Attempt { get; }
        public string? Mode { get; }
        public string? ParentId { get; }

        /// <summary>False when the start was refused: every call on this object is refused then, and <see cref="LastError"/>
        /// says why.</summary>
        public bool IsValid { get; }

        /// <summary>Whether it was finished, and not reopened since.</summary>
        public bool IsEnded
        {
            get
            {
                lock (_lock) return _ended;
            }
        }

        /// <summary>How often it was reopened.</summary>
        public int Continues
        {
            get
            {
                lock (_lock) return _continues;
            }
        }

        /// <summary>Whether it was begun before the answer about consent. Its start and its end say so with <c>late: true</c>.</summary>
        public bool Late { get; }

        /// <summary>Why the last call on this object was refused, or null when it was taken.</summary>
        public string? LastError
        {
            get
            {
                lock (_lock) return _lastError;
            }
        }

        /// <summary>The active time since the start, without the time in the background and between a finish and a reopen.</summary>
        public long ElapsedMs
        {
            get
            {
                lock (_lock) return _ended ? _finalDurationMs : ComputeActiveElapsedMsLocked();
            }
        }

        /// <summary>Ends it. A second finish is refused unless <see cref="Reopen()"/> came between. False when it was refused; after
        /// <c>queue_full</c> it stays open with its clock running and this can be called again.</summary>
        public bool Finish(ShardPilotProgressionResult result, ShardPilotFinishOptions? options = null)
        {
            return Finish(result, options, out _);
        }

        public bool Finish(ShardPilotProgressionResult result, ShardPilotFinishOptions? options, out string? error)
        {
            return Finish(FormatResult(result), options, out error);
        }

        /// <summary>The same with the result as it stands on the wire: <c>success</c>, <c>failure</c>, <c>draw</c>, <c>abandoned</c> or
        /// <c>ended</c>.</summary>
        public bool Finish(string result, ShardPilotFinishOptions? options = null)
        {
            return Finish(result, options, out _);
        }

        public bool Finish(string result, ShardPilotFinishOptions? options, out string? error)
        {
            if (!IsValid)
            {
                error = LastError ?? "invalid_progression";
                return false;
            }

            if (!TryNormalizeResult(result, out var cleanResult))
            {
                error = "invalid_result";
                SetLastError(error);
                return false;
            }

            var durationMs = options?.DurationMs;
            if (durationMs.HasValue && durationMs.Value < 0)
            {
                error = "invalid_duration_ms";
                SetLastError(error);
                return false;
            }

            var score = options?.Score;
            if (score.HasValue && !ShardPilotGameplay.IsValidFiniteNumber(score.Value))
            {
                error = "invalid_score";
                SetLastError(error);
                return false;
            }

            if (!ShardPilotClient.TryNormalizeText128(options?.Reason, required: false, out var cleanReason))
            {
                error = "invalid_reason";
                SetLastError(error);
                return false;
            }

            if (!ShardPilotClient.TryCopyCallerProps(options?.Props, out var payload, out error))
            {
                SetLastError(error);
                return false;
            }

            if (Withdrawn) OnConsentLost();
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
                    OnConsentLost();
                }
                error = preRefusal;
                SetLastError(error);
                return false;
            }

            long resolvedDuration;
            int continuesSnapshot;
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

                resolvedDuration = durationMs ?? ComputeActiveElapsedMsLocked();
                continuesSnapshot = _continues;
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

                // Flush resource transactions tied to this progression before emitting progression_end.
                _state?.FlushResourcesForProgression(Id);

                payload["progression_id"] = Id;
                payload["kind"] = Kind;
                payload["result"] = cleanResult!;
                payload["duration_ms"] = resolvedDuration;

                if (Name != null) payload["name"] = Name;
                else payload.Remove("name");

                if (Index.HasValue) payload["index"] = Index.Value;
                else payload.Remove("index");

                if (Attempt.HasValue) payload["attempt"] = Attempt.Value;
                else payload.Remove("attempt");

                if (Mode != null) payload["mode"] = Mode;
                else payload.Remove("mode");

                if (ParentId != null) payload["parent_id"] = ParentId;
                else payload.Remove("parent_id");

                if (Late) payload["late"] = true;
                else payload.Remove("late");

                if (score.HasValue) payload["score"] = ShardPilotGameplay.BoxJsonNumber(score.Value);
                else payload.Remove("score");

                if (cleanReason != null) payload["reason"] = cleanReason;
                else payload.Remove("reason");

                if (continuesSnapshot > 0) payload["continues"] = continuesSnapshot;
                else payload.Remove("continues");

                PreFinishEnqueueHookForTesting?.Invoke();
                ok = client.EnqueueGameplayEvent(
                    ProgressionEndEventName,
                    ProgressionSchemaVersion,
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
                        _finalDurationMs = resolvedDuration;
                        _ended = true;
                        _start = null;
                    }
                    else if (string.Equals(error, "consent_denied", StringComparison.Ordinal))
                    {
                        _refusal = error;
                    }
                    _lastError = ok ? null : error;
                }
                if (over) _state?.RemoveOpenProgression(this);
            }
            return ok;
        }

        /// <summary>The same try goes on after its end, for a video or a gem. A new try is a new start.</summary>
        public bool Reopen()
        {
            return Reopen(out _);
        }

        public bool Reopen(out string? error)
        {
            if (!IsValid)
            {
                error = LastError ?? "invalid_progression";
                return false;
            }

            if (Withdrawn) OnConsentLost();
            // Finished before a sign-in and continued after it: the open ones have moved to the next client.
            var owner = _state?.Client;
            lock (_lock)
            {
                if (ReferenceEquals(owner, _client)) owner = null;
            }
            if (owner != null) RebindClient(owner, samePerson: false);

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

                if (!_ended)
                {
                    error = "not_ended";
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
                    OnConsentLost();
                }
                error = preRefusal;
                SetLastError(error);
                return false;
            }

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

                if (!_ended)
                {
                    error = "not_ended";
                    _lastError = error;
                    return false;
                }

                client = _client;
                createdEpoch = _createdDenialEpoch;
                _ended = false;
                _continues++;
                _baseElapsedMs = _finalDurationMs;
                _startedActiveMs = client != null ? client.ReadActiveElapsedMs() : 0;
                _lastError = null;
            }

            error = _state != null && client != null ? _state.Open(client, this, createdEpoch) : null;
            if (error == null) return true;
            lock (_lock)
            {
                if (_refusal == null)
                {
                    _ended = true;
                    if (_continues > 0) _continues--;
                }
                _lastError = error;
            }
            return false;
        }

        internal void OnConsentLost()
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
                var elapsed = _ended ? _finalDurationMs : ComputeActiveElapsedMsLocked();
                _client = nextClient;
                _baseElapsedMs = elapsed;
                _startedActiveMs = nextClient.ReadActiveElapsedMs();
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

        private long ComputeActiveElapsedMsLocked()
        {
            if (_client == null) return _baseElapsedMs;
            PreActiveClockReadHookForTesting?.Invoke();
            var delta = _client.ReadActiveElapsedMs() - _startedActiveMs;
            return _baseElapsedMs + (delta > 0 ? delta : 0);
        }

        private void SetLastError(string? error)
        {
            lock (_lock) _lastError = error;
        }

        private static string FormatResult(ShardPilotProgressionResult result)
        {
            switch (result)
            {
                case ShardPilotProgressionResult.Success: return "success";
                case ShardPilotProgressionResult.Failure: return "failure";
                case ShardPilotProgressionResult.Draw: return "draw";
                case ShardPilotProgressionResult.Abandoned: return "abandoned";
                case ShardPilotProgressionResult.Ended: return "ended";
                default: return string.Empty;
            }
        }

        private static bool TryNormalizeResult(string? result, out string? normalized)
        {
            switch (result)
            {
                case "success":
                case "failure":
                case "draw":
                case "abandoned":
                case "ended":
                    normalized = result;
                    return true;
                default:
                    normalized = null;
                    return false;
            }
        }
    }

    /// <summary>Optional Gameplay Layer for ShardPilot Unity SDK (<c>ShardPilot.Unity.Gameplay</c>).
    /// Provides SDK-owned stateful progressions (<see cref="StartProgression"/>,
    /// <see cref="CurrentProgression"/>, <see cref="RestoreProgression"/>) and SDK-aggregated
    /// resource transactions (<see cref="Earn"/>, <see cref="Spend"/>).</summary>
    public static class ShardPilotGameplay
    {
        private const string ProgressionStartEventName = "progression_start";
        private const string EconomyTxEventName = "economy_tx";
        private const int EconomyClientSchemaVersion = 3;
        private const int MaxKindLength = 40;
        private const int MaxWaitingSums = 64;
        private const double MaxFiniteNumber = 1e308d;
        private const string NilUuid = "00000000-0000-0000-0000-000000000000";
        internal static Action? PreProgressionRegisterHookForTesting;

        private static readonly object StatesLock = new object();
        private static ConditionalWeakTable<ShardPilotClient, ClientGameplayState> _states =
            new ConditionalWeakTable<ShardPilotClient, ClientGameplayState>();

        static ShardPilotGameplay()
        {
            ShardPilotClient.RegisterGameplayHandoffHook(HandoffState);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnPlayModeEnter()
        {
            lock (StatesLock)
            {
                _states = new ConditionalWeakTable<ShardPilotClient, ClientGameplayState>();
            }
            ShardPilotClient.RegisterGameplayHandoffHook(HandoffState);
        }

        private static void HandoffState(ShardPilotClient previous, ShardPilotClient next)
        {
            ClientGameplayState? moves;
            ClientGameplayState stays;
            lock (StatesLock)
            {
                if (!_states.TryGetValue(previous, out moves)) return;
                stays = moves.LeaveSumsBehind(previous, next);
                _states.Remove(previous);
                _states.Add(previous, stays);
                _states.Remove(next);
                _states.Add(next, moves);
            }
            previous.RegisterGameplayLayer(stays);
            moves.RebindOpenProgressions(next, next.IsSamePersonAs(previous));
            next.RegisterGameplayLayer(moves);
        }

        private static ClientGameplayState GetState(ShardPilotClient client)
        {
            lock (StatesLock)
            {
                if (_states.TryGetValue(client, out var existing))
                {
                    return existing;
                }

                var created = new ClientGameplayState(client);
                _states.Add(client, created);
                client.RegisterGameplayLayer(created);
                return created;
            }
        }

        /// <summary>Starts a level, a match, a round or anything else that begins, lasts and ends. Never null. Before the answer about
        /// consent the object works too: its start goes out with <c>late: true</c> in the session that opens after the answer.</summary>
        /// <param name="kind">Its type, such as <c>level</c>: 1 to 40 letters <c>a-z</c> and underscores, no digits.</param>
        /// <param name="name">Its name in the content of the game, up to 128 characters.</param>
        public static ShardPilotProgression StartProgression(string kind, string? name = null, ShardPilotProgressionOptions? options = null)
        {
            return StartProgression(ShardPilotSdk.Client, kind, name, options, out _);
        }

        public static ShardPilotProgression StartProgression(string kind, string? name, ShardPilotProgressionOptions? options, out string? error)
        {
            return StartProgression(ShardPilotSdk.Client, kind, name, options, out error);
        }

        public static ShardPilotProgression StartProgression(ShardPilotClient? client, string kind, string? name = null, ShardPilotProgressionOptions? options = null)
        {
            return StartProgression(client, kind, name, options, out _);
        }

        public static ShardPilotProgression StartProgression(ShardPilotClient? client, string kind, string? name, ShardPilotProgressionOptions? options, out string? error)
        {
            if (!IsValidKind(kind))
            {
                error = "invalid_kind";
                return InvalidProgression(client, kind, error);
            }

            if (!ShardPilotClient.TryNormalizeText128(name, required: false, out var cleanName))
            {
                error = "invalid_name";
                return InvalidProgression(client, kind, error);
            }

            int? index = options?.Index;
            if (index.HasValue && index.Value < 0)
            {
                error = "invalid_index";
                return InvalidProgression(client, kind, error);
            }

            int? attempt = options?.Attempt;
            if (attempt.HasValue && attempt.Value < 1)
            {
                error = "invalid_attempt";
                return InvalidProgression(client, kind, error);
            }

            if (!ShardPilotClient.TryNormalizeText128(options?.Mode, required: false, out var cleanMode))
            {
                error = "invalid_mode";
                return InvalidProgression(client, kind, error);
            }

            string id;
            if (options != null && options.Uuid != null)
            {
                if (!TryNormalizeUuid(options.Uuid, out var cleanUuid))
                {
                    error = "invalid_uuid";
                    return InvalidProgression(client, kind, error);
                }
                id = cleanUuid!;
            }
            else
            {
                id = Guid.NewGuid().ToString("D");
            }

            if (!TryResolveNamed(options?.Parent, options?.ParentId, "invalid_parent_id", out var cleanParentId, out error))
            {
                return InvalidProgression(client, kind, error!);
            }

            if (!ShardPilotClient.TryCopyCallerProps(options?.Props, out var startProps, out error))
            {
                return InvalidProgression(client, kind, error!);
            }

            if (client == null)
            {
                error = "client_not_initialized";
                return new ShardPilotProgression(null, null, 0, id, kind, cleanName, index, attempt, cleanMode, cleanParentId, 0, 0, false, error);
            }

            client.TryCaptureGameplayAdmission(out var admission, out error);
            var startedActiveMs = client.ReadActiveElapsedMs();
            // An object that refuses and says why.
            ShardPilotProgression Refused(string why) =>
                new ShardPilotProgression(client, null, 0, id, kind, cleanName, index, attempt, cleanMode, cleanParentId, 0, startedActiveMs, false, why);
            if (error == "shutdown") return Refused(error);

            var state = GetState(client);
            var seq = state.NextStartSequence();
            startProps["progression_id"] = id;
            startProps["kind"] = kind;

            if (cleanName != null) startProps["name"] = cleanName;
            else startProps.Remove("name");

            if (index.HasValue) startProps["index"] = index.Value;
            else startProps.Remove("index");

            if (attempt.HasValue) startProps["attempt"] = attempt.Value;
            else startProps.Remove("attempt");

            if (cleanMode != null) startProps["mode"] = cleanMode;
            else startProps.Remove("mode");

            if (cleanParentId != null) startProps["parent_id"] = cleanParentId;
            else startProps.Remove("parent_id");

            var start = client.SendOrKeepStart(ProgressionStartEventName, startProps, admission, ref error);
            // Any refusal of the start but one of the answer is one of the object: an end without a start would follow.
            if (error != null && error != "consent_pending" && error != "consent_denied") return Refused(error);

            var prog = new ShardPilotProgression(
                client,
                state,
                seq,
                id,
                kind,
                cleanName,
                index,
                attempt,
                cleanMode,
                cleanParentId,
                0,
                startedActiveMs,
                isValid: true,
                initialError: error,
                refusal: error == "consent_denied" ? error : null,
                createdDenialEpoch: admission.DenialEpoch,
                start: start);
            if (error == "consent_denied") return prog;

            PreProgressionRegisterHookForTesting?.Invoke();
            var refusal = state.Open(client, prog, admission.DenialEpoch);
            if (refusal == null)
            {
                if (error == null) client.SettleGameplayCall();
                return prog;
            }
            error = refusal;
            return refusal == "shutdown" ? Refused(refusal) : prog;
        }

        /// <summary>The newest one of this type, and of this name when one is given, that is still open. Null when there is none.</summary>
        public static ShardPilotProgression? CurrentProgression(string kind, string? name = null)
        {
            return CurrentProgression(ShardPilotSdk.Client, kind, name);
        }

        public static ShardPilotProgression? CurrentProgression(ShardPilotClient? client, string kind, string? name = null)
        {
            if (client == null || !IsValidKind(kind)) return null;
            if (!ShardPilotClient.TryNormalizeText128(name, required: false, out var cleanName)) return null;
            return GetState(client).FindNewestOpenProgression(kind, cleanName);
        }

        /// <summary>Goes on after a restart with one that an earlier launch started, and sends nothing. An id that is open gives the open
        /// object. Never null.</summary>
        public static ShardPilotProgression RestoreProgression(string id, string kind, string? name = null, ShardPilotProgressionOptions? options = null)
        {
            return RestoreProgression(ShardPilotSdk.Client, id, kind, name, options, out _);
        }

        public static ShardPilotProgression RestoreProgression(string id, string kind, string? name, ShardPilotProgressionOptions? options, out string? error)
        {
            return RestoreProgression(ShardPilotSdk.Client, id, kind, name, options, out error);
        }

        public static ShardPilotProgression RestoreProgression(ShardPilotClient? client, string id, string kind, string? name = null, ShardPilotProgressionOptions? options = null)
        {
            return RestoreProgression(client, id, kind, name, options, out _);
        }

        public static ShardPilotProgression RestoreProgression(ShardPilotClient? client, string id, string kind, string? name, ShardPilotProgressionOptions? options, out string? error)
        {
            if (!TryNormalizeUuid(id, out var cleanId))
            {
                error = "invalid_uuid";
                return InvalidProgression(client, kind, error);
            }

            if (!IsValidKind(kind))
            {
                error = "invalid_kind";
                return InvalidProgression(client, kind, error);
            }

            if (!ShardPilotClient.TryNormalizeText128(name, required: false, out var cleanName))
            {
                error = "invalid_name";
                return InvalidProgression(client, kind, error);
            }

            var elapsedMs = options?.ElapsedMs ?? 0L;
            if (elapsedMs < 0)
            {
                error = "invalid_elapsed_ms";
                return InvalidProgression(client, kind, error);
            }

            int? index = options?.Index;
            if (index.HasValue && index.Value < 0)
            {
                error = "invalid_index";
                return InvalidProgression(client, kind, error);
            }

            int? attempt = options?.Attempt;
            if (attempt.HasValue && attempt.Value < 1)
            {
                error = "invalid_attempt";
                return InvalidProgression(client, kind, error);
            }

            if (!ShardPilotClient.TryNormalizeText128(options?.Mode, required: false, out var cleanMode))
            {
                error = "invalid_mode";
                return InvalidProgression(client, kind, error);
            }

            if (!TryResolveNamed(options?.Parent, options?.ParentId, "invalid_parent_id", out var cleanParentId, out error))
            {
                return InvalidProgression(client, kind, error!);
            }

            if (client == null)
            {
                error = "client_not_initialized";
                return new ShardPilotProgression(null, null, 0, cleanId!, kind, cleanName, index, attempt, cleanMode, cleanParentId, elapsedMs, 0, false, error);
            }

            client.TryCaptureGameplayAdmission(out var admission, out error);
            // Before the answer it goes on like one that was started here; only a denial and a close refuse it.
            if (error == "consent_pending") error = null;
            var startedActiveMs = client.ReadActiveElapsedMs();
            ShardPilotProgression? restored = null;
            if (error != "shutdown")
            {
                var state = GetState(client);
                var existing = state.FindOpenProgressionById(cleanId!);
                if (existing != null)
                {
                    error = null;
                    return existing;
                }

                restored = new ShardPilotProgression(client, state, state.NextStartSequence(), cleanId!, kind, cleanName, index, attempt, cleanMode, cleanParentId, elapsedMs, startedActiveMs, true, error, refusal: error, createdDenialEpoch: admission.DenialEpoch);
                if (error == null) error = state.Open(client, restored, admission.DenialEpoch);
            }
            return error == "shutdown"
                ? new ShardPilotProgression(client, null, 0, cleanId!, kind, cleanName, index, attempt, cleanMode, cleanParentId, elapsedMs, startedActiveMs, false, error)
                : restored!;
        }

        /// <summary>The player got something the game counts: coins, energy, lives. Never real money. Calls with the same resource,
        /// reason, item and progression are added up into one event a minute. True: it is sent. False: nothing is kept.</summary>
        public static bool Earn(string resource, double amount, string reason, ShardPilotResourceOptions? options = null)
        {
            return Earn(ShardPilotSdk.Client, resource, amount, reason, options, out _);
        }

        public static bool Earn(string resource, double amount, string reason, ShardPilotResourceOptions? options, out string? error)
        {
            return Earn(ShardPilotSdk.Client, resource, amount, reason, options, out error);
        }

        public static bool Earn(ShardPilotClient? client, string resource, double amount, string reason, ShardPilotResourceOptions? options = null)
        {
            return Earn(client, resource, amount, reason, options, out _);
        }

        public static bool Earn(ShardPilotClient? client, string resource, double amount, string reason, ShardPilotResourceOptions? options, out string? error)
        {
            return RecordResource(client, "source", resource, amount, reason, options, out error);
        }

        /// <summary>The player gave something the game counts. See <see cref="Earn(string, double, string, ShardPilotResourceOptions?)"/>.</summary>
        public static bool Spend(string resource, double amount, string reason, ShardPilotResourceOptions? options = null)
        {
            return Spend(ShardPilotSdk.Client, resource, amount, reason, options, out _);
        }

        public static bool Spend(string resource, double amount, string reason, ShardPilotResourceOptions? options, out string? error)
        {
            return Spend(ShardPilotSdk.Client, resource, amount, reason, options, out error);
        }

        public static bool Spend(ShardPilotClient? client, string resource, double amount, string reason, ShardPilotResourceOptions? options = null)
        {
            return Spend(client, resource, amount, reason, options, out _);
        }

        public static bool Spend(ShardPilotClient? client, string resource, double amount, string reason, ShardPilotResourceOptions? options, out string? error)
        {
            return RecordResource(client, "sink", resource, amount, reason, options, out error);
        }

        /// <summary>Sends the sums of <see cref="Earn(string, double, string, ShardPilotResourceOptions?)"/> and <see cref="Spend(string, double, string, ShardPilotResourceOptions?)"/>
        /// now. A game does not need it: they leave by themselves, also with a pause and with the end of a session.</summary>
        public static void FlushResources(ShardPilotClient? client = null)
        {
            (client ?? ShardPilotSdk.Client)?.FlushGameplay(GameplayFlush.All);
        }

        private static bool RecordResource(
            ShardPilotClient? client,
            string direction,
            string resource,
            double amount,
            string reason,
            ShardPilotResourceOptions? options,
            out string? error)
        {
            if (!ShardPilotClient.TryNormalizeText128(resource, required: true, out var cleanResource))
            {
                error = "invalid_resource";
                return false;
            }

            if (!IsValidFiniteNumber(amount) || amount <= 0d)
            {
                error = "invalid_amount";
                return false;
            }

            if (!ShardPilotClient.TryNormalizeText128(reason, required: true, out var cleanReason))
            {
                error = "invalid_reason";
                return false;
            }

            double? balanceAfter = options?.BalanceAfter;
            if (balanceAfter.HasValue && !IsValidFiniteNumber(balanceAfter.Value))
            {
                error = "invalid_balance_after";
                return false;
            }

            if (!ShardPilotClient.TryNormalizeText128(options?.ItemType, required: false, out var cleanItemType))
            {
                error = "invalid_item_type";
                return false;
            }

            if (!ShardPilotClient.TryNormalizeText128(options?.ItemId, required: false, out var cleanItemId))
            {
                error = "invalid_item_id";
                return false;
            }

            if (!TryResolveNamed(options?.Progression, options?.ProgressionId, "invalid_progression", out var cleanProgressionId, out error))
            {
                return false;
            }

            Dictionary<string, object>? payload = null;
            if (options?.Props != null && !ShardPilotClient.TryCopyCallerProps(options.Props, out payload, out error))
            {
                return false;
            }

            if (client == null)
            {
                error = "client_not_initialized";
                return false;
            }

            if (!client.TryCaptureGameplayAdmission(out var admission, out error))
            {
                return false;
            }

            var key = new ResourceKey(direction, cleanResource!, cleanReason!, cleanItemType, cleanItemId, cleanProgressionId,
                admission.Origin, admission.DenialEpoch);
            // A call with its own properties goes out alone and at once.
            if (payload == null || payload.Count == 0)
            {
                var taken = GetState(client).Add(client, key, amount, balanceAfter, admission, out var alone, out error);
                if (taken) client.SettleGameplayCall();
                if (!alone) return taken;
                payload = new Dictionary<string, object>(StringComparer.Ordinal);
            }

            PopulateResourcePayload(payload, key, amount, 1, balanceAfter);
            if (!client.EnqueueBufferedGameplayEvent(EconomyTxEventName, EconomyClientSchemaVersion, payload, admission, out error))
            {
                return false;
            }
            client.SettleGameplayCall();
            return true;
        }

        private static void PopulateResourcePayload(
            Dictionary<string, object> payload,
            in ResourceKey key,
            double amount,
            int count,
            double? balanceAfter)
        {
            payload["direction"] = key.Direction;
            payload["currency_type"] = key.Resource;
            payload["amount"] = BoxJsonNumber(amount);
            payload["reason"] = key.Reason;

            if (count > 1) payload["count"] = count;
            else payload.Remove("count");

            if (balanceAfter.HasValue) payload["balance_after"] = BoxJsonNumber(balanceAfter.Value);
            else payload.Remove("balance_after");

            if (key.ItemType != null) payload["item_type"] = key.ItemType;
            else payload.Remove("item_type");

            if (key.ItemId != null) payload["item_id"] = key.ItemId;
            else payload.Remove("item_id");

            if (key.ProgressionId != null) payload["progression_id"] = key.ProgressionId;
            else payload.Remove("progression_id");

            payload.Remove("match_id");
        }

        private static ShardPilotProgression InvalidProgression(ShardPilotClient? client, string? kind, string error)
        {
            return new ShardPilotProgression(client, null, 0, string.Empty, kind ?? string.Empty, null, null, null, null, null, 0, 0, false, error);
        }

        internal static bool IsValidKind(string? kind)
        {
            if (string.IsNullOrEmpty(kind) || kind!.Length > MaxKindLength) return false;
            for (var i = 0; i < kind.Length; i++)
            {
                var c = kind[i];
                var ok = (c >= 'a' && c <= 'z') || c == '_';
                if (!ok) return false;
            }
            return true;
        }

        internal static bool TryNormalizeUuid(string? raw, out string? normalized)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var s = raw!.Trim();
            if (s.Length != 36) return false;
            for (var i = 0; i < 36; i++)
            {
                var c = s[i];
                if (i == 8 || i == 13 || i == 18 || i == 23)
                {
                    if (c != '-') return false;
                }
                else
                {
                    var hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                    if (!hex) return false;
                }
            }
            if (string.Equals(s, NilUuid, StringComparison.Ordinal)) return false;
            normalized = s;
            return true;
        }

        internal static bool IsValidFiniteNumber(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value) && Math.Abs(value) <= MaxFiniteNumber;
        }

        internal static object BoxJsonNumber(double value)
        {
            const double maxExactDoubleInteger = 9007199254740992d;
            if (Math.Truncate(value) == value && value >= -maxExactDoubleInteger && value <= maxExactDoubleInteger)
            {
                return (long)value;
            }
            return value;
        }

        // The progression a call names, as its parent or for a resource: by the object, or else by its id.
        private static bool TryResolveNamed(ShardPilotProgression? named, string? namedId, string invalid, out string? id, out string? error)
        {
            id = null;
            error = named?.NamingRefusal(invalid);
            if (error != null) return false;
            if (named == null && namedId == null) return true;
            if (TryNormalizeUuid(named != null ? named.Id : namedId, out id)) return true;
            error = invalid;
            return false;
        }

        internal sealed class ClientGameplayState : IGameplayLayer
        {
            // The longest numbers a sum can grow to on the wire.
            private const double LongestAmount = 1.2345678901234567e300d;
            private const double LongestBalance = -LongestAmount;

            private readonly object _lock = new object();
            private ShardPilotClient _client;
            private long _startSequence;
            private readonly List<ShardPilotProgression> _openProgressions = new List<ShardPilotProgression>();
            // Every sum that waits, oldest first, and the one of each key that still takes calls.
            private readonly List<ResourceSum> _sums = new List<ResourceSum>();
            private readonly Dictionary<ResourceKey, ResourceSum> _open = new Dictionary<ResourceKey, ResourceSum>();
            // Taken out by a flush that is still running, for the client that this state belongs to.
            private int _sending;
            private int _losses;

            internal ClientGameplayState(ShardPilotClient client)
            {
                _client = client;
            }

            internal long NextStartSequence()
            {
                lock (_lock) return ++_startSequence;
            }

            internal ShardPilotClient Client
            {
                get
                {
                    lock (_lock) return _client;
                }
            }

            /// <summary>How often a denial has emptied this state. It moves with the state from client to client.</summary>
            internal int Losses => System.Threading.Volatile.Read(ref _losses);

            /// <summary>The first half of a sign-in: from here on this state belongs to the next client. The sums, and the count of
            /// those on their way, stay with the client they were made on, whose close sends them as its player's.</summary>
            internal ClientGameplayState LeaveSumsBehind(ShardPilotClient previous, ShardPilotClient next)
            {
                var stays = new ClientGameplayState(previous);
                lock (_lock)
                {
                    _client = next;
                    stays._sums.AddRange(_sums);
                    foreach (var open in _open) stays._open[open.Key] = open.Value;
                    _sums.Clear();
                    _open.Clear();
                    stays._sending = _sending;
                    _sending = 0;
                }
                return stays;
            }

            internal void RebindOpenProgressions(ShardPilotClient next, bool samePerson)
            {
                ShardPilotProgression[] snapshot;
                lock (_lock) snapshot = _openProgressions.ToArray();
                for (var i = 0; i < snapshot.Length; i++)
                {
                    snapshot[i].RebindClient(next, samePerson);
                }
                if (ShardPilotConsent.IsDeniedState(next.CurrentConsentStateInternal)) OnConsentLost();
            }

            /// <summary>Puts the object among the open ones and then looks at the consent again: a denial that came since its
            /// start has not seen it. Returns why the object cannot be open, or null.</summary>
            internal string? Open(ShardPilotClient client, ShardPilotProgression prog, long createdEpoch)
            {
                AddOpenProgression(prog);
                if (client.CheckGameplayHandleAdmission(createdEpoch, out var refusal)) return null;
                RemoveOpenProgression(prog);
                if (refusal == "consent_denied") prog.OnConsentLost();
                return refusal;
            }

            internal void AddOpenProgression(ShardPilotProgression prog)
            {
                lock (_lock)
                {
                    _openProgressions.Remove(prog);
                    _openProgressions.Add(prog);
                }
            }

            internal void RemoveOpenProgression(ShardPilotProgression prog)
            {
                lock (_lock) _openProgressions.Remove(prog);
            }

            internal ShardPilotProgression? FindOpenProgressionById(string id)
            {
                lock (_lock)
                {
                    for (var i = _openProgressions.Count - 1; i >= 0; i--)
                    {
                        var p = _openProgressions[i];
                        if (!p.IsEnded && string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))
                        {
                            return p;
                        }
                    }
                    return null;
                }
            }

            internal ShardPilotProgression? FindNewestOpenProgression(string kind, string? name)
            {
                lock (_lock)
                {
                    ShardPilotProgression? best = null;
                    for (var i = 0; i < _openProgressions.Count; i++)
                    {
                        var p = _openProgressions[i];
                        if (p.IsEnded || !string.Equals(p.Kind, kind, StringComparison.Ordinal)) continue;
                        if (name != null && !string.Equals(p.Name, name, StringComparison.Ordinal)) continue;
                        if (best == null || p.StartSequence > best.StartSequence) best = p;
                    }
                    return best;
                }
            }

            public void OnConsentLost()
            {
                ShardPilotProgression[] snapshot;
                lock (_lock)
                {
                    System.Threading.Volatile.Write(ref _losses, _losses + 1);
                    snapshot = _openProgressions.ToArray();
                    _openProgressions.Clear();
                    _sums.Clear();
                    _open.Clear();
                }
                for (var i = 0; i < snapshot.Length; i++)
                {
                    snapshot[i].OnConsentLost();
                }
            }

            public void OnNonObjectionRetired()
            {
                ShardPilotProgression[] open;
                lock (_lock)
                {
                    open = _openProgressions.ToArray();
                    TakeLocked(sum => sum.Key.Origin != null, null);
                }
                for (var i = 0; i < open.Length; i++) open[i].OnNonObjectionRetired();
            }

            public void CountWaiting(ref GameplayWaiting waiting)
            {
                lock (_lock)
                {
                    for (var i = 0; i < _openProgressions.Count; i++) _openProgressions[i].CountWaiting(ref waiting);
                    waiting.Sums += _sums.Count + _sending;
                    for (var i = 0; i < _sums.Count; i++)
                    {
                        if (!(waiting.FirstSumMs <= _sums[i].FirstMs)) waiting.FirstSumMs = _sums[i].FirstMs;
                    }
                }
            }

            /// <summary>Adds a call to its sum. <paramref name="alone"/> says that it cannot be a sum: its event could grow past what
            /// can be sent, so it has to go out by itself.</summary>
            internal bool Add(ShardPilotClient client, in ResourceKey key, double amount, double? balanceAfter,
                in GameplayAdmission admission, out bool alone, out string? error)
            {
                alone = false;
                var nowMs = client.ReadMonotonicMs();
                for (var fits = false; ; fits = true)
                {
                    lock (_lock)
                    {
                        if (!ReferenceEquals(_client, client))
                        {
                            // A sign-in replaced the client during this call. The sum is not the next player's.
                            error = "shutdown";
                            return false;
                        }

                        if (_open.TryGetValue(key, out var open) &&
                            open.TryAdd(amount, 1, balanceAfter, admission.SessionId, admission.MadeAtUtc))
                        {
                            error = null;
                            return true;
                        }

                        if (_sums.Count + _sending >= MaxWaitingSums)
                        {
                            error = "queue_full";
                            return false;
                        }

                        if (fits)
                        {
                            var sum = new ResourceSum(key, amount, balanceAfter, admission.SessionId, admission.MadeAtUtc, nowMs);
                            _sums.Add(sum);
                            _open[key] = sum;
                            if (_sums.Count > 1)
                            {
                                error = null;
                                return true;
                            }
                            break;
                        }
                    }

                    // The call opens a sum. Its event fits whatever the sum grows to, or the call gets its own event and answer.
                    var longest = new Dictionary<string, object>(StringComparer.Ordinal);
                    PopulateResourcePayload(longest, key, LongestAmount, int.MaxValue, LongestBalance);
                    if (!client.FitsGameplayEvent(EconomyTxEventName, EconomyClientSchemaVersion, longest, admission.SessionId))
                    {
                        error = null;
                        alone = true;
                        return false;
                    }
                }

                // The first sum: the worker has to wake for it in a minute.
                client.WakeWorkerForGameplayResource();
                error = null;
                return true;
            }

            internal void FlushResourcesForProgression(string progressionId)
            {
                Send(Client, sum => string.Equals(sum.Key.ProgressionId, progressionId, StringComparison.OrdinalIgnoreCase));
            }

            public bool Flush(GameplayFlush flush)
            {
                ShardPilotClient client;
                ShardPilotProgression[] open;
                lock (_lock)
                {
                    client = _client;
                    open = _openProgressions.ToArray();
                }

                for (var i = 0; i < open.Length; i++)
                {
                    if (!open[i].TryFlushStart(flush, out var error) && (error == "queue_full" || error == "shutdown")) return false;
                }
                if (flush == GameplayFlush.All || flush == GameplayFlush.Last) return Send(client, _ => true, flush == GameplayFlush.Last);
                var dueMs = client.ReadMonotonicMs() - ShardPilotClient.GameplayWaitMs;
                return Send(client, sum => sum.FirstMs <= dueMs);
            }

            // Takes sums out and sends them, oldest first. What the queue does not take goes back, and the answer is false.
            private bool Send(ShardPilotClient client, Predicate<ResourceSum> which, bool last = false)
            {
                var sums = new List<ResourceSum>();
                lock (_lock)
                {
                    // A sign-in came before this: what is here now is the next player's.
                    if (!ReferenceEquals(_client, client)) return true;
                    TakeLocked(which, sums);
                    _sending += sums.Count;
                }

                var sent = 0;
                try
                {
                    if (sums.Count > 0) client.GameplaySumsTakenHookForTesting?.Invoke();
                    while (sent < sums.Count && !StillWaits(client, sums[sent], last)) sent++;
                }
                finally
                {
                    // Put back first: a sum that is still counted here keeps its place among the 64.
                    if (sent < sums.Count) PutBack(client, sums.GetRange(sent, sums.Count - sent));
                    NoLongerSending(client, sums.Count);
                }
                return sent == sums.Count;
            }

            private void NoLongerSending(ShardPilotClient client, int sums)
            {
                lock (_lock)
                {
                    if (ReferenceEquals(_client, client))
                    {
                        _sending -= sums;
                        return;
                    }
                }
                // A sign-in came between: the count stayed with the client.
                GetState(client).NoLongerSending(client, sums);
            }

            // Caller holds _lock.
            private void TakeLocked(Predicate<ResourceSum> which, List<ResourceSum>? taken)
            {
                _sums.RemoveAll(sum =>
                {
                    if (!which(sum)) return false;
                    if (_open.TryGetValue(sum.Key, out var open) && ReferenceEquals(open, sum)) _open.Remove(sum.Key);
                    taken?.Add(sum);
                    return true;
                });
            }

            private void PutBack(ShardPilotClient client, List<ResourceSum> sums)
            {
                sums.RemoveAll(sum => !client.IsGameplayAdmissionStillCurrent(sum.Key.Origin, sum.Key.DenialEpoch));
                lock (_lock)
                {
                    if (ReferenceEquals(_client, client))
                    {
                        for (var i = sums.Count - 1; i >= 0; i--)
                        {
                            var sum = sums[i];
                            if (!_open.TryGetValue(sum.Key, out var newer))
                            {
                                _open[sum.Key] = sum;
                            }
                            else if (sum.TryAdd(newer.Amount, newer.Count, newer.BalanceAfter, newer.SessionId, newer.LastAtUtc))
                            {
                                _sums.Remove(newer);
                                _open[sum.Key] = sum;
                            }
                            _sums.Insert(0, sum);
                        }
                        return;
                    }
                }
                // A sign-in came between: the sums stay with the client they were made on.
                GetState(client).PutBack(client, sums);
            }

            // False when the sum was sent, or can never be: what it was made under is over.
            private static bool StillWaits(ShardPilotClient client, ResourceSum sum, bool last)
            {
                var payload = new Dictionary<string, object>(StringComparer.Ordinal);
                PopulateResourcePayload(payload, sum.Key, sum.Amount, sum.Count, sum.BalanceAfter);
                var admission = new GameplayAdmission(sum.Key.Origin, sum.Key.DenialEpoch, 0, sum.SessionId,
                    sum.SessionId == null ? default : sum.LastAtUtc);
                return !client.EnqueueBufferedGameplayEvent(EconomyTxEventName, EconomyClientSchemaVersion, payload, admission,
                    out var error, last: last) && ShardPilotClient.StillWaits(error);
            }
        }

        internal readonly struct ResourceKey : IEquatable<ResourceKey>
        {
            public readonly string Direction;
            public readonly string Resource;
            public readonly string Reason;
            public readonly string? ItemType;
            public readonly string? ItemId;
            public readonly string? ProgressionId;
            public readonly object? Origin;
            public readonly long DenialEpoch;

            public ResourceKey(
                string direction,
                string resource,
                string reason,
                string? itemType,
                string? itemId,
                string? progressionId,
                object? origin,
                long denialEpoch)
            {
                Direction = direction;
                Resource = resource;
                Reason = reason;
                ItemType = itemType;
                ItemId = itemId;
                ProgressionId = progressionId;
                Origin = origin;
                DenialEpoch = denialEpoch;
            }

            public bool Equals(ResourceKey other)
            {
                return DenialEpoch == other.DenialEpoch &&
                       ReferenceEquals(Origin, other.Origin) &&
                       string.Equals(Direction, other.Direction, StringComparison.Ordinal) &&
                       string.Equals(Resource, other.Resource, StringComparison.Ordinal) &&
                       string.Equals(Reason, other.Reason, StringComparison.Ordinal) &&
                       string.Equals(ItemType, other.ItemType, StringComparison.Ordinal) &&
                       string.Equals(ItemId, other.ItemId, StringComparison.Ordinal) &&
                       string.Equals(ProgressionId, other.ProgressionId, StringComparison.OrdinalIgnoreCase);
            }

            public override bool Equals(object? obj) => obj is ResourceKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    var hash = 17;
                    hash = hash * 31 + DenialEpoch.GetHashCode();
                    hash = hash * 31 + (Origin != null ? RuntimeHelpers.GetHashCode(Origin) : 0);
                    hash = hash * 31 + StringComparer.Ordinal.GetHashCode(Direction);
                    hash = hash * 31 + StringComparer.Ordinal.GetHashCode(Resource);
                    hash = hash * 31 + StringComparer.Ordinal.GetHashCode(Reason);
                    hash = hash * 31 + (ItemType != null ? StringComparer.Ordinal.GetHashCode(ItemType) : 0);
                    hash = hash * 31 + (ItemId != null ? StringComparer.Ordinal.GetHashCode(ItemId) : 0);
                    hash = hash * 31 + (ProgressionId != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(ProgressionId) : 0);
                    return hash;
                }
            }
        }

        private sealed class ResourceSum
        {
            public readonly ResourceKey Key;
            public readonly long FirstMs;
            public double Amount;
            public int Count;
            public double? BalanceAfter;
            // The session its calls were made in, and the time of the last one. Null when no session was open: then it goes into
            // the next one.
            public string? SessionId;
            public DateTime LastAtUtc;

            public ResourceSum(in ResourceKey key, double amount, double? balanceAfter, string? sessionId, DateTime madeAtUtc, long firstMs)
            {
                Key = key;
                Amount = amount;
                Count = 1;
                BalanceAfter = balanceAfter;
                SessionId = sessionId;
                LastAtUtc = madeAtUtc;
                FirstMs = firstMs;
            }

            /// <summary>Adds what came later. False when the two stay two: they belong to different sessions, or a sum of them is
            /// more than the wire carries.</summary>
            public bool TryAdd(double amount, int count, double? balanceAfter, string? sessionId, DateTime lastAtUtc)
            {
                var sum = Amount + amount;
                if (count > int.MaxValue - Count || !IsValidFiniteNumber(sum)) return false;
                if (SessionId != null && !string.Equals(SessionId, sessionId, StringComparison.Ordinal)) return false;
                Amount = sum;
                Count += count;
                if (balanceAfter.HasValue) BalanceAfter = balanceAfter;
                SessionId = sessionId;
                if (lastAtUtc > LastAtUtc) LastAtUtc = lastAtUtc;
                return true;
            }
        }
    }
}
