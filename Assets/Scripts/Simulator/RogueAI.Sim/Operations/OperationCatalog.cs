using System;
using System.Collections.Generic;

namespace RogueAI.Sim
{
    /// <summary>Operation templates, keyed by their string key. Lives at session.Data.Operations.Templates.</summary>
    public sealed class OperationCatalog
    {
        private readonly List<OperationTemplate> _all = new List<OperationTemplate>();
        private readonly Dictionary<string, OperationTemplate> _byKey = new Dictionary<string, OperationTemplate>(StringComparer.Ordinal);

        public IReadOnlyList<OperationTemplate> Templates => _all;

        public bool TryGet(string key, out OperationTemplate template)
        {
            if (key != null && _byKey.TryGetValue(key, out template)) return true;
            template = null;
            return false;
        }

        /// <summary>Loads templates parsed by the host. Returns a list of problems; bad entries are skipped.</summary>
        public List<string> Load(OperationDatabase database)
        {
            var problems = new List<string>();
            _all.Clear();
            _byKey.Clear();

            if (database == null || database.operations == null)
            {
                problems.Add("Operation database is empty or failed to parse.");
                return problems;
            }

            foreach (var d in database.operations)
            {
                if (d == null) { problems.Add("Null operation entry."); continue; }
                if (string.IsNullOrEmpty(d.key)) { problems.Add($"Operation \"{d.name}\" has no key."); continue; }
                if (_byKey.ContainsKey(d.key)) { problems.Add($"Duplicate operation key \"{d.key}\"."); continue; }

                if (!Enum.TryParse(d.category, true, out OperationCategory category)) { problems.Add($"{d.key}: unknown category \"{d.category}\"."); continue; }
                if (!Enum.TryParse(d.tier, true, out OperationTier tier)) { problems.Add($"{d.key}: unknown tier \"{d.tier}\"."); continue; }
                if (!Enum.TryParse(d.targetKind, true, out EntityKind target) || target == EntityKind.None) { problems.Add($"{d.key}: unknown targetKind \"{d.targetKind}\"."); continue; }
                if (d.milestones == null || d.milestones.Count == 0) { problems.Add($"{d.key}: needs at least one milestone."); continue; }

                List<Faction> factions = null;
                bool factionsOk = true;
                if (d.factions != null && d.factions.Count > 0)
                {
                    factions = new List<Faction>();
                    foreach (string f in d.factions)
                    {
                        if (Enum.TryParse(f, true, out Faction parsed)) factions.Add(parsed);
                        else { problems.Add($"{d.key}: unknown faction \"{f}\"."); factionsOk = false; }
                    }
                }
                if (!factionsOk) continue;

                float success = d.baseSuccess;
                if (success < 0f || success > 1f)
                {
                    problems.Add($"{d.key}: baseSuccess {success} is outside 0..1 and was clamped.");
                    success = Math.Max(0f, Math.Min(1f, success));
                }

                var template = new OperationTemplate(d, category, tier, target, factions, success);
                _byKey.Add(d.key, template);
                _all.Add(template);
            }
            return problems;
        }
    }
}
