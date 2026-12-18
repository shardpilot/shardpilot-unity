using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace ShardPilot
{
    // One first open per anonymous installation. The host supplies a fresh
    // decision each launch. Disk holds work, never permission to start it.
    internal sealed class ShardPilotAttributionQueue
    {
        private readonly IShardPilotKeyValueStore _store;
        private readonly string _key;
        private readonly Func<bool> _current;
        private readonly Func<IPlayReferrerConnection> _connect;
        private readonly IShardPilotHttpRequestSender _sender;
        private readonly ShardPilotConfig _config;
        private IPlayReferrerConnection _play;
        private ShardPilotHttpRequest _flight;
        private long _deadline, _next, _at;
        private int _failures;
        private string _first, _decision, _choice, _signal, _witness = "";
        private string _version = "", _build = "";
        private bool _deny, _captured, _approved, _submitted, _stopped = true;
        internal bool IsWithdrawal => _deny;

        internal ShardPilotAttributionQueue(ShardPilotConfig config, IShardPilotKeyValueStore store,
            Func<bool> current, Func<IPlayReferrerConnection> connect,
            IShardPilotHttpRequestSender sender)
        {
            _store = store;
            _current = current;
            _connect = connect;
            _sender = sender;
            _config = config;
            _key = "shardpilot.play." + Digest(ShardPilotJson.CaptureMap(new Dictionary<string, object>
            {
                ["origin"] = config.IngestUrl, ["workspace"] = config.WorkspaceKey,
                ["app"] = config.AppKey, ["environment"] = config.EnvironmentKey,
                ["actor"] = config.AnonymousId
            }));
        }

        private static string Digest(string value)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "");
        }

        private string Encode() => ShardPilotJson.CaptureMap(new Dictionary<string, object>
        {
            ["first"] = _first, ["decision"] = _decision, ["choice"] = _choice,
            ["version"] = _version, ["build"] = _build,
            ["at"] = _at, ["captured"] = _captured, ["witness"] = _witness,
            ["approved"] = _approved, ["submitted"] = _submitted,
            ["signal"] = _signal, ["next"] = _next, ["failures"] = _failures
        });

        private void Save()
        {
            var body = Encode();
            _store.Set(_key, Digest(_key + body) + body);
        }

        private bool Load(string stored)
        {
            if (stored.Length <= 64 || stored.Length > 32768) return false;
            var body = stored.Substring(64);
            if (Digest(_key + body) != stored.Substring(0, 64) ||
                !ShardPilotJsonParser.TryParseUniqueObject(body, out var fields, out _) || fields.Count != 13)
                return false;
            if (fields["version"] is not string version || fields["build"] is not string build ||
                ShardPilotAttributionWire.ReleaseLabel(version) != version ||
                ShardPilotAttributionWire.ReleaseLabel(build) != build) return false;
            (_version, _build) = (version, build);
            _submitted = (bool)fields["submitted"];
            _approved = (bool)fields["approved"];
            _captured = (bool)fields["captured"];
            _at = (long)fields["at"];
            _witness = (string)fields["witness"];
            _first = (string)fields["first"];
            _decision = (string)fields["decision"];
            _choice = (string)fields["choice"];
            _signal = (string)fields["signal"];
            _next = (long)fields["next"];
            _failures = checked((int)(long)fields["failures"]);
            return (_first == "" || Guid.TryParseExact(_first, "D", out _)) && _witness != null && _at >= 0 &&
                _next >= 0 && _failures >= 0 && _failures <= 10 && _choice != null && _signal != null;
        }

        internal bool Begin(string choice, string policy, string evidence, long now)
        {
            try
            {
                if (!_current()) return false;
                _deny = policy == null;
                string stored = _store.Get(_key);
                if (!string.IsNullOrEmpty(stored) && !Load(stored))
                {
                    if (!_deny) return false;
                    _captured = true; // A corrupt record cannot block withdrawal or permit a second read.
                }
                if (_choice == choice && !_deny && (!ShardPilotJsonParser.TryParseUniqueObject(_decision, out var prior, out _) ||
                    prior["policy_version"] as string != policy || prior["evidence_ref"] as string != evidence)) return false;
                if (_choice != choice)
                {
                    // Never replace an outstanding withdrawal with a new grant.
                    if (!_deny && _choice != null && _choice.StartsWith("deny:", StringComparison.Ordinal)
                        && _signal != "done") return false;
                    if (!_deny && string.IsNullOrEmpty(_first))
                    {
                        (_first, _at) = (Guid.NewGuid().ToString("D"), now);
                        _version = ShardPilotAttributionWire.ReleaseLabel(_config.AppVersion);
                        _build = ShardPilotAttributionWire.ReleaseLabel(_config.AppBuild);
                    }
                    _first ??= "";
                    _submitted = _approved = false;
                    _choice = choice;
                    _decision = ShardPilotAttributionWire.Choice(_config.AnonymousId, choice.Substring(choice.IndexOf(':') + 1),
                        policy, evidence, _witness);
                    _signal = "";
                    _next = _failures = 0;
                    Save();
                }
                _stopped = _signal == "done";
                // Only an acknowledgement of this very choice survives. A prior
                // choice's witness is just a precondition for the next decision.
                _approved = _approved && !_stopped && !_deny && !string.IsNullOrEmpty(_witness);
                return true;
            }
            catch { Stop(); return false; }
        }

        private void Disconnect()
        {
            var play = _play;
            _play = null;
            try { play?.Dispose(); } catch { }
        }

        internal void Stop()
        {
            _stopped = true;
            _flight = null;
            Disconnect();
        }

        private bool Live => !_stopped && _current();

        private void Retry(long now, int after = 0)
        {
            _flight = null;
            Disconnect();
            if (!Live) return;
            _failures = Math.Min(10, _failures + 1);
            int delay = Math.Min(900, 1 << _failures);
            _next = now + 1000L * Math.Max(after, delay) + new Random().Next(delay * 500);
            Save();
        }

        // Run on Unity's main thread. No timer or background task can outlive
        // the client and begin a second read after a change of purpose.
        internal bool Tick(long now)
        {
            try
            {
                if (!Live) Stop();
                else if (Expired(now)) Finish();
                else if (_flight != null) { if (now >= _deadline) Retry(now); }
                else if (now >= _next)
                {
                    if (!_approved || _signal.Length != 0) Send(now);
                    else CapturePlay(now);
                }
            }
            catch
            {
                try { Retry(now); } catch { Stop(); }
            }
            return !_stopped;
        }

        private void CapturePlay(long now)
        {
            PlayReferrer data;
            try
            {
                if (_play == null)
                {
                    _deadline = now + 10000;
                    _play = _connect();
                    return;
                }
                int? status = _play.Status;
                if (!status.HasValue && now < _deadline) return;
                if (!Live) { Stop(); return; }
                if (status == 0) data = _play.Read();
                else if (status == 2) data = PlayReferrer.NotSupported;
                else if (_failures < 2) { Retry(now); return; }
                else data = default;
            }
            catch (Exception) { data = default; } // No answer is distinct from a successful empty string.
            Disconnect();
            if (!Live) { Stop(); return; }
            _signal = ShardPilotAttributionWire.Signal(_config.AnonymousId, _first, _at, _witness, data, _version, _build);
            _captured = true;
            _failures = 0;
            Save();
        }

        private void Finish()
        {
            Stop();
            _signal = "done";
            Save();
        }

        private bool InWindow(long now) => now >= _at && now - _at < 72 * 3600000L;

        // A pending grant retry still belongs to the original install. Keep
        // withdrawals and the first submission of a new choice independent.
        private bool Expired(long now) =>
            !_deny && (_approved || _submitted || _failures > 0) && !InWindow(now);

        private void Send(long now)
        {
            bool consent = !_approved;
            var request = new ShardPilotHttpRequest
            {
                Method = "POST", Bearer = _config.PublishableKey, RefuseRedirects = true,
                Url = _config.IngestUrl.TrimEnd('/') + (consent ? "/v1/consent" : "/v1/attribution/install-signals"),
                ContentType = consent ? "application/vnd.shardpilot.purpose-decision+json" : "application/json",
                Body = consent ? _decision : _signal, Timeout = _config.HttpTimeout
            };
            _flight = request;
            _deadline = now + (long)request.Timeout.TotalMilliseconds + 1000;
            bool retryingChoice = _submitted;
            request.BeforeSend = () =>
            {
                if (_flight != request || !Live) return false;
                if (Expired(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())) return false;
                if (!consent) return true;
                if (!_submitted && !_deny)
                {
                    _submitted = true;
                    try { Save(); }
                    catch { _submitted = false; Stop(); return false; }
                }
                return Live;
            };
            _sender.Send(request, response =>
            {
                if (_flight != request || !Live) return;
                _flight = null;
                try
                {
                    long status = response == null || response.TransportError ? 0 : response.StatusCode;
                    if (status == 0 || status == 429 || status >= 500 ||
                        (consent && status >= 400 && status < 500 && ShardPilotAttributionWire.IntakeDisabled(response.Body)))
                        Retry(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), response?.RetryAfterSeconds ?? 0);
                    else if (status >= 400 && status < 500)
                    {
                        if (_deny) Stop(); // Await the same choice with repaired credentials.
                        else Finish();
                    }
                    else if (!consent && status == 202 && ShardPilotAttributionWire.Accepted(response.Body, _first)) Finish();
                    else if (consent && status == 200)
                    {
                        var witness = ShardPilotAttributionWire.Receipt(response.Body, _deny, out bool replayed);
                        if (witness == null) { Stop(); return; }
                        _witness = witness;
                        if (_deny || (replayed && !retryingChoice) || _captured) { Finish(); return; }
                        _approved = true;
                        _failures = 0;
                        Save();
                    }
                    else Stop();
                }
                catch { Stop(); }
            });
        }
    }
}
