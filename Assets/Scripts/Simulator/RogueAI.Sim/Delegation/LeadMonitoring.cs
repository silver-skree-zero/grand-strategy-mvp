using System;

namespace RogueAI.Sim
{
    /// <summary>
    /// The one deliberate choice delegated organizations make for now: keep a lead alive when it is about to
    /// go cold. Everything else BasicDelegationHeuristic picks is still random.
    /// </summary>
    internal static class LeadMonitoring
    {
        private const double RenewWithinDays = 5.0;     // leads last 10 days, and monitoring takes a couple to get going

        public static bool IsMonitor(OperationTemplate template)
        {
            for (int i = 0; i < template.Effects.Count; i++)
                if (template.Effects[i].kind == "monitor") return true;
            return false;
        }

        /// <summary>Proposes monitoring the owner's lead that runs out soonest, unless somebody is already on it.</summary>
        public static bool TryPropose(GameSession session, Organization org, Player owner, int categoryMask, out ProposedOperation proposal)
        {
            proposal = default;
            var detection = session.Data.Detection;
            if (detection.Leads.Count == 0) return false;

            OperationTemplate monitor = null;
            var templates = session.Data.Operations.Templates.Templates;
            for (int i = 0; i < templates.Count && monitor == null; i++)
            {
                OperationTemplate t = templates[i];
                if (IsMonitor(t) && t.TargetKind == EntityKind.Region && !t.RequiresPlayer
                    && (categoryMask & (1 << (int)t.Category)) != 0 && t.AllowsFaction(owner.Faction)) monitor = t;
            }
            if (monitor == null) return false;

            int soon = session.Tick + Math.Max(1, session.Clock.TicksFor(TimeSpan.FromDays(RenewWithinDays)));
            int best = int.MaxValue, region = 0;
            for (int i = 0; i < detection.Leads.Count; i++)
            {
                Lead lead = detection.Leads.At(i);
                if (lead.Player != owner.Id) continue;
                int expires = 0;                         // a lead lasts as long as its longest report
                for (int r = 0; r < detection.Reports.Count; r++)
                {
                    LeadReport report = detection.Reports.At(r);
                    if (report.LeadId == lead.Id) expires = Math.Max(expires, report.ExpiresTick);
                }
                if (expires > soon || expires >= best || AlreadyMonitored(session, owner, monitor, lead.RegionId)) continue;
                best = expires; region = lead.RegionId;
            }
            if (region == 0) return false;

            string place = session.Data.Regions.TryGet(region, out Region r0) ? r0.Name : "the region";
            proposal = new ProposedOperation
            {
                Template = monitor, Target = EntityId.Region(region), ExecutorOrgId = 0,
                Reason = org.Name + " wants to keep the lead in " + place + " from going cold.",
            };
            return true;
        }

        private static bool AlreadyMonitored(GameSession session, Player owner, OperationTemplate monitor, int regionId)
        {
            var operations = session.Data.Operations.Operations;
            EntityId target = EntityId.Region(regionId);
            for (int i = 0; i < operations.Count; i++)
            {
                Operation o = operations.At(i);
                if (o.Issuer == owner.Id && o.Target == target && o.TemplateKey == monitor.Key
                    && o.State != OperationState.Resolved && o.State != OperationState.Cancelled) return true;
            }
            return false;
        }
    }
}
