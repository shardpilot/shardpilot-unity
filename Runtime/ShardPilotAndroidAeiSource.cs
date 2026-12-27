#if UNITY_ANDROID
using System;
using System.Collections.Generic;
using UnityEngine;

namespace ShardPilot
{
    internal sealed class ShardPilotAndroidAeiSource : IShardPilotAeiSource
    {
        // Keep a single Java reference for the pass. The reporter owns the snapshot.
        private sealed class Snapshot : List<ShardPilotAeiExitRecord>, IDisposable
        {
            private readonly AndroidJavaObject _history;
            internal Snapshot(AndroidJavaObject history) { _history = history; }
            public void Dispose() { _history.Dispose(); }
        }

        internal static void Mark(string scope)
        {
            try
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                using var manager = activity.Call<AndroidJavaObject>("getSystemService", "activity");
                using var api = new AndroidJavaClass("com.shardpilot.unity.ShardPilotExitHistory");
                api.CallStatic<bool>("mark", manager, scope);
            }
            catch (Exception) { } // Android may throttle updates. An unmarked process is ineligible.
        }

        public List<ShardPilotAeiExitRecord> ReadExitRecords()
        {
            AndroidJavaObject history = null;
            try
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                if (activity == null) return new List<ShardPilotAeiExitRecord>();
                using var api = new AndroidJavaClass("com.shardpilot.unity.ShardPilotExitHistory");
                history = api.CallStatic<AndroidJavaObject>("open", activity);
                if (history == null) return new List<ShardPilotAeiExitRecord>();

                var ids = history.Call<long[]>("identities");
                if (ids == null || ids.Length % 4 != 0) return new List<ShardPilotAeiExitRecord>();
                var records = new Snapshot(history);
                for (var offset = 0; offset < ids.Length; offset += 4)
                    records.Add(Record(history, offset / 4, ids, offset));
                history = null;
                return records;
            }
            catch (Exception)
            {
                return new List<ShardPilotAeiExitRecord>();
            }
            finally { history?.Dispose(); }
        }

        private static ShardPilotAeiExitRecord Record(AndroidJavaObject history, int index, long[] ids, int offset)
        {
            var record = new ShardPilotAeiExitRecord
            {
                TimestampMs = ids[offset],
                Reason = checked((int)ids[offset + 1]),
                Pid = checked((int)ids[offset + 2]),
                DefiningUid = checked((int)ids[offset + 3]),
                SummaryAllowed = scope => history.Call<bool>("marked", index, scope),
                DescriptionReader = () => history.Call<string>("description", index),
                TraceTextReader = limit => history.Call<string>("trace", index, limit)
            };
            if (record.Reason == ShardPilotAeiReasons.ReasonCrashNative)
                record.TraceBytesReader = limit => ReadTombstone(history, index, limit);
            return record;
        }

        private static ShardPilotAeiTombstoneRead ReadTombstone(AndroidJavaObject history, int index, int limit)
        {
            var bytes = history.Call<byte[]>("tombstone", index, limit);
            if (bytes == null) return null;
            return bytes.Length == 0
                ? new ShardPilotAeiTombstoneRead { OverCap = true }
                : new ShardPilotAeiTombstoneRead { Bytes = bytes };
        }
    }
}
#endif
