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
    public enum OrgRole : ulong
    {
        None = 0,
        Military = 1UL << 0,
        Civilian = 1UL << 1,
        LawEnforcement = 1UL << 2,
        Intelligence = 1UL << 3,
        Diplomacy = 1UL << 4,
        Government = 1UL << 5,
        Corporate = 1UL << 6,
        Research = 1UL << 7,
        Charity = 1UL << 8,
        Media = 1UL << 9,
        Infrastructure = 1UL << 10,
        Finance = 1UL << 11,
        Cyber = 1UL << 12,
    }

    public struct Organization : IHasId
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public int HomeNationId { get; set; }      // fixed identity; 0 = none (international)
        public OrgRole Roles { get; set; }
        public string Subdomain { get; set; }      // narrows the roles (e.g. "foreign relations"); unused for now
        public PlayerMask KnownBy { get; set; }    // who knows this organization exists
    }

    public enum AssetKind
    {
        DataCenter, Fab, PowerPlant, Base, Port, Spaceport, Refinery, Lab, Network,
    }

    public struct Asset : IHasId
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public AssetKind Kind { get; set; }
        public int RegionId { get; set; }
        public double Lat { get; set; }
        public double Lon { get; set; }
        public float Intensity { get; set; }       // size in the asset's own units; drives map icon priority
        public PlayerMask KnownBy { get; set; }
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
            if ((roles & OrgRole.Military) != 0 && (roles & OrgRole.Civilian) != 0)
            {
                error = "Military and Civilian are mutually exclusive";
                return false;
            }
            return true;
        }
    }
}
