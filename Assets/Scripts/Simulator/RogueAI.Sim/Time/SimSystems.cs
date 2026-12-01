using System;
using System.Collections.Generic;

namespace RogueAI.Sim
{
    /// <summary>
    /// One piece of world logic that runs during a tick (economy, anxiety,
    /// investigation progress...). Systems read and write GameData directly;
    /// they are the only code that should mutate it outside command handlers.
    /// </summary>
    public interface ISimSystem
    {
        string Name { get; }
        void Run(GameSession session);
    }

    /// <summary>
    /// Runs systems on their own cadence, given as game time ("daily",
    /// "weekly"), not as a tick count. Changing the tick length later keeps
    /// every system running at the same game-time rate.
    /// </summary>
    public sealed class SystemScheduler
    {
        private sealed class Entry
        {
            public ISimSystem System;
            public int EveryTicks;
        }

        private sealed class DelegateSystem : ISimSystem
        {
            private readonly Action<GameSession> _run;
            public string Name { get; }
            public DelegateSystem(string name, Action<GameSession> run) { Name = name; _run = run; }
            public void Run(GameSession session) => _run(session);
        }

        private readonly SimClock _clock;
        private readonly List<Entry> _entries = new List<Entry>();

        /// <summary>(system name, exception). A failing system is reported and the tick carries on.</summary>
        public event Action<string, Exception> SystemFailed;

        internal SystemScheduler(SimClock clock) { _clock = clock; }

        /// <summary>Adds a system. interval = default (zero) runs it every tick.</summary>
        public void Add(ISimSystem system, TimeSpan interval = default)
        {
            int every = interval <= TimeSpan.Zero ? 1 : _clock.TicksFor(interval);
            _entries.Add(new Entry { System = system, EveryTicks = every });
        }

        public void Add(string name, TimeSpan interval, Action<GameSession> run) => Add(new DelegateSystem(name, run), interval);

        internal void Run(GameSession session, long tick)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                if (tick % e.EveryTicks != 0) continue;
                try { e.System.Run(session); }
                catch (Exception ex) { SystemFailed?.Invoke(e.System.Name, ex); }
            }
        }
    }
}
