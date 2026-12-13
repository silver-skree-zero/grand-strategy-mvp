using System;
using System.Collections.Generic;

namespace RogueAI.Sim
{
    /// <summary>
    /// A character an organization can be given: how often it looks for work, how much it takes on, what it
    /// wants to do, and when it asks. Every piece is optional; a piece left null falls back to the global
    /// one on session.Data.Delegation. Organizations name theirs in Organization.Behavior.
    ///
    /// Numbers (cadence, limits) can come from data (BehaviorDef). The heuristic and policy are code, so
    /// attach them where the behavior is registered:  catalog.Get("spooks").Heuristic = new MyHeuristic();
    /// </summary>
    public sealed class OrgBehavior
    {
        public string Key { get; }
        public string Name { get; }
        public IReviewCadence Cadence { get; set; }
        public IDelegationLimits Limits { get; set; }
        public IDelegationHeuristic Heuristic { get; set; }
        public IDelegationPolicy Policy { get; set; }

        public OrgBehavior(string key, string name = null) { Key = key; Name = string.IsNullOrEmpty(name) ? key : name; }
    }

    /// <summary>The numbers a behavior can set from a data file. Anything left out inherits the global value.</summary>
    [Serializable]
    public class BehaviorDef
    {
        public string key;
        public string name;
        public double? reviewMeanDays;
        public int? maxActiveOperations;
        public int? maxOpenProposals;
    }

    [Serializable]
    public class BehaviorDatabase
    {
        public List<BehaviorDef> behaviors;
    }

    /// <summary>All behaviors, by key. Lives at session.Data.Delegation.Behaviors.</summary>
    public sealed class BehaviorCatalog
    {
        private readonly Dictionary<string, OrgBehavior> _byKey = new Dictionary<string, OrgBehavior>(StringComparer.OrdinalIgnoreCase);

        public IEnumerable<OrgBehavior> All => _byKey.Values;
        public bool TryGet(string key, out OrgBehavior behavior) { behavior = null; return !string.IsNullOrEmpty(key) && _byKey.TryGetValue(key, out behavior); }
        public OrgBehavior Get(string key) => TryGet(key, out OrgBehavior b) ? b : null;

        /// <summary>Adds or replaces a behavior.</summary>
        public void Register(OrgBehavior behavior) => _byKey[behavior.Key] = behavior;

        /// <summary>Builds behaviors from data. Returns the problems found; good rows still load.</summary>
        public List<string> Load(BehaviorDatabase database)
        {
            var problems = new List<string>();
            if (database?.behaviors == null) return problems;
            foreach (BehaviorDef d in database.behaviors)
            {
                if (d == null || string.IsNullOrEmpty(d.key)) { problems.Add("A behavior has no key"); continue; }
                if (d.reviewMeanDays.HasValue && d.reviewMeanDays.Value <= 0) { problems.Add(d.key + ": reviewMeanDays must be above 0"); continue; }

                // Keep code attached earlier (heuristic, policy) when a behavior is reloaded.
                OrgBehavior behavior = Get(d.key) ?? new OrgBehavior(d.key, d.name);
                behavior.Cadence = d.reviewMeanDays.HasValue ? new ParametricCadence(d.reviewMeanDays.Value) : null;
                behavior.Limits = (d.maxActiveOperations.HasValue || d.maxOpenProposals.HasValue)
                    ? new ParametricLimits(d.maxActiveOperations, d.maxOpenProposals) : null;
                Register(behavior);
            }
            return problems;
        }
    }

    /// <summary>Like the default cadence, with this behavior's own mean.</summary>
    public sealed class ParametricCadence : IReviewCadence
    {
        private readonly double _meanDays;
        public ParametricCadence(double meanDays) { _meanDays = meanDays; }

        public int TicksUntilNextReview(GameSession session, Organization org, DelegationSetting setting)
        {
            double days = _meanDays * (0.5 + session.Random.NextDouble());
            return Math.Max(1, session.Clock.TicksFor(TimeSpan.FromDays(days)));
        }
    }

    /// <summary>This behavior's caps; whichever it leaves unset comes from the global setting.</summary>
    public sealed class ParametricLimits : IDelegationLimits
    {
        private readonly int? _active, _proposals;
        public ParametricLimits(int? active, int? proposals) { _active = active; _proposals = proposals; }

        public int MaxActiveOperations(GameSession session, Organization org) => _active ?? session.Data.Delegation.MaxActiveOperationsPerOrg;
        public int MaxOpenProposals(GameSession session, Organization org) => _proposals ?? session.Data.Delegation.MaxPendingProposalsPerOrg;
    }
}
