using System;
using System.Text;

namespace RogueAI.Sim
{
    /// <summary>
    /// The high-level economy. Once a day it adds up what each nation controls (population,
    /// productivity, compute over its regions, occupied ones counted for the occupier), then fills each
    /// resource in the catalog:
    ///
    ///   Nation scope   a national stockpile per nation (equipment, personnel).
    ///   Player scope   the player's own pool (money, compute), measured over the nations they govern.
    ///
    ///   per day (Stock) or size (Capacity) = flat + rate * basis
    ///
    /// Equipment simply accrues for free here. A procurement process will later sit between
    /// money and equipment; the stockpile it fills is the same one.
    /// </summary>
    public static class EconomySystem
    {
        public static void Register(GameSession session)
        {
            session.Data.Operations.Stockpile = new ResourceStockpile();
            session.Systems.Add("economy", TimeSpan.FromDays(1), Run);
        }

        private static void Run(GameSession session)
        {
            var econ = session.Data.Economy;
            var catalog = econ.Resources;
            if (catalog.Count == 0) return;

            Gather(session, econ);
            OrgEconomySystem.Gather(session);

            for (int r = 0; r < catalog.Count; r++)
            {
                Resource res = catalog.All[r];
                if (res.Scope == ResourceScope.Nation)
                {
                    var nations = session.Data.Nations;
                    for (int i = 0; i < nations.Count; i++)
                    {
                        int id = nations.At(i).Id;
                        econ.Nations.TryGetValue(id, out NationMetrics m);
                        Fill(res, session.Data.Stockpiles.ForNation(id), m);
                    }
                }
                else
                {
                    for (int i = 0; i < session.Players.Count; i++)
                    {
                        Player p = session.Players[i];
                        econ.Players.TryGetValue(p.Id.Value, out NationMetrics m);
                        Fill(res, p.Resources, m, session.Data.OrgEconomy.IncomeOf(p.Id, res.Id));
                    }
                }
            }
            OrgEconomySystem.PaySupport(session);
        }

        // Totals per nation, then per player (over the nations they govern).
        private static void Gather(GameSession session, EconomyData econ)
        {
            econ.Nations.Clear(); econ.Players.Clear();

            var regions = session.Data.Regions;
            for (int i = 0; i < regions.Count; i++)
            {
                Region region = regions.At(i);
                int holder = region.ControllerNationId != 0 ? region.ControllerNationId : region.NationId;
                if (holder == 0) continue;
                econ.Nations.TryGetValue(holder, out NationMetrics m);
                m.Population += region.Population; m.Productivity += region.Production; m.Compute += region.Compute;
                econ.Nations[holder] = m;
            }

            var nations = session.Data.Nations;
            for (int i = 0; i < nations.Count; i++)
            {
                Nation n = nations.At(i);
                if (!n.Governor.IsValid || !econ.Nations.TryGetValue(n.Id, out NationMetrics nm)) continue;
                econ.Players.TryGetValue(n.Governor.Value, out NationMetrics pm);
                pm.Population += nm.Population; pm.Productivity += nm.Productivity; pm.Compute += nm.Compute;
                econ.Players[n.Governor.Value] = pm;
            }
        }

        private static void Fill(Resource res, StatBlock block, NationMetrics metrics, double extra = 0.0)
        {
            float amount = (float)(res.Flat + extra + res.Rate * metrics.Of(res.Basis));

            if (res.Kind == ResourceKind.Capacity)
            {
                // The size follows the economy; what is available moves by the same amount,
                // so whatever operations have committed stays committed.
                float old = block.Get(res.CapacityKey);
                if (amount == old && block.Has(res.CapacityKey)) return;
                block.Set(res.CapacityKey, amount);
                block.Add(res.Id, amount - old);
                return;
            }

            if (!block.Has(res.Id)) { block.Set(res.Id, amount * (float)res.StartDays); return; }   // a new holder's starting pile
            if (amount <= 0f) return;

            float current = block.Get(res.Id);
            float cap = res.CapDays > 0 ? amount * (float)res.CapDays : float.MaxValue;
            if (current < cap) block.Set(res.Id, Math.Min(cap, current + amount));
        }

        /// <summary>
        /// Checks every operation's costs against the catalog: unknown resources, duplicates within a stage,
        /// amounts of zero or less. Returns the problems; call it after both are loaded.
        /// </summary>
        public static System.Collections.Generic.List<string> CheckTemplates(GameSession session)
        {
            var problems = new System.Collections.Generic.List<string>();
            var catalog = session.Data.Economy.Resources;
            var templates = session.Data.Operations.Templates.Templates;
            for (int t = 0; t < templates.Count; t++)
            {
                OperationTemplate template = templates[t];
                for (int m = 0; m < template.Milestones.Count; m++)
                {
                    var cost = template.Milestones[m].cost;
                    if (cost == null) continue;
                    for (int c = 0; c < cost.Count; c++)
                    {
                        string where = template.Key + " stage " + (m + 1) + ": ";
                        if (!catalog.TryGet(cost[c].id, out _)) problems.Add(where + "unknown resource '" + cost[c].id + "' (it can never be paid)");
                        if (cost[c].amount <= 0f) problems.Add(where + "'" + cost[c].id + "' costs " + cost[c].amount);
                        for (int d = 0; d < c; d++)
                            if (cost[d].id == cost[c].id) problems.Add(where + "'" + cost[c].id + "' is listed twice; merge the amounts");
                    }
                }
            }
            return problems;
        }

        /// <summary>Plain-text summary of a nation's totals and income, for tuning the rates in the data file.</summary>
        public static string Report(GameSession session, int nationId)
        {
            var econ = session.Data.Economy;
            Gather(session, econ);
            econ.Nations.TryGetValue(nationId, out NationMetrics m);
            var sb = new StringBuilder();
            sb.Append("Nation ").Append(nationId).Append(": population ").Append(m.Population).Append(", productivity ").Append(m.Productivity)
              .Append(", compute ").Append(m.Compute).AppendLine();
            for (int r = 0; r < econ.Resources.Count; r++)
            {
                Resource res = econ.Resources.All[r];
                double amount = res.Flat + res.Rate * m.Of(res.Basis);
                sb.Append("  ").Append(res.Name).Append(" (").Append(res.Scope).Append(' ').Append(res.Kind).Append("): ")
                  .Append(amount.ToString("0.##")).Append(res.Kind == ResourceKind.Stock ? " per day" : " capacity").AppendLine();
            }
            return sb.ToString();
        }
    }
}
