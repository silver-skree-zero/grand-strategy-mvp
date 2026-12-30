using System;

namespace RogueAI.Sim
{
    // Records are structs with plain properties. Keep them to identity and
    // numbers; behavior belongs in systems. Who OWNS or CONTROLS an entity
    // lives in OwnershipRegistry, not here. Who KNOWS it exists is KnownBy.

    public struct Nation : IHasId
    {
        public int Id { get; set; }            // country id from the map data
        public string Iso3 { get; set; }
        public string Name { get; set; }
        public PlayerId Governor { get; set; } // the player that runs it, or None
    }

    /// <summary>
    /// Placeholder. Replace with your existing region struct: it only needs to
    /// implement IHasId and live in this assembly.
    /// </summary>
    public struct Region : IHasId
    {
        public int Id { get; set; }            // state id from the ID map
        public string Name { get; set; }
        public int NationId { get; internal set; }
        public int ControllerNationId { get; internal set; }
        public long Population { get; set; }
        public float Production { get; set; }
        public float Compute { get; set; }
        public float Infrastructure { get; set; }
    }

    /// <summary>Broad character tags. Not exclusive except Military vs Civilian. Up to 64 values.</summary>
    [Flags]
    public enum OrgRole : uint
    {
        None = 0,
        Military = 1U << 0,
        Civilian = 1U << 1,
        LawEnforcement = 1U << 2,
        Intelligence = 1U << 3,
        Diplomacy = 1U << 4,
        Government = 1U << 5,
        Corporate = 1U << 6,
        Research = 1U << 7,
        Charity = 1U << 8,
        Media = 1U << 9,
        Infrastructure = 1U << 10,
        Finance = 1U << 11,
        Cyber = 1U << 12,
        Criminal = 1U << 13,
        Militant = 1U << 14,
        Manufacturing = 1U << 15,
        Services = 1U << 16,
        Religious = 1U << 17
    }

    public struct Organization : IHasId
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public int HomeNationId { get; set; }      // fixed identity; 0 = none (international)
        public OrgRole Roles { get; set; }
        public string Subdomain { get; set; }      // narrows the roles (e.g. "foreign relations"); unused for now
        public PlayerMask KnownBy { get; set; }    // who knows this organization exists
        public string Behavior { get; set; }
        public bool IsGovernment => (Roles & OrgRole.Government) != 0;
    }

    public enum AssetKind
    {
        DataCenter, Fab, PowerPlant, Base, Port, Spaceport, Refinery, Lab, Network, City, Capital,
    }

    /// <summary>
    /// A strategic asset (data center, fab, base...). Rows are created, changed and
    /// removed only through session.Assets, so there is one place to log and enforce
    /// rules. Ownership is by nation id (OwnerNationId), like regions, because there
    /// are far more nations than players; the player who runs a nation is that
    /// nation's Governor. It is not stored in session.Ownership.
    /// </summary>
    public struct Asset : IHasId
    {
        public int Id { get; internal set; }
        public string Key { get; internal set; }       // stable text id from the seed data ("asset_tsmc_hsinchu"); map icons are matched on it
        public string Name { get; internal set; }
        public AssetKind Kind { get; internal set; }
        public int NationId { get; internal set; }     // country it sits in; 0 = none
        public int RegionId { get; internal set; }     // state it sits in; 0 = not resolved yet
        public int OwnerNationId { get; internal set; }// nation that owns it; 0 = nobody (international or unclaimed). Changed only by session.Assets
        public double Lat { get; internal set; }
        public double Lon { get; internal set; }
        public float Intensity { get; internal set; }  // size in the asset's own units. For now the map icon priority (0..100) reads it directly
        public string Detail { get; internal set; }    // description for the info panel
        public int Pop { get; internal set; }
        public PlayerMask KnownBy { get; internal set; }
    }

    public static class OrgRoles
    {
        /// <summary>Parses role names from data ("intelligence", "Cyber"). Returns false with an error message on a bad name or a Military + Civilian mix.</summary>
        public static bool TryParse(System.Collections.Generic.IEnumerable<string> names, out OrgRole roles, out string error)
        {
            roles = OrgRole.None; error = null;
            if (names == null) return true;
            foreach (string name in names)
            {
                if (!Enum.TryParse(name, true, out OrgRole r) || r == OrgRole.None)
                {
                    error = "Unknown role '" + name + "'";
                    return false;
                }
                roles |= r;
            }
            return true;
        }
    }
}
