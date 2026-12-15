using System;
using System.Collections.Generic;

namespace RogueAI.Sim
{
    // The two limits on operations are separate ideas and live behind separate seams:
    //
    //   Slots      how many operations an organization can hold at once. A RESULT of
    //              its (abstract) operational capacity, computed by a formula.
    //   Stockpile  the personnel and materiel an operation draws on. Things you
    //              hold and spend.
    //
    // Both default to unlimited. Replace them on session.Data.Operations when the
    // formulas and stockpiles are designed; nothing else needs to change.

    /// <summary>How many Ready operations an organization may hold at a tier.</summary>
    public interface ISlotPolicy
    {
        int SlotsFor(GameSession session, int organizationId, OperationTier tier);
    }

    public sealed class UnlimitedSlots : ISlotPolicy
    {
        public int SlotsFor(GameSession session, int organizationId, OperationTier tier) => int.MaxValue;
    }

    /// <summary>Where an operation's costs come from and go back to.</summary>
    public interface IStockpile
    {
        bool CanAfford(GameSession session, int executorOrgId, IReadOnlyList<ResourceCostDef> cost);

        /// <summary>Takes the whole cost, or nothing. Returns false if it cannot be met.</summary>
        bool TryPay(GameSession session, int executorOrgId, IReadOnlyList<ResourceCostDef> cost);

        /// <summary>Gives costs back. onlyReturning: only the ones marked "returns" (people come home, consumed materiel does not).</summary>
        void Credit(GameSession session, int executorOrgId, IReadOnlyList<ResourceCostDef> cost, bool onlyReturning);
    }

    public sealed class UnlimitedStockpile : IStockpile
    {
        public bool CanAfford(GameSession session, int executorOrgId, IReadOnlyList<ResourceCostDef> cost) => true;
        public bool TryPay(GameSession session, int executorOrgId, IReadOnlyList<ResourceCostDef> cost) => true;
        public void Credit(GameSession session, int executorOrgId, IReadOnlyList<ResourceCostDef> cost, bool onlyReturning) { }
    }

    /// <summary>
    /// One stockpile per nation, shared by all its organizations (the executing
    /// organization's home nation). An organization with no home nation has no
    /// stockpile and cannot pay. Switch to it with
    ///     session.Data.Operations.Stockpile = new NationalStockpile();
    /// A per-organization stockpile can later be tried first, then this one.
    /// </summary>
    public sealed class NationalStockpile : IStockpile
    {
        private static StatBlock StockFor(GameSession session, int executorOrgId)
        {
            if (!session.Data.Organizations.TryGet(executorOrgId, out Organization org) || org.HomeNationId == 0) return null;
            return session.Data.Stockpiles.ForNation(org.HomeNationId);
        }

        public bool CanAfford(GameSession session, int executorOrgId, IReadOnlyList<ResourceCostDef> cost)
        {
            if (cost == null || cost.Count == 0) return true;
            StatBlock stock = StockFor(session, executorOrgId);
            if (stock == null) return false;
            for (int i = 0; i < cost.Count; i++)
                if (stock.Get(cost[i].id) < cost[i].amount) return false;
            return true;
        }

        public bool TryPay(GameSession session, int executorOrgId, IReadOnlyList<ResourceCostDef> cost)
        {
            if (!CanAfford(session, executorOrgId, cost)) return false;
            if (cost == null) return true;
            StatBlock stock = StockFor(session, executorOrgId);
            for (int i = 0; i < cost.Count; i++) stock.Add(cost[i].id, -cost[i].amount);
            return true;
        }

        public void Credit(GameSession session, int executorOrgId, IReadOnlyList<ResourceCostDef> cost, bool onlyReturning)
        {
            if (cost == null) return;
            StatBlock stock = StockFor(session, executorOrgId);
            if (stock == null) return;
            for (int i = 0; i < cost.Count; i++)
                if (!onlyReturning || cost[i].returns) stock.Add(cost[i].id, cost[i].amount);
        }
    }

    /// <summary>The numbers held in stockpiles, by nation. Lives at session.Data.Stockpiles. Organization stockpiles can be added here later.</summary>
    public sealed class Stockpiles
    {
        private readonly Dictionary<int, StatBlock> _nations = new Dictionary<int, StatBlock>();

        /// <summary>Read-only lookup: false (and nothing created) if the nation has no stockpile yet.</summary>
        public bool TryGetNation(int nationId, out StatBlock stock) => _nations.TryGetValue(nationId, out stock);

        public StatBlock ForNation(int nationId)
        {
            if (!_nations.TryGetValue(nationId, out StatBlock stock)) _nations[nationId] = stock = new StatBlock();
            return stock;
        }
    }
}
