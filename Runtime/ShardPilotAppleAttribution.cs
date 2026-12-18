using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace ShardPilot
{
    public enum ShardPilotAppleCoarseValue { Low = 1, Medium = 2, High = 3 }

    public static partial class ShardPilotSdk
    {
        /// <summary>Submit one conversion update on the main thread. Returns true for
        /// native dispatch only. The OS decides whether a postback is eligible.</summary>
        public static bool UpdateAppleConversionValue(int fine, ShardPilotAppleCoarseValue coarse, bool lockWindow = false)
        {
            return ShardPilotHostLifecycle.IsMainThread &&
                _attribution?.UpdateAppleConversion(fine, coarse, lockWindow) == true;
        }
    }

    internal interface IAppleAttributionNative
    {
        string ReadToken();
        bool Update(int fine, ShardPilotAppleCoarseValue coarse, bool lockWindow);
    }

    // Owned by one approved decision. No token enters the durable queue,
    // analytics payloads, logs or public API. Only the server may redeem it.
    internal sealed class AppleAttribution
    {
        private readonly IAppleAttributionNative _native;
        private readonly bool _ownsUpdates;
        private Task<string> _capture;
        private bool _started;
        private long _startedAt;

        internal AppleAttribution(IAppleAttributionNative native, bool ownsUpdates)
        {
            _native = native;
            _ownsUpdates = ownsUpdates;
        }

        private bool Fresh(long now) => now >= _startedAt && now - _startedAt < 24 * 3600000L;

        internal void Tick(long now, Func<bool> current)
        {
            if (_started)
            {
                if (!Fresh(now)) Clear();
                return;
            }
            _started = true;
            _startedAt = now;
            // AdServices may block. The worker never touches a Unity object.
            _capture = Task.Run(() =>
            {
                try
                {
                    if (!current()) return null;
                    string token = _native.ReadToken();
                    if (string.IsNullOrWhiteSpace(token) || !current()) return null;
                    return token;
                }
                catch { return null; }
            });
        }

        internal string TakeToken(long now)
        {
            var capture = _capture;
            if (!Fresh(now)) { Clear(); return null; }
            if (capture == null || !capture.IsCompleted) return null;
            Clear();
            return capture.Result;
        }

        internal void Clear() => _capture = null;

        internal bool Update(int fine, ShardPilotAppleCoarseValue coarse, bool lockWindow)
        {
            if (!_ownsUpdates || fine < 0 || fine > 63 ||
                (coarse != ShardPilotAppleCoarseValue.Low && coarse != ShardPilotAppleCoarseValue.Medium &&
                 coarse != ShardPilotAppleCoarseValue.High)) return false;
            try { return _native.Update(fine, coarse, lockWindow); }
            catch { return false; }
        }
    }

#if UNITY_IOS && !UNITY_EDITOR
    internal sealed class AppleAttributionNative : IAppleAttributionNative
    {
        internal static readonly AppleAttributionNative Instance = new AppleAttributionNative();

        [DllImport("__Internal")]
        private static extern IntPtr ShardPilotCopyAdServicesToken();
        [DllImport("__Internal")]
        private static extern void ShardPilotFreeAdServicesToken(IntPtr token);
        [DllImport("__Internal")]
        private static extern int ShardPilotUpdateConversion(int fine, int coarse, int lockWindow);

        public string ReadToken()
        {
            var value = ShardPilotCopyAdServicesToken();
            if (value == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringAnsi(value); }
            finally { ShardPilotFreeAdServicesToken(value); }
        }

        public bool Update(int fine, ShardPilotAppleCoarseValue coarse, bool lockWindow)
            => ShardPilotUpdateConversion(fine, (int)coarse, lockWindow ? 1 : 0) == 1;
    }
#endif
}
