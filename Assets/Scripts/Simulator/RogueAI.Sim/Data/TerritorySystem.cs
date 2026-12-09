using System;
using System.Collections.Generic;

namespace RogueAI.Sim
{
    /// <summary>Extra record kept while a region is held by someone other than its owner. Id is the occupied region's id.</summary>
    public struct Occupation : IHasId
    {
        public int Id { get; set; }
        public int OccupierNationId { get; set; }
        public int WarId { get; set; }              // 0 until a war system exists
        public DateTime StartUtc { get; set; }
    }

    public enum TerritoryChangeKind { Added, Occupied, OccupationEnded, Ceded }

    /// <summary>What happened, for UI that wants the meaning (news line, animation) and not just the new state.</summary>
    public readonly struct TerritoryChange
    {
        public readonly TerritoryChangeKind Kind;
        public readonly int RegionId;
        public readonly int OldOwner, NewOwner;
        public readonly int OldController, NewController;

        public TerritoryChange(TerritoryChangeKind kind, int regionId, int oldOwner, int newOwner, int oldController, int newController)
        {
            Kind = kind; RegionId = regionId;
            OldOwner = oldOwner; NewOwner = newOwner;
            OldController = oldController; NewController = newController;
        }
    }

    /// <summary>
    /// The only code that changes who owns or controls a region (session.Territory).
    /// Events, wars, console commands and scripts all call these methods, so there
    /// is one place to log, break on, and enforce the rules.
    ///
    /// Owner = whose territory it is (Region.NationId). Controller = who holds it
    /// right now (Region.ControllerNationId). They are equal unless the region is
    /// occupied, in which case an Occupation row also exists.
    ///
    /// Writes raise the region table's Changed event, which is how the
    /// presentation layer finds out. Handlers of that event run inside whatever
    /// called us (often a tick), so they must only note the id and return.
    /// </summary>
    public sealed class TerritorySystem
    {
        private readonly GameSession _session;

        /// <summary>Optional rule hook: true if the two nations are at war. Null means occupation is not restricted. Set it when wars exist.</summary>
        public Func<int, int, bool> AreAtWar { get; set; }

        /// <summary>Optional text log. The host can point this at Debug.Log. Every change and every rejection passes through it.</summary>
        public Action<string> Log { get; set; }

        /// <summary>Raised after every successful change, with its meaning.</summary>
        public event Action<TerritoryChange> TerritoryChanged;

        internal TerritorySystem(GameSession session) { _session = session; }

        private Table<Region> Regions => _session.Data.Regions;
        private Table<Occupation> Occupations => _session.Data.Occupations;

        // ---- Queries -----------------------------------------------------------

        public bool IsOccupied(int regionId) => Occupations.Contains(regionId);

        public bool TryGetOccupation(int regionId, out Occupation occupation) => Occupations.TryGet(regionId, out occupation);

        // ---- Changes -----------------------------------------------------------

        /// <summary>Adds a region to the world with its starting owner (controller starts equal to owner). Use this from the loader instead of Regions.Add.</summary>
        public bool AddRegion(Region region, int ownerNationId)
        {
            if (Regions.Contains(region.Id)) return Reject($"AddRegion: region {region.Id} already exists");
            region.NationId = ownerNationId;
            region.ControllerNationId = ownerNationId;
            Regions.Add(region);
            Raise(new TerritoryChange(TerritoryChangeKind.Added, region.Id, 0, ownerNationId, 0, ownerNationId));
            return true;
        }

        /// <summary>The occupier takes control. The owner stays the same. Calling it again for a different occupier replaces the first.</summary>
        public bool Occupy(int regionId, int occupierNationId, int warId = 0)
        {
            if (!Regions.TryGet(regionId, out Region region)) return Reject($"Occupy: no region {regionId}");
            if (occupierNationId == 0) return Reject($"Occupy {regionId}: no occupier");
            if (occupierNationId == region.NationId) return Reject($"Occupy {regionId}: nation {occupierNationId} owns it; use EndOccupation");
            if (AreAtWar != null && !AreAtWar(occupierNationId, region.NationId))
                return Reject($"Occupy {regionId}: nations {occupierNationId} and {region.NationId} are not at war");
            if (region.ControllerNationId == occupierNationId && Occupations.Contains(regionId)) return true;   // already so

            int oldController = region.ControllerNationId;
            Occupations.Set(new Occupation
            {
                Id = regionId,
                OccupierNationId = occupierNationId,
                WarId = warId,
                StartUtc = _session.Clock.SimTimeUtc,
            });
            Regions.Modify(regionId, (ref Region r) => { r.ControllerNationId = occupierNationId; });

            Raise(new TerritoryChange(TerritoryChangeKind.Occupied, regionId, region.NationId, region.NationId, oldController, occupierNationId));
            return true;
        }

        /// <summary>The owner takes control back and the occupation record is removed.</summary>
        public bool EndOccupation(int regionId)
        {
            if (!Regions.TryGet(regionId, out Region region)) return Reject($"EndOccupation: no region {regionId}");
            if (!Occupations.Contains(regionId) && region.ControllerNationId == region.NationId) return true;   // not occupied

            int oldController = region.ControllerNationId;
            Regions.Modify(regionId, (ref Region r) => { r.ControllerNationId = r.NationId; });
            Occupations.Remove(regionId);

            Raise(new TerritoryChange(TerritoryChangeKind.OccupationEnded, regionId, region.NationId, region.NationId, oldController, region.NationId));
            return true;
        }

        /// <summary>Ownership passes to newOwner, who also takes control. Any occupation ends.</summary>
        public bool Cede(int regionId, int newOwnerNationId)
        {
            if (!Regions.TryGet(regionId, out Region region)) return Reject($"Cede: no region {regionId}");
            if (newOwnerNationId == 0) return Reject($"Cede {regionId}: no new owner");
            if (region.NationId == newOwnerNationId && region.ControllerNationId == newOwnerNationId) return true;   // already so

            Regions.Modify(regionId, (ref Region r) =>
            {
                r.NationId = newOwnerNationId;
                r.ControllerNationId = newOwnerNationId;
            });
            Occupations.Remove(regionId);

            Raise(new TerritoryChange(TerritoryChangeKind.Ceded, regionId, region.NationId, newOwnerNationId, region.ControllerNationId, newOwnerNationId));
            return true;
        }

        /// <summary>Ownership passes to whoever occupies the region (the end of a successful war, for example).</summary>
        public bool CedeToOccupier(int regionId)
        {
            if (!Occupations.TryGet(regionId, out Occupation occupation)) return Reject($"CedeToOccupier: region {regionId} is not occupied");
            return Cede(regionId, occupation.OccupierNationId);
        }

        /// <summary>Cedes many regions to one nation. Returns how many changed.</summary>
        public int Cede(IEnumerable<int> regionIds, int newOwnerNationId)
        {
            int changed = 0;
            foreach (int id in regionIds)
                if (Cede(id, newOwnerNationId)) changed++;
            return changed;
        }

        // ---- Internals -----------------------------------------------------------

        private bool Reject(string reason)
        {
            Log?.Invoke("[Territory] rejected: " + reason);
            return false;
        }

        private void Raise(TerritoryChange change)
        {
            Log?.Invoke($"[Territory] t{_session.Tick} {change.Kind} region {change.RegionId}: " +
                        $"owner {change.OldOwner}->{change.NewOwner}, controller {change.OldController}->{change.NewController}");
            TerritoryChanged?.Invoke(change);
        }
    }
}
