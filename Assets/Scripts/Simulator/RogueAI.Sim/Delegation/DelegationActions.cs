using System;

namespace RogueAI.Sim
{
    /// <summary>
    /// What happens once a decision is made: starting an operation, opening a proposal, answering or
    /// lapsing one. No judgement lives here, only the effects, so rules can change without touching it.
    /// </summary>
    internal static class DelegationActions
    {
        /// <summary>
        /// Files the operation request for an organization's suggestion. When the executor is another
        /// organization this is a request TO it (origin Requested): it answers by its own evaluation, which is
        /// how an organization gets something done that it is not authorized to do itself.
        /// </summary>
        public static bool Submit(GameSession session, PlayerId owner, int orgId, int executorOrgId, OperationTemplate template,
                                  EntityId target, bool autoExecute, out string error)
        {
            int executor = executorOrgId != 0 ? executorOrgId : orgId;
            OperationOrigin origin = executor == orgId ? OperationOrigin.SelfInitiated : OperationOrigin.Requested;
            return OperationSystem.CreateRequest(session, owner, template.Key, orgId, executor, target, autoExecute && !template.RequiresPlayer, origin, out error);
        }

        /// <summary>Starts it without asking, and tells the owner.</summary>
        public static void Start(GameSession session, Organization org, Player owner, ProposedOperation p)
        {
            if (!Submit(session, owner.Id, org.Id, p.ExecutorOrgId, p.Template, p.Target, true, out _)) return;
            
            session.Data.Operations.Log?.Invoke("[Delegation] " + owner.Name + ": " + org.Name + " started " + p.Template.Name + " -> " + p.Target);

            session.Notify(owner, "delegation", org.Name + " started " + p.Template.Name, p.Reason, p.Target, false, NotificationSeverity.Info);
        }

        /// <summary>Puts it in the owner's inbox, waiting for Approve or Decline.</summary>
        public static void Propose(GameSession session, Organization org, Player owner, ProposedOperation p, float risk)
        {
            var data = session.Data.Delegation;
            int id = data.NextProposalId++;
            int expires = session.Tick + Math.Max(1, session.Clock.TicksFor(TimeSpan.FromDays(data.ProposalLifetimeDays)));
            string body = p.Reason + "\nRisk " + (int)(risk * 100f) + "%. Approve to start it, or decline to drop it.";
            GameNotification n = session.Notify(owner, "proposal", org.Name + " proposes: " + p.Template.Name, body,
                                                p.Target, true, NotificationSeverity.Notice, id);
            data.Proposals.Add(new DelegationProposal
            {
                Id = id, OrgId = org.Id, ExecutorOrgId = p.ExecutorOrgId, Player = owner.Id, TemplateKey = p.Template.Key, Target = p.Target,
                NotificationId = n.Id, ExpiresTick = expires,
            });
            data.Expiries.Add((expires, id));
        }

        public static int OpenProposals(DelegationData data, int orgId)
        {
            int count = 0;
            for (int i = 0; i < data.Proposals.Count; i++) if (data.Proposals.At(i).OrgId == orgId) count++;
            return count;
        }

        /// <summary>The owner's answer, from RespondToProposalCommand.</summary>
        public static CommandResult Respond(GameSession session, Player player, RespondToProposalCommand cmd)
        {
            var data = session.Data.Delegation;

            GameNotification note = null;
            foreach (var n in player.Inbox) if (n.Id == cmd.NotificationId) { note = n; break; }
            if (note == null || note.Kind != "proposal") return CommandResult.Fail("No such proposal");
            if (note.Resolved) return CommandResult.Fail("That proposal was already answered");
            if (!data.Proposals.TryGet(note.Reference, out DelegationProposal proposal) || proposal.Player != player.Id)
                return CommandResult.Fail("That proposal is no longer open");

            if (cmd.Approve)
            {
                if (!session.Data.Operations.Templates.TryGet(proposal.TemplateKey, out OperationTemplate template))
                    return CommandResult.Fail("That operation no longer exists");
                // Approving authorizes the whole operation, unless the template insists the player pulls the trigger.
                if (!Submit(session, player.Id, proposal.OrgId, proposal.ExecutorOrgId, template, proposal.Target, true, out string error))
                    return CommandResult.Fail(error);
            }

            data.Proposals.Remove(proposal.Id);            // its expiry entry drains harmlessly
            note.Resolved = true; note.Read = true;
            session.RaiseInboxChanged(player);
            return CommandResult.Success;
        }

        /// <summary>No answer in time: the proposal is withdrawn and its message marked answered.</summary>
        public static void Lapse(GameSession session, int proposalId)
        {
            var data = session.Data.Delegation;
            if (!data.Proposals.TryGet(proposalId, out DelegationProposal proposal)) return;   // answered already
            data.Proposals.Remove(proposalId);
            Player player = session.GetPlayer(proposal.Player);
            if (player == null) return;
            foreach (var n in player.Inbox)
            {
                if (n.Id != proposal.NotificationId) continue;
                n.Resolved = true;
                n.Body += "\n(No answer: the proposal lapsed.)";
                session.RaiseInboxChanged(player);
                break;
            }
        }
    }
}
