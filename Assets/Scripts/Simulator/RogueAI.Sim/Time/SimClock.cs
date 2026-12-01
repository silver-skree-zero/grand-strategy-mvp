using System;

namespace RogueAI.Sim
{
    /// <summary>
    /// The simulation's calendar. Time is a whole number of ticks since the
    /// start, and each tick is a fixed span of game time (TickLength).
    ///
    /// Two views of "now":
    ///   SimTimeUtc          the authoritative time. It only moves when a tick
    ///                       finishes, so logic never sees half a tick.
    ///   PresentationTimeUtc smooth time for visuals (Earth rotation, sun). It
    ///                       eases from SimTimeUtc toward the next tick while
    ///                       the world waits, and never passes it.
    /// </summary>
    public sealed class SimClock
    {
        public DateTime StartUtc { get; }
        public TimeSpan TickLength { get; }
        public long Tick { get; private set; }

        /// <summary>Progress toward the next tick, 0 up to 1. Set by SimDriver.</summary>
        public double Fraction { get; internal set; }

        public SimClock(DateTime startUtc, TimeSpan tickLength)
        {
            if (tickLength <= TimeSpan.Zero) throw new ArgumentException("Tick length must be positive");
            StartUtc = DateTime.SpecifyKind(startUtc, DateTimeKind.Utc);
            TickLength = tickLength;
        }

        public DateTime SimTimeUtc => StartUtc + TimeSpan.FromTicks(TickLength.Ticks * Tick);

        public DateTime PresentationTimeUtc
            => StartUtc + TimeSpan.FromTicks((long)(TickLength.Ticks * (Tick + Fraction)));

        /// <summary>How many whole ticks make up an interval (never less than 1).</summary>
        public int TicksFor(TimeSpan interval)
        {
            long n = (long)Math.Round((double)interval.Ticks / TickLength.Ticks);
            return n < 1 ? 1 : (int)n;
        }

        internal void Advance()
        {
            Tick++;
            Fraction = 0.0;
        }
    }
}
