using System;
using System.Diagnostics;

namespace RogueAI.Sim
{
    /// <summary>
    /// Turns real frame time into whole simulation ticks. Call Update once per
    /// frame from the host (Unity's Update). Nothing else should call
    /// GameSession.Advance.
    ///
    ///   frame -> queued commands run -> ticks owed this frame run, each to
    ///   completion -> clock fraction set for smooth visuals -> next frame
    ///
    /// Time only moves when a tick finishes, so the world never advances while
    /// the simulation is still working. If ticks cost more than the per-frame
    /// budget, the driver stops early and the game runs slower than the chosen
    /// speed (IsLagging) rather than freezing or spiraling.
    /// </summary>
    public sealed class SimDriver
    {
        private readonly GameSession _session;
        private readonly Stopwatch _watch = new Stopwatch();
        private double _owed;       // fractional ticks owed

        /// <summary>Ticks per real second. 0 pauses.</summary>
        public double TicksPerSecond { get; set; }

        /// <summary>Most real milliseconds one frame may spend running ticks (always at least one tick runs when due).</summary>
        public double MaxTickMsPerFrame { get; set; } = 10.0;

        /// <summary>Ticks of backlog kept when lagging. The rest is dropped so the game slows instead of spiraling.</summary>
        public double MaxBacklogTicks { get; set; } = 2.0;

        public bool IsLagging { get; private set; }
        public int LastFrameTicks { get; private set; }
        public double LastFrameTickMs { get; private set; }

        public SimDriver(GameSession session) { _session = session; }

        private bool _stopRequested;
        public void RequestStop() { _stopRequested = true; }

        /// <summary>Runs queued commands (even when paused), then any ticks due. Returns the number of ticks run.</summary>
        public int Update(double realDeltaSeconds)
        {
            _session.ProcessCommands();

            LastFrameTicks = 0;
            LastFrameTickMs = 0.0;

            if (TicksPerSecond <= 0.0 || realDeltaSeconds <= 0.0)
            {
                IsLagging = false;      // paused: time and its fraction hold still
                return 0;
            }

            _owed += realDeltaSeconds * TicksPerSecond;

            _watch.Restart();
            int ran = 0;
            while (_owed >= 1.0)
            {
                _session.Advance();
                _owed -= 1.0;
                ran++;
                if (_owed >= 1.0 && _watch.Elapsed.TotalMilliseconds >= MaxTickMsPerFrame) break;
            }
            if (_stopRequested) { _stopRequested = false; _owed = 0.0; }

            IsLagging = _owed >= 1.0;
            if (IsLagging) _owed = Math.Min(_owed, Math.Max(MaxBacklogTicks, 1.0));

            // Visuals ease toward the next tick but never past it.
            _session.Clock.Fraction = Math.Min(_owed, 1.0);

            LastFrameTicks = ran;
            LastFrameTickMs = _watch.Elapsed.TotalMilliseconds;
            return ran;
        }

        /// <summary>Forget any owed time, e.g. after a load or a long hitch.</summary>
        public void ResetOwedTime() { _owed = 0.0; _session.Clock.Fraction = 0.0; }
    }
}
