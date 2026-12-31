using System;

namespace RogueAI.Sim
{
    /// <summary>
    /// What delegated organizations do about cells: rebuild dark ones, grow the network slowly, and raid what
    /// has been found, not too often. Cell operations only make sense in particular regions, so the random
    /// picker in BasicDelegationHeuristic must skip them (IsCellOperation).
    /// </summary>
    internal static class CellPlanning
    {
        private const int GrowTo = 5;                     // cells, including the founding one
        private const double GrowChance = 0.25;           // per review by the founding organization
        private const double RaidPauseDays = 45;          // between raids by the same player

        public static bool IsCellOperation(OperationTemplate t) => Has(t, "establishCell") || Has(t, "raidCell") || Has(t, "restoreCell");

        private static bool Has(OperationTemplate t, string kind)
        {
            for (int i = 0; i < t.Effects.Count; i++) if (t.Effects[i].kind == kind) return true;
            return false;
        }

        public static bool TryPropose(GameSession session, Organization org, Player owner, int categoryMask, out ProposedOperation proposal)
        {
            proposal = default;
            var cells = session.Data.Cells;
            if (cells.Cells.Count == 0) return false;

            // Running a network is the founding organization's job.
            if (cells.TryGetByOrg(org.Id, out Cell own) && own.ParentId == 0 && !own.Dark)
            {
                int count = 0;
                for (int i = 0; i < cells.Cells.Count; i++)
                {
                    Cell c = cells.Cells.At(i);
                    if (CellData.OwnerOf(session, c) != owner.Id) continue;
                    count++;
                    if (c.Dark && !Busy(session, owner, "restoreCell", c.RegionId, out _)
                        && Find(session, owner, categoryMask, "restoreCell", out OperationTemplate restore))
                        return Make(restore, c.RegionId, org.Name + " wants to rebuild a cell that has gone dark.", out proposal);
                }

                if (count < GrowTo && session.Random.Chance(GrowChance) && !Busy(session, owner, "establishCell", 0, out _)
                    && Find(session, owner, categoryMask, "establishCell", out OperationTemplate establish))
                {
                    int region = session.Data.Regions.At(session.Random.Next(session.Data.Regions.Count)).Id;
                    return Make(establish, region, org.Name + " sees an opening for a new cell.", out proposal);
                }
                return false;
            }

            // Everybody else: hit a cell that has been found.
            for (int i = 0; i < cells.Cells.Count; i++)
            {
                Cell c = cells.Cells.At(i);
                if (c.Dark || !c.KnownBy.Contains(owner.Id) || CellData.OwnerOf(session, c) == owner.Id) continue;
                if (Busy(session, owner, "raidCell", 0, out int lastTick)) return false;
                if (lastTick > 0 && session.Tick - lastTick < session.Clock.TicksFor(TimeSpan.FromDays(RaidPauseDays))) return false;
                if (!Find(session, owner, categoryMask, "raidCell", out OperationTemplate raid)) return false;
                return Make(raid, c.RegionId, org.Name + " wants to move on a hidden cell.", out proposal);
            }
            return false;
        }

        private static bool Make(OperationTemplate t, int regionId, string reason, out ProposedOperation proposal)
        {
            proposal = new ProposedOperation { Template = t, Target = EntityId.Region(regionId), ExecutorOrgId = 0, Reason = reason };
            return true;
        }

        // A random one of the operations with this effect that the organization can run.
        private static bool Find(GameSession session, Player owner, int categoryMask, string kind, out OperationTemplate found)
        {
            found = null;
            int seen = 0;
            var all = session.Data.Operations.Templates.Templates;
            for (int i = 0; i < all.Count; i++)
            {
                OperationTemplate t = all[i];
                if (!Has(t, kind) || (categoryMask & (1 << (int)t.Category)) == 0 || !t.AllowsFaction(owner.Faction)) continue;
                if (session.Random.Next(++seen) == 0) found = t;
            }
            return found != null;
        }

        // Is one of these already under way (regionId 0 = anywhere)? Also gives when the last one finished.
        private static bool Busy(GameSession session, Player owner, string kind, int regionId, out int lastTick)
        {
            lastTick = 0;
            var data = session.Data.Operations;
            for (int i = 0; i < data.Operations.Count; i++)
            {
                Operation o = data.Operations.At(i);
                if (o.Issuer != owner.Id || !data.Templates.TryGet(o.TemplateKey, out OperationTemplate t) || !Has(t, kind)) continue;
                if (o.State == OperationState.Resolved) { lastTick = Math.Max(lastTick, o.ResolvedTick); continue; }
                if (o.State != OperationState.Cancelled && (regionId == 0 || o.Target == EntityId.Region(regionId))) return true;
            }
            return false;
        }
    }
}
