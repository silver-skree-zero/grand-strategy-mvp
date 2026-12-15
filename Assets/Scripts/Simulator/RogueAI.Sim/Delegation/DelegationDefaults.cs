using System;

namespace RogueAI.Sim
{
    /// <summary>Random gap around DelegationData.ReviewMeanDays, the same for every organization.</summary>
    public sealed class DefaultReviewCadence : IReviewCadence
    {
        public int TicksUntilNextReview(GameSession session, Organization org, DelegationSetting setting)
        {
            double days = session.Data.Delegation.ReviewMeanDays * (0.5 + session.Random.NextDouble());
            return Math.Max(1, session.Clock.TicksFor(TimeSpan.FromDays(days)));
        }
    }

    /// <summary>The same two caps for every organization (read from DelegationData).</summary>
    public sealed class DefaultDelegationLimits : IDelegationLimits
    {
        public int MaxActiveOperations(GameSession session, Organization org) => session.Data.Delegation.MaxActiveOperationsPerOrg;
        public int MaxOpenProposals(GameSession session, Organization org) => session.Data.Delegation.MaxPendingProposalsPerOrg;
    }

    /// <summary>
    /// The player's configuration decides: Auto starts what is within its tier and risk limits (and does not
    /// insist on the player), everything else is proposed. Drops what its executor could not afford to start.
    /// </summary>
    public sealed class DefaultDelegationPolicy : IDelegationPolicy
    {
        public DelegationDecision Decide(GameSession session, Organization org, Player owner, DelegationSetting setting, ProposedOperation proposal, float risk)
        {
            // Do not suggest what could not even be started: it would only sit stalled.
            int executor = proposal.ExecutorOrgId != 0 ? proposal.ExecutorOrgId : org.Id;
            var firstStage = proposal.Template.Milestones[0].cost;
            if (!session.Data.Operations.Stockpile.CanAfford(session, executor, firstStage))
            {
                var log = session.Data.Operations.Log;
                if (log != null)
                    log("[Delegation] " + org.Name + " dropped " + proposal.Template.Name + ": " + (ResourceStockpile.WhyNot(session, executor, firstStage) ?? "cannot afford it"));
                return DelegationDecision.Drop;
            }

            bool auto = setting.Level == DelegationLevel.Auto
                        && !proposal.Template.RequiresPlayer
                        && proposal.Template.Tier <= setting.MaxAutoTier
                        && risk <= setting.RiskTolerance;
            return auto ? DelegationDecision.Start : DelegationDecision.Propose;
        }
    }

    /// <summary>How risky a template is, 0..1. Noise (how detectable), chance of failure and tier all count. A stand-in until detection exists.</summary>
    public static class DelegationRisk
    {
        public static float Of(OperationTemplate t)
        {
            float tier = t.Tier == OperationTier.Minor ? 0f : t.Tier == OperationTier.Major ? 0.15f : 0.3f;
            float risk = 0.45f * Clamp01(t.Noise) + 0.35f * (1f - Clamp01(t.BaseSuccess)) + tier;
            return Clamp01(risk);
        }
        private static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
    }
}
