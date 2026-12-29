namespace RogueAI.Sim
{
    /// <summary>Sets an organization's delegation. Level Off removes it. You must own the organization.</summary>
    public sealed class SetDelegationCommand : ICommand
    {
        public int OrgId;
        public DelegationLevel Level;
        public OperationTier MaxAutoTier;
        public float RiskTolerance;
    }

    /// <summary>Answers a proposal in your inbox. Approving starts the operation; declining just closes it.</summary>
    public sealed class RespondToProposalCommand : ICommand
    {
        public int NotificationId;
        public bool Approve;
    }

    /// <summary>
    /// Organizations noticing work for themselves. This class only runs the schedule and the review
    /// pipeline; each question in a review is answered by a replaceable piece (session.Data.Delegation):
    ///
    ///   Cadence    when does it look?           Limits     how much may it have going?
    ///   Heuristic  what does it want to do?     Policy     start it, ask the owner, or drop it?
    ///
    /// and DelegationActions carries out the answer. Due-lists keep it to the organizations that are
    /// actually due: nothing is scanned each tick.
    /// </summary>
    public static class DelegationSystem
    {
        public static bool Verbose = true;
        public static void Register(GameSession session)
        {            
            session.Commands.Register<SetDelegationCommand>((s, player, cmd) =>
            {
                if (s.Ownership.GetOwner(EntityId.Organization(cmd.OrgId)) != player.Id) return CommandResult.Fail("You do not control that organization");
                Configure(s, cmd.OrgId, cmd.Level, cmd.MaxAutoTier, cmd.RiskTolerance);
                return CommandResult.Success;
            });
            session.Commands.Register<RespondToProposalCommand>(DelegationActions.Respond);
            session.Systems.Add("delegation", session.Clock.TickLength, Run);
        }

        /// <summary>Also the entry point for seeding a setting from data or scripts. Level Off removes the setting.</summary>
        public static void Configure(GameSession session, int orgId, DelegationLevel level, OperationTier maxAutoTier, float riskTolerance)
        {
            var data = session.Data.Delegation;
            if (level == DelegationLevel.Off || !session.Data.Organizations.TryGet(orgId, out Organization org)) { data.Settings.Remove(orgId); return; }

            float risk = riskTolerance < 0f ? 0f : riskTolerance > 1f ? 1f : riskTolerance;
            if (data.Settings.Contains(orgId))
            {
                data.Settings.Modify(orgId, (ref DelegationSetting x) => { x.Level = level; x.MaxAutoTier = maxAutoTier; x.RiskTolerance = risk; });
                return;
            }

            var setting = new DelegationSetting { Id = orgId, Level = level, MaxAutoTier = maxAutoTier, RiskTolerance = risk };
            int next = session.Tick + data.CadenceFor(org).TicksUntilNextReview(session, org, setting);
            setting.NextReviewTick = next;
            data.Settings.Add(setting);
            data.Reviews.Add((next, orgId));
        }

        /// <summary>Names organizations whose Behavior is not in the catalog (they run on the defaults). Call after both are loaded.</summary>
        public static System.Collections.Generic.List<string> CheckBehaviors(GameSession session)
        {
            var problems = new System.Collections.Generic.List<string>();
            var orgs = session.Data.Organizations;
            for (int i = 0; i < orgs.Count; i++)
            {
                Organization o = orgs.At(i);
                if (!string.IsNullOrEmpty(o.Behavior) && !session.Data.Delegation.Behaviors.TryGet(o.Behavior, out _))
                    problems.Add("Organization '" + o.Name + "' names unknown behavior '" + o.Behavior + "'");
            }
            return problems;
        }

        /// <summary>Recreates the work lists from the tables. Call it after loading settings or proposals from a save or seed.</summary>
        public static void RebuildSchedule(GameSession session)
        {
            var data = session.Data.Delegation;
            data.Reviews.Clear(); data.Expiries.Clear();
            for (int i = 0; i < data.Settings.Count; i++) { var s = data.Settings.At(i); data.Reviews.Add((s.NextReviewTick, s.Id)); }
            for (int i = 0; i < data.Proposals.Count; i++) { var p = data.Proposals.At(i); data.Expiries.Add((p.ExpiresTick, p.Id)); }
        }

        // ---- Tick -------------------------------------------------------------------------

        private static void Run(GameSession session)
        {
            var data = session.Data.Delegation;
            int tick = session.Tick;

            while (data.Expiries.Count > 0 && data.Expiries.Min.Tick <= tick)
            {
                var e = data.Expiries.Min;
                data.Expiries.Remove(e);
                DelegationActions.Lapse(session, e.ProposalId);
            }
            while (data.Reviews.Count > 0 && data.Reviews.Min.Tick <= tick)
            {
                var r = data.Reviews.Min;
                data.Reviews.Remove(r);
                // A stale entry (setting removed, or removed and re-added since) is just dropped.
                if (data.Settings.TryGet(r.OrgId, out DelegationSetting setting) && setting.NextReviewTick == r.Tick)
                    Review(session, setting);
            }
        }

        // One organization's look at what it should be doing. Each step is a question put to a replaceable piece.
        private static void Review(GameSession session, DelegationSetting setting)
        {
            var data = session.Data.Delegation;
            int orgId = setting.Id;
            if (!session.Data.Organizations.TryGet(orgId, out Organization org)) return;

            // When: book the next look first, so every path below is covered.
            int next = session.Tick + data.CadenceFor(org).TicksUntilNextReview(session, org, setting);
            data.Settings.Modify(orgId, (ref DelegationSetting x) => { x.NextReviewTick = next; });
            data.Reviews.Add((next, orgId));

            PlayerId ownerId = session.Ownership.GetOwner(EntityId.Organization(orgId));
            Player owner = ownerId.IsValid ? session.GetPlayer(ownerId) : null;
            var log = session.Data.Operations.Log;

            if (Verbose && log != null) log("[Delegation] reviewing " + org.Name + " (tick " + session.Tick + ")");

            if (owner == null) { if (log != null) log("[Delegation] " + org.Name + ": no owner"); return; }   // nobody to answer to

            // How much: busy organizations do not look for more.
            int active = ActiveOperations(session, orgId);
            if (active >= data.LimitsFor(org).MaxActiveOperations(session, org))
            {
                if (log != null) log("[Delegation] " + org.Name + ": busy (" + active + " active)");
                return;
            }

            // What, then whether.
            if (!data.HeuristicFor(org).TryPropose(session, org, owner, setting, out ProposedOperation proposal))
            {
                if (log != null) log("[Delegation] " + org.Name + ": nothing to suggest (roles " + org.Roles + ")");
                return;
            }
            float risk = DelegationRisk.Of(proposal.Template);

            switch (data.PolicyFor(org).Decide(session, org, owner, setting, proposal, risk))
            {
                case DelegationDecision.Start:
                    DelegationActions.Start(session, org, owner, proposal);
                    break;
                case DelegationDecision.Propose:
                    if (DelegationActions.OpenProposals(data, orgId) < data.LimitsFor(org).MaxOpenProposals(session, org))
                        DelegationActions.Propose(session, org, owner, proposal, risk);
                    else if (log != null) log("[Delegation] " + org.Name + ": too many open proposals");
                    break;
            }
        }

        // Linear over the operations table: fine while it is small. Pruning finished operations keeps it so.
        private static int ActiveOperations(GameSession session, int orgId)
        {
            var table = session.Data.Operations.Operations;
            int count = 0;
            for (int i = 0; i < table.Count; i++)
            {
                Operation o = table.At(i);
                if (o.ExecutorOrgId == orgId && o.State != OperationState.Resolved && o.State != OperationState.Cancelled) count++;
            }
            return count;
        }
    }
}
