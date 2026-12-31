using System;
using System.Collections.Generic;
using System.Text;

namespace RogueAI.Sim
{
    /// <summary>
    /// The organization half of the daily economy. EconomySystem.Run calls Gather before it fills the pools,
    /// so organization income goes through the same caps and capacity rules as national income, and
    /// PaySupport after. Not registered on its own.
    /// </summary>
    public static class OrgEconomySystem
    {
        /// <summary>Adds up what each player's organizations and stakes bring in.</summary>
        internal static void Gather(GameSession session)
        {
            var data = session.Data.OrgEconomy;
            data.Extra.Clear();

            // The owner first gets everything...
            for (int i = 0; i < data.Incomes.Count; i++)
            {
                OrgIncome income = data.Incomes.At(i);
                if (!session.Data.Cells.SendsIncome(income.Id)) continue;
                PlayerId owner = session.Ownership.GetOwner(EntityId.Organization(income.Id));
                if (owner.IsValid) Credit(data, owner, income, 1.0);
            }

            // ...then each stake moves its share across. The owner's own stake, if any, changes nothing.
            for (int i = 0; i < data.Stakes.Count; i++)
            {
                OrgStake stake = data.Stakes.At(i);
                if (!session.Data.Cells.SendsIncome(stake.OrgId)) continue;
                
                if (!data.Incomes.TryGet(stake.OrgId, out OrgIncome income)) continue;
                PlayerId owner = session.Ownership.GetOwner(EntityId.Organization(stake.OrgId));
                if (stake.Holder == owner) continue;
                if (owner.IsValid) Credit(data, owner, income, -stake.Share);
                Credit(data, stake.Holder, income, stake.Share);
            }
        }

        private static void Credit(OrgEconomyData data, PlayerId player, OrgIncome income, double share)
        {
            if (income.Amounts == null) return;
            for (int i = 0; i < income.Amounts.Count; i++)
            {
                var key = (player.Value, income.Amounts[i].ResourceId);
                data.Extra.TryGetValue(key, out double v);
                data.Extra[key] = v + income.Amounts[i].Amount * share;
            }
        }

        /// <summary>Moves each standing payment into the pool its organization draws on. A backer who is short pays what they have.</summary>
        internal static void PaySupport(GameSession session)
        {
            var data = session.Data.OrgEconomy;
            var catalog = session.Data.Economy.Resources;
            for (int i = 0; i < data.Supports.Count; i++)
            {
                OrgSupport s = data.Supports.At(i);
                if (!catalog.TryGet(s.ResourceId, out Resource resource) || resource.Kind != ResourceKind.Stock) continue;

                StatBlock from = session.GetPlayer(s.Backer)?.Resources;
                StatBlock to = data.PoolFor(session, s.OrgId, resource);
                if (from == null || to == null || ReferenceEquals(from, to)) continue;

                float amount = Math.Min(s.PerDay, from.Get(s.ResourceId));
                if (amount <= 0f) continue;
                from.Add(s.ResourceId, -amount);
                to.Add(s.ResourceId, amount);
            }
        }

        /// <summary>One line per player with organization income, for the log.</summary>
        public static string Report(GameSession session)
        {
            Gather(session);
            var data = session.Data.OrgEconomy;
            var catalog = session.Data.Economy.Resources;
            var sb = new StringBuilder("[OrgEconomy] income from organizations");
            for (int p = 0; p < session.Players.Count; p++)
            {
                Player player = session.Players[p];
                var parts = new List<string>();
                for (int r = 0; r < catalog.Count; r++)
                {
                    Resource res = catalog.All[r];
                    double v = data.IncomeOf(player.Id, res.Id);
                    if (v != 0.0) parts.Add(res.Name + " +" + v.ToString("0.##") + (res.Kind == ResourceKind.Stock ? "/day" : " capacity"));
                }
                if (parts.Count > 0) sb.Append("\n  ").Append(player.Name).Append(": ").Append(string.Join(", ", parts));
            }
            return sb.ToString();
        }
    }
}
