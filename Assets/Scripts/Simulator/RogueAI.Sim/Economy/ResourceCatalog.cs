using System;
using System.Collections.Generic;

namespace RogueAI.Sim
{
    /// <summary>Whose pool a resource lives in. Player: the player's own (Player.Resources). Nation: the national stockpile of the executing organization's home nation.</summary>
    public enum ResourceScope { Player, Nation }

    /// <summary>
    /// Stock: a pile that fills over time and is spent (money, equipment).
    /// Capacity: a size that follows the economy and is only ever committed, never spent. Whatever an
    /// operation takes is handed back when it ends, whether or not the template says so (compute, personnel).
    /// </summary>
    public enum ResourceKind { Stock, Capacity }

    /// <summary>What a resource's income is measured against, summed over the regions a nation controls.</summary>
    public enum AccrualBasis { Flat, Population, Productivity, Compute }

    // ---- Shape read from the JSON (plain public fields) --------------------------------

    [Serializable]
    public class ResourceDef
    {
        public string id;
        public string name;
        public string scope;           // Player | Nation
        public string kind;            // Stock | Capacity
        public string per;             // Flat | Population | Productivity | Compute
        public double rate;            // units per unit of the basis. Per day for a Stock; the capacity itself for a Capacity
        public double flat;            // added on top, per holder
        public double capDays;         // Stock only: stops filling at this many days of income (0 = no limit)
        public double startDays;       // Stock only: a new holder begins with this many days of income
    }

    [Serializable]
    public class ResourceDatabase
    {
        public List<ResourceDef> resources;
    }

    /// <summary>A validated resource definition.</summary>
    public sealed class Resource
    {
        public string Id { get; }
        public string Name { get; }
        public ResourceScope Scope { get; }
        public ResourceKind Kind { get; }
        public AccrualBasis Basis { get; }
        public double Rate { get; }
        public double Flat { get; }
        public double CapDays { get; }
        public double StartDays { get; }

        internal Resource(ResourceDef d, ResourceScope scope, ResourceKind kind, AccrualBasis basis)
        {
            Id = d.id; Name = string.IsNullOrEmpty(d.name) ? d.id : d.name;
            Scope = scope; Kind = kind; Basis = basis;
            Rate = d.rate; Flat = d.flat; CapDays = d.capDays; StartDays = d.startDays;
        }

        /// <summary>Where a Capacity's size is kept, next to its available amount (in the same stat block).</summary>
        public string CapacityKey => StatIds.CapacityOf(Id);
    }

    /// <summary>The kinds of resource in the game. Lives at session.Data.Economy.Resources.</summary>
    public sealed class ResourceCatalog
    {
        private readonly List<Resource> _all = new List<Resource>();
        private readonly Dictionary<string, Resource> _byId = new Dictionary<string, Resource>(StringComparer.Ordinal);

        public IReadOnlyList<Resource> All => _all;
        public int Count => _all.Count;
        public bool TryGet(string id, out Resource resource) { resource = null; return id != null && _byId.TryGetValue(id, out resource); }
        public string NameOf(string id) => TryGet(id, out Resource r) ? r.Name : id;

        /// <summary>Replaces the catalog. Returns the problems found; good rows still load.</summary>
        public List<string> Load(ResourceDatabase database)
        {
            var problems = new List<string>();
            _all.Clear(); _byId.Clear();
            if (database?.resources == null) return problems;

            foreach (ResourceDef d in database.resources)
            {
                if (d == null || string.IsNullOrEmpty(d.id)) { problems.Add("A resource has no id"); continue; }
                if (_byId.ContainsKey(d.id)) { problems.Add(d.id + ": duplicate id"); continue; }
                if (!Enum.TryParse(d.scope, true, out ResourceScope scope)) { problems.Add(d.id + ": scope must be Player or Nation"); continue; }
                if (!Enum.TryParse(d.kind ?? "Stock", true, out ResourceKind kind)) { problems.Add(d.id + ": kind must be Stock or Capacity"); continue; }
                if (!Enum.TryParse(d.per ?? "Flat", true, out AccrualBasis basis)) { problems.Add(d.id + ": per must be Flat, Population, Productivity or Compute"); continue; }

                var resource = new Resource(d, scope, kind, basis);
                _all.Add(resource);
                _byId[d.id] = resource;
            }

            // The ids the rest of the game refers to by constant must exist, or the HUD and stockpiles read zeros.
            foreach (string wellKnown in new[] { StatIds.Money, StatIds.Compute, StatIds.Equipment, StatIds.Personnel })
                if (!_byId.ContainsKey(wellKnown)) problems.Add("No resource '" + wellKnown + "' (StatIds." + char.ToUpperInvariant(wellKnown[0]) + wellKnown.Substring(1) + ")");
            return problems;
        }
    }
}
