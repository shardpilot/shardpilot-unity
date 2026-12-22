using System;
using System.Diagnostics;

namespace ShardPilot
{
    /// <summary>
    /// The device clock for waits and for the ages of events. It never goes
    /// back while the game runs: when the player or the network sets the device
    /// clock back, it goes on from its last value by the elapsed time, until the
    /// device clock is ahead of it again. So a wait of two seconds does not
    /// become a day, and no event looks taken tomorrow or a week ago.
    /// Never a timestamp on the wire: those keep the device clock.
    /// </summary>
    internal sealed class ShardPilotWaitClock
    {
        private static readonly ShardPilotWaitClock Shared =
            new ShardPilotWaitClock(() => DateTime.UtcNow, Stopwatch.GetTimestamp);

        private readonly object _gate = new object();
        private readonly Func<DateTime> _device;
        private readonly Func<long> _elapsed;
        private DateTime _last;
        private long _lastElapsed;

        internal ShardPilotWaitClock(Func<DateTime> device, Func<long> elapsed)
        {
            _device = device;
            _elapsed = elapsed;
        }

        internal static DateTime UtcNow => Shared.Read();

        internal DateTime Read()
        {
            lock (_gate)
            {
                var device = _device();
                var elapsed = _elapsed();
                var now = _last + TimeSpan.FromSeconds(Math.Max(0, elapsed - _lastElapsed) / (double)Stopwatch.Frequency);
                if (now < device) now = device;
                _last = now;
                _lastElapsed = elapsed;
                return now;
            }
        }
    }

    /// <summary>
    /// The server's clock, learned from the Date of its replies. A time a server
    /// names (a token's end, Retry-After as a date, the end of a holdout) is
    /// judged by it: the device may be minutes, days or years off. Before the
    /// first reply it is the device clock.
    /// </summary>
    internal static class ShardPilotServerClock
    {
        private static readonly object Gate = new object();
        private static TimeSpan _offset;

        internal static DateTime UtcNow => At(ShardPilotWaitClock.UtcNow);

        /// <summary>A device time on the server's clock.</summary>
        internal static DateTime At(DateTime deviceUtc)
        {
            lock (Gate) return deviceUtc + _offset;
        }

        internal static void Learn(string dateHeader)
        {
            DateTime served;
            if (!ShardPilotUnityWebRequestTransport.TryParseHttpDate(dateHeader, UtcNow, out served)) return;
            lock (Gate) _offset = served - ShardPilotWaitClock.UtcNow;
        }

        internal static void ForgetForTesting()
        {
            lock (Gate) _offset = TimeSpan.Zero;
        }
    }
}
