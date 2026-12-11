using System;
using System.Collections.Generic;

namespace RogueAI.Sim
{
    public enum OperationCategory { Kinetic, Cybernetic, Psychological }
    public enum OperationTier { Minor, Major, Strategic }

    /// <summary>
    /// Preparing: milestones being provisioned and worked. Ready: finished and
    /// waiting, which holds a slot. Executing: resolves at the next tick.
    /// </summary>
    public enum OperationState { Preparing, Ready, Executing, Resolved, Cancelled }

    /// <summary>Why a Preparing operation is not moving. Not a state: it clears by itself.</summary>
    public enum StallReason { None, Resources, Slot }

    public enum OperationOutcome { None, Succeeded, Failed }

    /// <summary>Who started it: the player directly, another organization's request, or the organization itself.</summary>
    public enum OperationOrigin { Player, Requested, SelfInitiated }

    public enum RequestStatus { Pending, Accepted, Declined, Expired, Cancelled }

    // ---- Shapes read from the operations JSON (plain public fields) ---------------

    [Serializable]
    public class ResourceCostDef
    {
        public string id;          // key in the organization's resource pool, e.g. "personnel"
        public float amount;
        public bool returns;       // true: goes back to the pool when the operation resolves (people). False: consumed (materiel).
    }

    [Serializable]
    public class MilestoneDef
    {
        public float days;
        public float hours;
        public float minutes;
        public List<ResourceCostDef> cost;

        public TimeSpan GetDuration()
            => TimeSpan.FromDays(days) + TimeSpan.FromHours(hours) + TimeSpan.FromMinutes(minutes);
    }

    [Serializable]
    public class OperationEffectDef
    {
        public string kind;        // "notify", "adjustResource", "adjustStat", or one you register
        public string id;          // meaning depends on kind (resource or stat key, or message text)
        public float amount;
    }

    [Serializable]
    public class OperationTemplateDef
    {
        public string key;                     // human-readable technical name, unique
        public string name;
        public string description;
        public string category;                // Kinetic | Cybernetic | Psychological
        public string tier;                    // Minor | Major | Strategic
        public string targetKind;              // Region | Organization | Asset
        public List<string> factions;          // optional: Red, Blue, White, Gray. Empty means anyone
        public List<MilestoneDef> milestones;  // at least one
        public float baseSuccess;              // 0..1
        public float noise;                    // how detectable it is. Used by detection later
        public bool requiresPlayer;            // true: cannot auto-execute; the player must approve
        public List<OperationEffectDef> effects;
    }

    [Serializable]
    public class OperationDatabase
    {
        public List<OperationTemplateDef> operations;
    }

    /// <summary>A validated template with its enums parsed.</summary>
    public sealed class OperationTemplate
    {
        public string Key { get; }
        public string Name { get; }
        public string Description { get; }
        public OperationCategory Category { get; }
        public OperationTier Tier { get; }
        public EntityKind TargetKind { get; }
        public IReadOnlyList<MilestoneDef> Milestones { get; }
        public IReadOnlyList<OperationEffectDef> Effects { get; }
        public float BaseSuccess { get; }
        public float Noise { get; }
        public bool RequiresPlayer { get; }
        private readonly List<Faction> _factions;      // null = anyone

        internal OperationTemplate(OperationTemplateDef d, OperationCategory category, OperationTier tier, EntityKind target,
                                   List<Faction> factions, float baseSuccess)
        {
            Key = d.key; Name = string.IsNullOrEmpty(d.name) ? d.key : d.name; Description = d.description ?? "";
            Category = category; Tier = tier; TargetKind = target;
            Milestones = d.milestones;
            Effects = d.effects ?? new List<OperationEffectDef>();
            BaseSuccess = baseSuccess; Noise = d.noise; RequiresPlayer = d.requiresPlayer;
            _factions = factions;
        }

        public bool AllowsFaction(Faction faction) => _factions == null || _factions.Contains(faction);
    }
}
