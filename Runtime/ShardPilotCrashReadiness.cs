using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ShardPilot
{
    public sealed partial class ShardPilotClient
    {
        private readonly object _readinessWrites = new object();
        private string _readinessKey;
        private string _readinessScope;
        private string _readiness;
        private long _readinessTicks;
        private long _checkEpoch = -1;

        private static string ReadinessDigest(string value)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "").ToLowerInvariant();
        }

        private void LoadCrashReadiness()
        {
            if (string.IsNullOrEmpty(_config.CrashKey) || _settingsStore == null) return;
            try
            {
                var app = string.Join("\n", _config.WorkspaceKey, _config.AppKey, _config.EnvironmentKey);
                _readinessKey = "shardpilot.crash.ready." + ReadinessDigest(app);
                _readinessScope = ReadinessDigest(string.Join("\n", _crashEndpoint,
                    ReadinessDigest(_config.CrashKey).Substring(0, 8), _config.AppVersion));
                var parts = _settingsStore.Get(_readinessKey)?.Split('|');
                if (parts == null || parts.Length != 3 || parts[0] != _readinessScope ||
                    (parts[2] != "on" && parts[2] != "failed")) return;
                if (long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out _readinessTicks))
                    _readiness = parts[2];
            }
            catch { /* An unavailable cache leaves the result unknown. */ }
        }

        private void StampCrashReadinessLocked(ShardPilotEvent ev)
        {
            if (string.IsNullOrEmpty(_config.CrashKey) || !CrashCollectionAllowedLocked)
            {
                ev.Props["crash_reporting"] = "off";
                return;
            }
            if (_readiness != null)
            {
                var age = _utcNow().Ticks - _readinessTicks;
                if (age >= 0 && age < 7 * TimeSpan.TicksPerDay)
                {
                    ev.Props["crash_reporting"] = _readiness;
                    return;
                }
                _readiness = null;
                _checkEpoch = -1;
            }
            ev.Props.Remove("crash_reporting");
        }

        private bool CheckStillAllowed(long epoch)
        {
            lock (_gate) return !_closed && !_closeRequested && _readiness == null &&
                epoch == _crashDisableEpoch && CrashCollectionAllowedLocked;
        }

        private void CheckCrashReadiness()
        {
            // Never wait behind a crash upload. The sender queues the GET on the host.
            if (_httpSender == null || string.IsNullOrEmpty(_config.CrashKey) ||
                !Monitor.TryEnter(_crashDispatchGate)) return;
            try
            {
                long epoch;
                lock (_gate)
                {
                    epoch = _crashDisableEpoch;
                    if (_checkEpoch == epoch || !CheckStillAllowed(epoch)) return;
                    _checkEpoch = epoch;
                }
                var request = new ShardPilotHttpRequest
                {
                    Method = "GET",
                    Url = _config.CrashUrl.TrimEnd('/') + "/api/v1/crashes/ready?app_key=" +
                        Uri.EscapeDataString(_config.AppKey),
                    Bearer = _config.CrashKey,
                    Timeout = _config.HttpTimeout,
                    RefuseRedirects = true,
                    BeforeSend = () => CheckStillAllowed(epoch)
                };
                _httpSender.Send(request, response => ObserveCrashReadiness(response, epoch, true));
            }
            catch { /* An unavailable sender must not change the accepted session. */ }
            finally { Monitor.Exit(_crashDispatchGate); }
        }

        private void ObserveCrashReadiness(ShardPilotHttpResponse response, long epoch, bool probe = false)
        {
            if (response == null || response.TransportError) return;
            var status = response.StatusCode;
            string verdict;
            if (status == 204 || (!probe && status >= 200 && status < 300)) verdict = "on";
            else if (status == 401 || status == 403 || status == 404 || (probe && status == 400))
                verdict = "failed";
            else return;

            lock (_readinessWrites)
            {
                long ticks;
                lock (_gate)
                {
                    if (_closed || epoch != _crashDisableEpoch || !CrashCollectionAllowedLocked ||
                        (probe && _readiness != null)) return;
                    _readiness = verdict;
                    ticks = _readinessTicks = _utcNow().Ticks;
                }
                if (_readinessScope == null) return;
                var record = _readinessScope + "|" + ticks.ToString(CultureInfo.InvariantCulture) + "|" + verdict;
                try { _settingsStore.Set(_readinessKey, record); }
                catch { /* The result is still usable in this process. */ }
            }
        }
    }
}
