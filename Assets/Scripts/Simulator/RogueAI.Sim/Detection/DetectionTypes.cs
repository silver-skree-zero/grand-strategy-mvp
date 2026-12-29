using System;
using System.Collections.Generic;

namespace RogueAI.Sim
{
    /// <summary>
    /// What a player believes. Not a fact about the world: it can be wrong, and the player is
    /// only ever told that it exists, where, what kind, who is suspected and which of their
    /// organizations report it. There is no confidence value.
    /// The player-facing UI must read only Player, Category, RegionId, Suspect and the reports;
    /// SourceTraceId is the simulation's own record of what the lead really came from.
    /// </summary>
    public struct Lead : IHasId
    {
        public int Id { get; internal set; }
        public PlayerId Player { get; internal set; }
        public OperationCategory Category { get; internal set; }
        public int RegionId { get; internal set; }
        public EntityId Suspect { get; internal set; }       // the organization it is believed to be. May be wrong, or none
        public int SourceTraceId { get; internal set; }      // 0 = a phantom: there never was anything. Sim only
        public int ReportCount { get; internal set; }        // organizations still reporting it. At 0 the lead is deleted
        public int CreatedTick { get; internal set; }
    }

    /// <summary>One organization reporting a lead. It lapses unless monitoring renews it.</summary>
    public struct LeadReport : IHasId
    {
        public int Id { get; internal set; }
        public int LeadId { get; internal set; }
        public int OrgId { get; internal set; }
        public int ExpiresTick { get; internal set; }
    }

    /// <summary>
    /// A time-limited active investigation over a region. Its chance to find something starts
    /// at Strength and falls over the window (leads going cold) to a fraction of that at the end.
    /// Opened by the "investigate" operation effect.
    /// </summary>
    public struct Investigation : IHasId
    {
        public int Id { get; internal set; }
        public PlayerId Player { get; internal set; }
        public int OrgId { get; internal set; }
        public OperationCategory Category { get; internal set; }   // sees only traces of this category
        public int RegionId { get; internal set; }
        public int StartTick { get; internal set; }
        public int EndTick { get; internal set; }
        public float Strength { get; internal set; }
    }

    /// <summary>One organization's ability to watch one region this pass.</summary>
    internal struct Watcher
    {
        public int OrgId;
        public PlayerId Player;
        public float Power;
    }

    /// <summary>How well one organization can watch a region, or 0 if it cannot. Replace it to change the rules.</summary>
    public interface IDetectionPower
    {
        float PowerOf(GameSession session, Organization org, Player owner, Region region);
    }

    /// <summary>
    /// Role decides where an organization looks: intelligence abroad, law enforcement at home
    /// (limited by the player's allocation to investigating other players), cyber anywhere.
    /// Scaled by how much of the owner's personnel is free and, faster but saturating, by compute.
    /// "Present" is a stand-in until Blue and Red have map presence: an organization is at home in
    /// regions its home nation controls and abroad everywhere else. All weights are placeholders.
    /// </summary>
    public sealed class BasicDetectionPower : IDetectionPower
    {
        public float IntelligenceForeign = 1.0f;
        public float IntelligenceDomestic = 0.3f;
        public float LawEnforcementDomestic = 1.0f;
        public float LawEnforcementForeign = 0.05f;
        public float CyberAnywhere = 0.5f;
        public float ComputeReference = 1000f;     // compute capacity that gives a mid-sized boost
        public float ComputeWeight = 0.5f;

        public float PowerOf(GameSession session, Organization org, Player owner, Region region)
        {
            bool domestic = org.HomeNationId != 0 && org.HomeNationId == region.ControllerNationId;
            float role = 0f;
            if ((org.Roles & OrgRole.Intelligence) != 0)
                role = Math.Max(role, domestic ? IntelligenceDomestic : IntelligenceForeign);
            if ((org.Roles & OrgRole.LawEnforcement) != 0)
            {
                float share = Math.Min(1f, Math.Max(0f, owner.Stats.Get(StatIds.InvestigateOthers, 0.3f)));
                role = Math.Max(role, (domestic ? LawEnforcementDomestic : LawEnforcementForeign) * share);
            }
            if ((org.Roles & OrgRole.Cyber) != 0) role = Math.Max(role, CyberAnywhere);
            if (role <= 0f) return 0f;
            return role * ResourceFactor(owner);
        }

        private float ResourceFactor(Player owner)
        {
            float availability = 1f;
            float capacity = owner.Resources.Get(StatIds.CapacityOf(StatIds.Personnel));
            if (capacity > 0f)
                availability = Math.Min(1f, Math.Max(0.2f, owner.Resources.Get(StatIds.Personnel) / capacity));

            float x = owner.Resources.Get(StatIds.CapacityOf(StatIds.Compute)) / Math.Max(1f, ComputeReference);
            float c = (float)Math.Pow(Math.Max(0f, x), 1.5);
            float computeTerm = c / (1f + c);
            return (0.5f + 0.5f * availability) * (1f + ComputeWeight * computeTerm);
        }
    }

    /// <summary>Everything about detection in the data layer: session.Data.Detection.</summary>
    public sealed class DetectionData
    {
        public Table<Lead> Leads { get; } = new Table<Lead>();
        public Table<LeadReport> Reports { get; } = new Table<LeadReport>();
        public Table<Investigation> Investigations { get; } = new Table<Investigation>();

        public IDetectionPower Power { get; set; } = new BasicDetectionPower();

        // ---- Tuning. All placeholders ----
        /// <summary>Per organization, per trace, per daily pass, at power 1 and trace strength 1. Kept very low.</summary>
        public float PassiveChance = 0.004f;
        /// <summary>The same for an active investigation, at the start of its window.</summary>
        public float ActiveChance = 0.08f;
        /// <summary>Share of an active window's strength left at its end.</summary>
        public float WindowFloor = 0.25f;
        /// <summary>Chance that something noticed becomes a lead (otherwise it only adds a ping).</summary>
        public float PassiveLeadChance = 0.03f;
        public float ActiveLeadChance = 0.7f;
        /// <summary>Chance a new lead names the wrong organization.</summary>
        public float MisattributionChance = 0.15f;
        /// <summary>Per player per day: a lead about something that is not there.</summary>
        public float FalseLeadChance = 0.002f;
        /// <summary>Added to a region's ping for each detection, times the trace's strength.</summary>
        public float PingPerDetection = 1f;
        public double PingHalfLifeDays = 10.0;
        /// <summary>How long a report lasts before monitoring has to renew it.</summary>
        public double LeadLeaseDays = 10.0;

        public const string PingFact = "ping";

        // Derived or per-pass. Rebuilt from the tables or cleared after every pass.
        internal readonly SortedSet<(int Tick, int ReportId)> ReportsDue = new SortedSet<(int, int)>();
        internal readonly List<(Organization Org, Player Owner)> Owned = new List<(Organization, Player)>();
        internal readonly Dictionary<int, List<Watcher>> Watchers = new Dictionary<int, List<Watcher>>();
        internal readonly List<int> Hits = new List<int>();
        internal int NextLeadId = 1, NextReportId = 1, NextInvestigationId = 1;

        /// <summary>A player's ping in a region right now: each detection adds to it and it fades by half every PingHalfLifeDays.</summary>
        public float PingStrength(GameSession session, Player player, int regionId)
        {
            var entity = new EntityId(EntityKind.Region, regionId);
            if (!player.Knowledge.TryGet<float>(entity, PingFact, out Known<float> known)) return 0f;
            int half = Math.Max(1, session.Clock.TicksFor(TimeSpan.FromDays(PingHalfLifeDays)));
            int elapsed = Math.Max(0, session.Tick - known.AsOfTick);
            return (float)(known.Value * Math.Pow(0.5, elapsed / (double)half));
        }
    }
}
