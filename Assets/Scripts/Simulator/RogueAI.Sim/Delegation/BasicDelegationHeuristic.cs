namespace RogueAI.Sim
{
    /// <summary>
    /// Stand-in judgement: pick a random operation that suits the organization's roles, then a random
    /// plausible target. "Suits" is by category (Military -> Kinetic, Intelligence and Cyber -> Cybernetic
    /// and Psychological...). No sense yet of what is actually going on in the world: that is what
    /// replacing this class is for. Strategic operations are never suggested, and it always does the work
    /// itself (ExecutorOrgId stays 0).
    /// </summary>
    public sealed class BasicDelegationHeuristic : IDelegationHeuristic
    {
        public bool TryPropose(GameSession session, Organization org, Player owner, DelegationSetting setting, out ProposedOperation proposal)
        {
            proposal = default;
            int mask = CategoryMask(org.Roles);
            if (mask == 0) return false;

            var rng = session.Random;
            var all = session.Data.Operations.Templates.Templates;
            int seen = 0;
            OperationTemplate pick = null;
            for (int i = 0; i < all.Count; i++)
            {
                OperationTemplate t = all[i];
                if (t.Tier == OperationTier.Strategic) continue;
                if ((mask & (1 << (int)t.Category)) == 0) continue;
                if (!t.AllowsFaction(owner.Faction)) continue;
                seen++;
                if (rng.Next(seen) == 0) pick = t;            // uniform pick without building a list
            }
            if (pick == null) return false;

            EntityId target = PickTarget(session, org, owner, pick.TargetKind);
            if (!target.IsValid) return false;

            proposal = new ProposedOperation
            {
                Template = pick, Target = target, ExecutorOrgId = 0,
                Reason = org.Name + " sees an opening for " + pick.Name + ".",
            };
            return true;
        }

        private static int CategoryMask(OrgRole roles)
        {
            int mask = 0;
            if ((roles & OrgRole.Military) != 0) mask |= 1 << (int)OperationCategory.Kinetic;
            if ((roles & OrgRole.LawEnforcement) != 0) mask |= (1 << (int)OperationCategory.Kinetic) | (1 << (int)OperationCategory.Cybernetic);
            if ((roles & (OrgRole.Intelligence | OrgRole.Cyber)) != 0) mask |= (1 << (int)OperationCategory.Cybernetic) | (1 << (int)OperationCategory.Psychological);
            if ((roles & (OrgRole.Media | OrgRole.Diplomacy | OrgRole.Government)) != 0) mask |= 1 << (int)OperationCategory.Psychological;
            if ((roles & (OrgRole.Research | OrgRole.Corporate | OrgRole.Finance | OrgRole.Infrastructure)) != 0) mask |= 1 << (int)OperationCategory.Cybernetic;
            return mask;
        }

        // One pass, uniform choice (reservoir sampling), no allocation.
        private static EntityId PickTarget(GameSession session, Organization org, Player owner, EntityKind kind)
        {
            var rng = session.Random;
            var data = session.Data;
            int seen = 0;
            EntityId pick = default;
            switch (kind)
            {
                case EntityKind.Region:
                    for (int i = 0; i < data.Regions.Count; i++)
                    {
                        Region r = data.Regions.At(i);
                        if (org.HomeNationId != 0 && r.NationId == org.HomeNationId) continue;      // look abroad
                        seen++;
                        if (rng.Next(seen) == 0) pick = EntityId.Region(r.Id);
                    }
                    break;
                case EntityKind.Organization:
                    for (int i = 0; i < data.Organizations.Count; i++)
                    {
                        Organization o = data.Organizations.At(i);
                        if (o.Id == org.Id || !o.KnownBy.Contains(owner.Id)) continue;
                        if (session.Ownership.GetOwner(EntityId.Organization(o.Id)) == owner.Id) continue;   // not your own
                        seen++;
                        if (rng.Next(seen) == 0) pick = EntityId.Organization(o.Id);
                    }
                    break;
                case EntityKind.Asset:
                    for (int i = 0; i < data.Assets.Count; i++)
                    {
                        Asset a = data.Assets.At(i);
                        if (!a.KnownBy.Contains(owner.Id)) continue;
                        if (org.HomeNationId != 0 && a.OwnerNationId == org.HomeNationId) continue;
                        seen++;
                        if (rng.Next(seen) == 0) pick = EntityId.Asset(a.Id);
                    }
                    break;
            }
            return pick;
        }
    }
}
