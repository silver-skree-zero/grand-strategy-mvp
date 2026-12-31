using System;
using System.Collections.Generic;
using System.Globalization;

namespace RogueAI.Sim
{
    /// <summary>
    /// Detection and investigation. Once a day it:
    ///   1. lets lapsed reports go, which deletes any lead nobody reports any more (silently);
    ///   2. ends finished investigation windows;
    ///   3. works out what each organization can watch, only for regions that have something in them;
    ///   4. looks at every trace once: active investigation windows first, then passive detection,
    ///      each organization rolling on its own, so several can notice the same thing at once;
    ///   5. rarely invents a lead about something that is not there.
    /// A trace a player has noticed is not rolled for that player again. A notice always adds to the
    /// player's ping in the region (read it with DetectionData.PingStrength); only some become leads.
    ///
    /// Operation effects registered here (use them in the operations JSON):
    ///   "investigate"  id = window length in days (default 14), amount = strength (default 1).
    ///                  Opens an investigation window over the target region for the executing organization.
    ///   "monitor"      amount = lease in days (default LeadLeaseDays). Renews every lead the issuer holds in the
    ///                  target region, with the executing organization as a reporter.
    /// Effects run only when an operation succeeds.
    /// </summary>
    public static class DetectionSystem
    {
        public static void Register(GameSession session)
        {
            var operations = session.Data.Operations;
            operations.RegisterEffect("investigate", OpenWindow);
            operations.RegisterEffect("monitor", Monitor);
            CellSystem.Register(session);
            session.Systems.Add("detection", TimeSpan.FromDays(1), Run);
        }

        // ---- the daily pass ----------------------------------------------------------

        private static void Run(GameSession session)
        {
            var data = session.Data.Detection;
            int tick = session.Tick;

            ExpireReports(data, tick);
            ExpireWindows(data, tick);

            data.Owned.Clear();
            data.Watchers.Clear();
            var organizations = session.Data.Organizations;
            for (int i = 0; i < organizations.Count; i++)
            {
                Organization org = organizations.At(i);
                PlayerId ownerId = session.Ownership.GetOwner(new EntityId(EntityKind.Organization, org.Id));
                Player owner = ownerId.IsValid ? session.GetPlayer(ownerId) : null;
                if (owner != null) data.Owned.Add((org, owner));
            }

            int noticed = Sweep(session, data, tick);
            int phantoms = FalseLeads(session, data);

            data.Owned.Clear();
            data.Watchers.Clear();
            if (noticed + phantoms > 0)
                session.Data.Operations.Log?.Invoke("[Detection] pass: " + noticed + " traces noticed, " + phantoms + " false leads");
        }

        private static int Sweep(GameSession session, DetectionData data, int tick)
        {
            var traceData = session.Data.Traces;
            var traces = traceData.Traces;
            int found = 0;

            for (int i = 0; i < traces.Count; i++)
            {
                Trace trace = traces.At(i);
                if (trace.RegionId == 0) continue;
                float strength = trace.StrengthAt(tick);
                if (strength < traceData.MinStrength) continue;
                PlayerMask noticed = trace.NoticedBy;

                // Active investigations over this region, for this kind of trace.
                for (int w = 0; w < data.Investigations.Count; w++)
                {
                    Investigation window = data.Investigations.At(w);
                    if (window.RegionId != trace.RegionId || window.Category != trace.Category) continue;
                    if (tick < window.StartTick || tick > window.EndTick) continue;
                    if (window.Player == trace.Offender || noticed.Contains(window.Player)) continue;

                    double chance = data.ActiveChance * window.Strength * WindowFactor(data, window, tick) * strength;
                    if (!session.Random.Chance(chance)) continue;

                    data.Hits.Clear();
                    data.Hits.Add(window.OrgId);
                    Notice(session, data, trace, window.Player, active: true);
                    noticed = noticed.With(window.Player);
                    found++;
                }

                // Passive detection: every organization with power here, grouped by player.
                List<Watcher> watchers = WatchersIn(session, data, trace.RegionId);
                PlayerMask done = PlayerMask.Empty;
                for (int a = 0; a < watchers.Count; a++)
                {
                    PlayerId player = watchers[a].Player;
                    if (done.Contains(player)) continue;
                    done = done.With(player);
                    if (player == trace.Offender || noticed.Contains(player)) continue;

                    data.Hits.Clear();
                    for (int b = a; b < watchers.Count; b++)
                    {
                        if (watchers[b].Player != player) continue;
                        if (session.Random.Chance(data.PassiveChance * watchers[b].Power * strength)) data.Hits.Add(watchers[b].OrgId);
                    }
                    if (data.Hits.Count == 0) continue;

                    Notice(session, data, trace, player, active: false);
                    noticed = noticed.With(player);
                    found++;
                }
            }
            return found;
        }

        private static float WindowFactor(DetectionData data, Investigation window, int tick)
        {
            float length = Math.Max(1, window.EndTick - window.StartTick);
            float elapsed = Math.Min(length, Math.Max(0, tick - window.StartTick));
            return 1f - (1f - data.WindowFloor) * (elapsed / length);
        }

        private static List<Watcher> WatchersIn(GameSession session, DetectionData data, int regionId)
        {
            if (data.Watchers.TryGetValue(regionId, out List<Watcher> list)) return list;
            list = new List<Watcher>();
            if (session.Data.Regions.TryGet(regionId, out Region region))
            {
                for (int i = 0; i < data.Owned.Count; i++)
                {
                    float power = data.Power.PowerOf(session, data.Owned[i].Org, data.Owned[i].Owner, region);
                    if (power > 0f) list.Add(new Watcher { OrgId = data.Owned[i].Org.Id, Player = data.Owned[i].Owner.Id, Power = power });
                }
            }
            data.Watchers[regionId] = list;
            return list;
        }

        // ---- what a notice does -----------------------------------------------------

        /// <summary>data.Hits holds the organizations that noticed it.</summary>
        private static void Notice(GameSession session, DetectionData data, Trace trace, PlayerId playerId, bool active)
        {
            session.Data.Traces.MarkNoticed(trace.Id, playerId);
            Player player = session.GetPlayer(playerId);
            if (player == null) return;

            int tick = session.Tick;
            AddPing(session, data, player, trace.RegionId, trace.StrengthAt(tick) * data.PingPerDetection);

            session.Data.Operations.Log?.Invoke("[Detection] " + playerId + (active ? " investigation" : " passive") + " noticed trace " + trace.Id
    + " by " + trace.Offender + " in region " + trace.RegionId);

            if (!session.Random.Chance(active ? data.ActiveLeadChance : data.PassiveLeadChance)) return;

            var suspect = new EntityId(EntityKind.Organization, trace.ExecutorOrgId);
            if (session.Random.Chance(data.MisattributionChance)) suspect = WrongSuspect(session, suspect);

            Lead lead = BuildLead(session, data, playerId, trace.Category, trace.RegionId, suspect, trace.Id, out bool created);
            for (int i = 0; i < data.Hits.Count; i++) AddReport(session, data, lead.Id, data.Hits[i], leaseTicks: 0);
            if (created) Announce(session, data, lead);
        }

        private static void AddPing(GameSession session, DetectionData data, Player player, int regionId, float amount)
        {
            float now = data.PingStrength(session, player, regionId);
            player.Knowledge.Set(new EntityId(EntityKind.Region, regionId), DetectionData.PingFact,
                                 new Known<float>(now + amount, 1f, "detection", session.Tick));
        }

        private static EntityId WrongSuspect(GameSession session, EntityId real)
        {
            var organizations = session.Data.Organizations;
            if (organizations.Count < 2) return real;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                Organization other = organizations.At(session.Random.Next(organizations.Count));
                if (other.Id != real.Value) return new EntityId(EntityKind.Organization, other.Id);
            }
            return real;
        }

        /// <summary>Finds the player's existing lead for the same thing, or makes a new one.</summary>
        private static Lead BuildLead(GameSession session, DetectionData data, PlayerId player, OperationCategory category,
                                      int regionId, EntityId suspect, int sourceTraceId, out bool created)
        {
            for (int i = 0; i < data.Leads.Count; i++)
            {
                Lead existing = data.Leads.At(i);
                if (existing.Player == player && existing.RegionId == regionId && existing.Category == category && existing.Suspect == suspect)
                {
                    created = false;
                    return existing;
                }
            }
            var lead = new Lead
            {
                Id = data.NextLeadId++,
                Player = player,
                Category = category,
                RegionId = regionId,
                Suspect = suspect,
                SourceTraceId = sourceTraceId,
                CreatedTick = session.Tick,
            };
            data.Leads.Add(lead);
            created = true;
            return lead;
        }

        private static void AddReport(GameSession session, DetectionData data, int leadId, int orgId, int leaseTicks)
        {
            if (leaseTicks <= 0) leaseTicks = Math.Max(1, session.Clock.TicksFor(TimeSpan.FromDays(data.LeadLeaseDays)));
            int expires = session.Tick + leaseTicks;

            for (int i = 0; i < data.Reports.Count; i++)
            {
                LeadReport report = data.Reports.At(i);
                if (report.LeadId != leadId || report.OrgId != orgId) continue;
                if (expires > report.ExpiresTick)
                {
                    data.Reports.Modify(report.Id, (ref LeadReport r) => r.ExpiresTick = expires);
                    data.ReportsDue.Add((expires, report.Id));      // the older entry is dropped when it comes up
                }
                return;
            }

            var added = new LeadReport { Id = data.NextReportId++, LeadId = leadId, OrgId = orgId, ExpiresTick = expires };
            data.Reports.Add(added);
            data.ReportsDue.Add((expires, added.Id));
            data.Leads.Modify(leadId, (ref Lead l) => l.ReportCount++);
        }

        private static void Announce(GameSession session, DetectionData data, Lead lead)
        {
            Player player = session.GetPlayer(lead.Player);
            if (player == null) return;

            string place = session.Data.Regions.TryGet(lead.RegionId, out Region region) ? region.Name : "an unknown region";
            string kind = lead.Category == OperationCategory.Cybernetic ? "cyber"
                        : lead.Category == OperationCategory.Kinetic ? "physical" : "influence";

            string body = "Suspicious " + kind + " activity in " + place + ".";
            if (lead.Suspect.IsValid && session.Data.Organizations.TryGet(lead.Suspect.Value, out Organization suspect))
                body += " Suspected: " + suspect.Name + ".";

            var names = new List<string>();
            for (int i = 0; i < data.Reports.Count; i++)
            {
                LeadReport report = data.Reports.At(i);
                if (report.LeadId == lead.Id && session.Data.Organizations.TryGet(report.OrgId, out Organization reporter)) names.Add(reporter.Name);
            }
            if (names.Count > 0) body += " Reported by: " + string.Join(", ", names) + ".";

            session.Notify(player, "intel", "New lead", body, new EntityId(EntityKind.Region, lead.RegionId));
            session.Data.Operations.Log?.Invoke("[Detection] " + lead.Player + ": " + body + (lead.SourceTraceId == 0 ? " (false)" : ""));
        }

        // ---- false leads ----------------------------------------------------------------

        private static int FalseLeads(GameSession session, DetectionData data)
        {
            var regions = session.Data.Regions;
            if (regions.Count == 0) return 0;
            int made = 0;

            for (int p = 0; p < session.Players.Count; p++)
            {
                Player player = session.Players[p];
                if (!session.Random.Chance(data.FalseLeadChance)) continue;

                Region region = regions.At(session.Random.Next(regions.Count));
                List<Watcher> watchers = WatchersIn(session, data, region.Id);
                int mine = 0;
                for (int i = 0; i < watchers.Count; i++) if (watchers[i].Player == player.Id) mine++;
                if (mine == 0) continue;                      // the player has nobody there to be fooled

                int pick = session.Random.Next(mine), orgId = 0;
                for (int i = 0; i < watchers.Count && orgId == 0; i++)
                    if (watchers[i].Player == player.Id && pick-- == 0) orgId = watchers[i].OrgId;

                var category = (OperationCategory)session.Random.Next(3);
                EntityId suspect = session.Random.Chance(0.5) ? WrongSuspect(session, default) : default;
                Lead lead = BuildLead(session, data, player.Id, category, region.Id, suspect, 0, out bool created);
                AddReport(session, data, lead.Id, orgId, leaseTicks: 0);
                if (created) { Announce(session, data, lead); made++; }
            }
            return made;
        }

        // ---- lapsing ---------------------------------------------------------------------

        private static void ExpireReports(DetectionData data, int tick)
        {
            while (data.ReportsDue.Count > 0 && data.ReportsDue.Min.Tick <= tick)
            {
                var next = data.ReportsDue.Min;
                data.ReportsDue.Remove(next);
                if (!data.Reports.TryGet(next.ReportId, out LeadReport report) || report.ExpiresTick > tick) continue;   // renewed or gone

                data.Reports.Remove(report.Id);
                if (!data.Leads.TryGet(report.LeadId, out Lead lead)) continue;
                if (lead.ReportCount <= 1) data.Leads.Remove(lead.Id);      // nobody reports it: it just disappears
                else data.Leads.Modify(lead.Id, (ref Lead l) => l.ReportCount--);
            }
        }

        private static void ExpireWindows(DetectionData data, int tick)
        {
            List<int> doomed = null;
            for (int i = 0; i < data.Investigations.Count; i++)
            {
                Investigation window = data.Investigations.At(i);
                if (window.EndTick < tick) (doomed ?? (doomed = new List<int>())).Add(window.Id);
            }
            if (doomed == null) return;
            for (int i = 0; i < doomed.Count; i++) data.Investigations.Remove(doomed[i]);
        }

        /// <summary>Recreates the report expiry queue from the table. Call it after loading from a save.</summary>
        public static void RebuildSchedule(GameSession session)
        {
            var data = session.Data.Detection;
            data.ReportsDue.Clear();
            for (int i = 0; i < data.Reports.Count; i++)
            {
                LeadReport r = data.Reports.At(i);
                data.ReportsDue.Add((r.ExpiresTick, r.Id));
            }
        }

        // ---- operation effects -----------------------------------------------------------

        private static int RegionOf(GameSession session, EntityId target)
        {
            if (target.Kind == EntityKind.Region) return target.Value;
            if (target.Kind == EntityKind.Asset && session.Data.Assets.TryGet(target.Value, out Asset asset)) return asset.RegionId;
            return 0;
        }

        private static void OpenWindow(GameSession session, Operation operation, OperationEffectDef effect)
        {
            var data = session.Data.Detection;
            int regionId = RegionOf(session, operation.Target);
            if (regionId == 0) { session.Data.Operations.Log?.Invoke("[Detection] investigate: target has no region"); return; }

            double days = 14.0;
            if (!string.IsNullOrEmpty(effect.id) && double.TryParse(effect.id, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) && parsed > 0.0)
                days = parsed;
            float strength = effect.amount > 0f ? effect.amount : 1f;
            int start = session.Tick;
            int end = start + Math.Max(1, session.Clock.TicksFor(TimeSpan.FromDays(days)));

            // The same organization investigating the same thing again renews its window instead of stacking another.
            for (int i = 0; i < data.Investigations.Count; i++)
            {
                Investigation existing = data.Investigations.At(i);
                if (existing.Player != operation.Issuer || existing.OrgId != operation.ExecutorOrgId ||
                    existing.RegionId != regionId || existing.Category != operation.Category) continue;
                data.Investigations.Modify(existing.Id, (ref Investigation w) =>
                {
                    w.StartTick = start; w.EndTick = end; w.Strength = Math.Max(w.Strength, strength);
                });
                return;
            }

            data.Investigations.Add(new Investigation
            {
                Id = data.NextInvestigationId++,
                Player = operation.Issuer,
                OrgId = operation.ExecutorOrgId,
                Category = operation.Category,
                RegionId = regionId,
                StartTick = start,
                EndTick = end,
                Strength = strength,
            });
        }

        private static void Monitor(GameSession session, Operation operation, OperationEffectDef effect)
        {
            var data = session.Data.Detection;
            int regionId = RegionOf(session, operation.Target);
            if (regionId == 0) return;

            int lease = effect.amount > 0f ? Math.Max(1, session.Clock.TicksFor(TimeSpan.FromDays(effect.amount))) : 0;
            for (int i = 0; i < data.Leads.Count; i++)
            {
                Lead lead = data.Leads.At(i);
                if (lead.Player == operation.Issuer && lead.RegionId == regionId)
                    AddReport(session, data, lead.Id, operation.ExecutorOrgId, lease);
            }
        }
    }
}
