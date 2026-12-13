using System.Collections.Generic;

namespace RogueAI.Sim
{
    /// <summary>
    /// How much an organization may do without being told. Off: nothing, it only does what it is ordered.
    /// Ask: it notices what is needed and proposes it in your inbox. Auto: it starts low-risk work by itself
    /// (what the policy allows) and asks about the rest.
    /// </summary>
    public enum DelegationLevel { Off, Ask, Auto }

    /// <summary>
    /// One organization's delegation configuration. A row exists only while the level is not Off, so
    /// organizations nobody has configured cost nothing. Id is the organization's id.
    /// </summary>
    public struct DelegationSetting : IHasId
    {
        public int Id { get; internal set; }
        public DelegationLevel Level { get; internal set; }
        public OperationTier MaxAutoTier { get; internal set; }   // the default policy never starts anything above this
        public float RiskTolerance { get; internal set; }         // 0..1: the default policy never starts anything riskier (see DelegationRisk)
        public int NextReviewTick { get; internal set; }          // when the organization next looks for work
    }

    /// <summary>
    /// A suggestion waiting in a player's inbox. Removed as soon as it is answered or lapses,
    /// so the table holds only open proposals.
    /// </summary>
    public struct DelegationProposal : IHasId
    {
        public int Id { get; internal set; }
        public int OrgId { get; internal set; }                  // the organization that wants it
        public int ExecutorOrgId { get; internal set; }          // the one that would do it (== OrgId when it does it itself)
        public PlayerId Player { get; internal set; }
        public string TemplateKey { get; internal set; }
        public EntityId Target { get; internal set; }
        public int NotificationId { get; internal set; }
        public int ExpiresTick { get; internal set; }
    }

    /// <summary>What a heuristic suggests.</summary>
    public struct ProposedOperation
    {
        public OperationTemplate Template;
        public EntityId Target;
        /// <summary>Who would carry it out. 0 = the proposing organization itself. Another organization means "ask it to": the request goes to that organization to accept or decline.</summary>
        public int ExecutorOrgId;
        public string Reason;      // one line for the inbox: why the organization wants this
    }

    public enum DelegationDecision
    {
        Drop,       // do nothing this time
        Propose,    // put it in the owner's inbox
        Start,      // go ahead without asking
    }

    // ---- The pieces of one review. Each answers one question and can be replaced on its own. ------------

    /// <summary>WHEN: how long until this organization next looks for work. Size, drift and so on belong here.</summary>
    public interface IReviewCadence
    {
        int TicksUntilNextReview(GameSession session, Organization org, DelegationSetting setting);
    }

    /// <summary>HOW MUCH: how many things an organization may have going at once.</summary>
    public interface IDelegationLimits
    {
        int MaxActiveOperations(GameSession session, Organization org);
        int MaxOpenProposals(GameSession session, Organization org);
    }

    /// <summary>
    /// WHAT: "what does this organization think it needs to do right now?" Return false when it has nothing.
    /// Must draw randomness only from session.Random, and stay cheap: it runs inside the tick.
    /// </summary>
    public interface IDelegationHeuristic
    {
        bool TryPropose(GameSession session, Organization org, Player owner, DelegationSetting setting, out ProposedOperation proposal);
    }

    /// <summary>
    /// WHETHER to ask: given a suggestion and its risk, start it, put it in the inbox, or drop it.
    /// How badly the organization wants it, and drift, will plug in here.
    /// </summary>
    public interface IDelegationPolicy
    {
        DelegationDecision Decide(GameSession session, Organization org, Player owner, DelegationSetting setting, ProposedOperation proposal, float risk);
    }

    /// <summary>Everything about delegation in the data layer: session.Data.Delegation.</summary>
    public sealed class DelegationData
    {
        public Table<DelegationSetting> Settings { get; } = new Table<DelegationSetting>();
        public Table<DelegationProposal> Proposals { get; } = new Table<DelegationProposal>();

        /// <summary>Named characters organizations can be given (Organization.Behavior).</summary>
        public BehaviorCatalog Behaviors { get; } = new BehaviorCatalog();

        // The global pieces. An organization's behavior may override any of them; see the *For methods.
        public IReviewCadence Cadence { get; set; } = new DefaultReviewCadence();
        public IDelegationLimits Limits { get; set; } = new DefaultDelegationLimits();
        public IDelegationHeuristic Heuristic { get; set; } = new BasicDelegationHeuristic();
        public IDelegationPolicy Policy { get; set; } = new DefaultDelegationPolicy();

        // Numbers the default pieces read. A replacement piece is free to ignore them.
        /// <summary>Average days between an organization's reviews. The actual gap is random, from half to one and a half times this.</summary>
        public double ReviewMeanDays { get; set; } = 4;
        public int MaxPendingProposalsPerOrg { get; set; } = 2;
        public int MaxActiveOperationsPerOrg { get; set; } = 2;
        public double ProposalLifetimeDays { get; set; } = 5;

        /// <summary>The behavior this organization was given, or null for the global defaults (also when the name is unknown).</summary>
        public OrgBehavior BehaviorOf(Organization org) => Behaviors.TryGet(org.Behavior, out OrgBehavior b) ? b : null;

        public IReviewCadence CadenceFor(Organization org) => BehaviorOf(org)?.Cadence ?? Cadence;
        public IDelegationLimits LimitsFor(Organization org) => BehaviorOf(org)?.Limits ?? Limits;
        public IDelegationHeuristic HeuristicFor(Organization org) => BehaviorOf(org)?.Heuristic ?? Heuristic;
        public IDelegationPolicy PolicyFor(Organization org) => BehaviorOf(org)?.Policy ?? Policy;

        // Work lists, derived from the tables (DelegationSystem.RebuildSchedule recreates them).
        internal readonly SortedSet<(int Tick, int OrgId)> Reviews = new SortedSet<(int, int)>();
        internal readonly SortedSet<(int Tick, int ProposalId)> Expiries = new SortedSet<(int, int)>();
        internal int NextProposalId = 1;
    }
}
