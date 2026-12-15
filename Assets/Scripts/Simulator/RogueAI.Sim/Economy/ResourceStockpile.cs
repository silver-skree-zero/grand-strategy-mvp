using System.Collections.Generic;

namespace RogueAI.Sim
{
    /// <summary>
    /// Pays an operation's costs from the right pool for each resource: a Nation resource comes from the
    /// executing organization's home-nation stockpile, a Player resource from the player who owns that
    /// organization. A resource not in the catalog, or a pool that does not exist (no home nation, no
    /// owner), cannot be paid. Capacity resources always come back when the operation ends.
    /// Installed by EconomySystem.Register; replace session.Data.Operations.Stockpile to change it.
    /// </summary>
    public sealed class ResourceStockpile : IStockpile
    {
        private static StatBlock PoolFor(GameSession session, int orgId, Resource resource)
        {
            if (resource == null) return null;
            if (resource.Scope == ResourceScope.Nation)
            {
                if (!session.Data.Organizations.TryGet(orgId, out Organization org) || org.HomeNationId == 0) return null;
                return session.Data.Stockpiles.ForNation(org.HomeNationId);
            }
            PlayerId owner = session.Ownership.GetOwner(EntityId.Organization(orgId));
            return owner.IsValid ? session.GetPlayer(owner)?.Resources : null;
        }

        /// <summary>Null if the cost can be paid, otherwise the first reason it cannot. For logs and tooltips.</summary>
        public static string WhyNot(GameSession session, int executorOrgId, IReadOnlyList<ResourceCostDef> cost)
        {
            if (cost == null) return null;
            var catalog = session.Data.Economy.Resources;
            for (int i = 0; i < cost.Count; i++)
            {
                if (!catalog.TryGet(cost[i].id, out Resource resource)) return "no resource '" + cost[i].id + "' in the catalog";
                StatBlock pool = PoolFor(session, executorOrgId, resource);
                if (pool == null) return resource.Name + ": " + (resource.Scope == ResourceScope.Player ? "the organization has no owner" : "the organization has no home nation");
                float have = pool.Get(cost[i].id);
                if (have < cost[i].amount) return resource.Name + ": has " + have.ToString("0.##") + " of " + cost[i].amount.ToString("0.##");
            }
            return null;
        }

        public bool CanAfford(GameSession session, int executorOrgId, IReadOnlyList<ResourceCostDef> cost)
        {
            if (cost == null) return true;
            var catalog = session.Data.Economy.Resources;
            for (int i = 0; i < cost.Count; i++)
            {
                catalog.TryGet(cost[i].id, out Resource resource);
                StatBlock pool = PoolFor(session, executorOrgId, resource);
                if (pool == null || pool.Get(cost[i].id) < cost[i].amount) return false;
            }
            return true;
        }

        public bool TryPay(GameSession session, int executorOrgId, IReadOnlyList<ResourceCostDef> cost)
        {
            if (!CanAfford(session, executorOrgId, cost)) return false;
            if (cost == null) return true;
            var catalog = session.Data.Economy.Resources;
            for (int i = 0; i < cost.Count; i++)
            {
                catalog.TryGet(cost[i].id, out Resource resource);
                PoolFor(session, executorOrgId, resource).Add(cost[i].id, -cost[i].amount);
            }
            return true;
        }

        public void Credit(GameSession session, int executorOrgId, IReadOnlyList<ResourceCostDef> cost, bool onlyReturning)
        {
            if (cost == null) return;
            var catalog = session.Data.Economy.Resources;
            for (int i = 0; i < cost.Count; i++)
            {
                catalog.TryGet(cost[i].id, out Resource resource);
                StatBlock pool = PoolFor(session, executorOrgId, resource);
                if (pool == null) continue;
                bool comesBack = !onlyReturning || cost[i].returns || resource.Kind == ResourceKind.Capacity;
                if (comesBack) pool.Add(cost[i].id, cost[i].amount);
            }
        }
    }
}
