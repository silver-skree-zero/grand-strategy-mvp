using System.Collections.Generic;

namespace RogueAI.Sim
{
    /// <summary>
    /// Fluent filter over organizations. Each call returns a modified copy, so
    /// build a query and run it into a list you reuse:
    ///
    ///   data.QueryOrganizations().InNation(n).WithAnyRole(OrgRole.Intelligence | OrgRole.Cyber)
    ///       .KnownTo(player).Run(myList);
    ///
    /// It is a linear scan with bitmask tests, which is effectively instant for
    /// thousands of organizations. Add indexes only if profiling says so.
    /// </summary>
    public readonly struct OrgQuery
    {
        private readonly IReadOnlyTable<Organization> _table;
        private readonly OwnershipRegistry _ownership;
        private readonly int _nation;           // -1 = any
        private readonly OrgRole _any, _all, _none;
        private readonly PlayerId _knownTo;     // None = any
        private readonly PlayerId _owner;       // None = any
        private readonly bool _hasOwner;

        internal OrgQuery(IReadOnlyTable<Organization> table, OwnershipRegistry ownership)
        {
            _table = table; _ownership = ownership;
            _nation = -1; _any = OrgRole.None; _all = OrgRole.None; _none = OrgRole.None;
            _knownTo = PlayerId.None; _owner = PlayerId.None; _hasOwner = false;
        }

        private OrgQuery(OrgQuery q, int nation, OrgRole any, OrgRole all, OrgRole none,
                         PlayerId knownTo, PlayerId owner, bool hasOwner)
        {
            _table = q._table; _ownership = q._ownership;
            _nation = nation; _any = any; _all = all; _none = none;
            _knownTo = knownTo; _owner = owner; _hasOwner = hasOwner;
        }

        public OrgQuery InNation(int nationId) => new OrgQuery(this, nationId, _any, _all, _none, _knownTo, _owner, _hasOwner);
        /// <summary>At least one of these roles.</summary>
        public OrgQuery WithAnyRole(OrgRole roles) => new OrgQuery(this, _nation, _any | roles, _all, _none, _knownTo, _owner, _hasOwner);
        /// <summary>Every one of these roles.</summary>
        public OrgQuery WithAllRoles(OrgRole roles) => new OrgQuery(this, _nation, _any, _all | roles, _none, _knownTo, _owner, _hasOwner);
        /// <summary>None of these roles.</summary>
        public OrgQuery WithoutRoles(OrgRole roles) => new OrgQuery(this, _nation, _any, _all, _none | roles, _knownTo, _owner, _hasOwner);
        /// <summary>Only organizations this player knows exist.</summary>
        public OrgQuery KnownTo(PlayerId player) => new OrgQuery(this, _nation, _any, _all, _none, player, _owner, _hasOwner);
        /// <summary>Only organizations this player currently owns.</summary>
        public OrgQuery OwnedBy(PlayerId player) => new OrgQuery(this, _nation, _any, _all, _none, _knownTo, player, true);

        /// <summary>Clears and fills the list with matches. Returns the count.</summary>
        public int Run(List<Organization> results)
        {
            results.Clear();
            for (int i = 0; i < _table.Count; i++)
            {
                Organization o = _table.At(i);
                if (_nation >= 0 && o.HomeNationId != _nation) continue;
                if (_any != OrgRole.None && (o.Roles & _any) == 0) continue;
                if (_all != OrgRole.None && (o.Roles & _all) != _all) continue;
                if (_none != OrgRole.None && (o.Roles & _none) != 0) continue;
                if (_knownTo.IsValid && !o.KnownBy.Contains(_knownTo)) continue;
                if (_hasOwner && _ownership.GetOwner(EntityId.Organization(o.Id)) != _owner) continue;
                results.Add(o);
            }
            return results.Count;
        }
    }
}
