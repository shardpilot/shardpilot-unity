using System;
#if UNITY_ANDROID && !UNITY_EDITOR
using System.Threading;
using UnityEngine;
using UnityEngine.Scripting;
#endif

namespace ShardPilot
{
    internal readonly struct PlayReferrer
    {
        internal readonly string Text;
        internal readonly long ClickSeconds, InstallSeconds;
        internal readonly bool Unsupported;
        internal static PlayReferrer NotSupported => new PlayReferrer(true);

        private PlayReferrer(bool unsupported) : this(null, 0, 0) => Unsupported = unsupported;

        internal PlayReferrer(string text, long click, long install) =>
            (Text, ClickSeconds, InstallSeconds, Unsupported) = (text, click, install, false);
    }

    internal interface IPlayReferrerConnection : IDisposable
    {
        // Null while connecting. No Play data is accessed by the listener.
        int? Status { get; }
        PlayReferrer Read();
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    // The Java callback can arrive off the Unity thread or after withdrawal.
    // Only the frame pump, after checking the current grant again, may read.
    [Preserve]
    internal sealed class ShardPilotPlayReferrer : AndroidJavaProxy, IPlayReferrerConnection
    {
        private const string Package = "com.android.installreferrer.api.";
        private AndroidJavaObject _client;
        private int _status = int.MinValue;

        internal ShardPilotPlayReferrer() : base(Package + "InstallReferrerStateListener")
        {
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            using var api = new AndroidJavaClass(Package + "InstallReferrerClient");
            using var builder = api.CallStatic<AndroidJavaObject>("newBuilder", activity);
            _client = builder.Call<AndroidJavaObject>("build");
            try { _client.Call("startConnection", this); }
            catch { Dispose(); throw; }
        }

        [Preserve]
        public void onInstallReferrerSetupFinished(int result) =>
            Interlocked.CompareExchange(ref _status, result, int.MinValue);

        [Preserve]
        public void onInstallReferrerServiceDisconnected() => Interlocked.Exchange(ref _status, -1);

        public int? Status => Volatile.Read(ref _status) is int.MinValue ? (int?)null : Volatile.Read(ref _status);

        public PlayReferrer Read()
        {
            using var info = _client.Call<AndroidJavaObject>("getInstallReferrer");
            return new PlayReferrer(info.Call<string>("getInstallReferrer"),
                info.Call<long>("getReferrerClickTimestampServerSeconds"),
                info.Call<long>("getInstallBeginTimestampServerSeconds"));
        }

        public void Dispose()
        {
            var client = _client;
            _client = null;
            if (client == null) return;
            try { client.Call("endConnection"); }
            catch (Exception) { /* A disconnected service may already be gone. */ }
            finally { client.Dispose(); }
        }
    }
#endif
}
