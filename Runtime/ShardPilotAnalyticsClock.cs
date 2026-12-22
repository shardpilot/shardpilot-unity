using System;
using System.Threading;

namespace ShardPilot
{
    /// <summary>Local delivery age; never serialized into a wire envelope.</summary>
    internal sealed class ShardPilotAnalyticsClock
    {
        internal const long IntakeRetentionMs = 7L * 24 * 60 * 60 * 1000;

        private sealed class ReportingState { internal int Expired; }
        private readonly ReportingState _reporting;
        internal readonly long IntakeMs;

        internal ShardPilotAnalyticsClock(long intakeMs)
            : this(intakeMs, new ReportingState()) { }

        private ShardPilotAnalyticsClock(long intakeMs, ReportingState reporting)
        {
            IntakeMs = intakeMs;
            _reporting = reporting;
        }

        // The device clock was set back since the event was taken: its age starts again.
        internal ShardPilotAnalyticsClock NotAfter(long now)
        {
            return IntakeMs <= now ? this : new ShardPilotAnalyticsClock(now, _reporting);
        }

        // Only the age of the event counts. A try without an answer sets no
        // limit: the event is repeated under its id, and counts once by it.
        internal bool IsExpired(long now)
        {
            return Volatile.Read(ref _reporting.Expired) != 0 ||
                IntakeMs <= 0 || IntakeMs > now || now - IntakeMs >= IntakeRetentionMs;
        }

        // A rejected provisional record may already have a restored in-memory
        // copy. Retire their shared state without counting a new age expiry.
        internal void MarkSettled()
        {
            Interlocked.Exchange(ref _reporting.Expired, 1);
        }

        internal bool MarkExpired()
        {
            return Interlocked.Exchange(ref _reporting.Expired, 1) == 0;
        }

        internal static long UnixMs(DateTime utc)
        {
            return new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        }
    }
}
