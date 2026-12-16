using System;
using System.Collections.Generic;

namespace RogueAI.Sim
{
    /// <summary>
    /// One operation, from the moment a request is accepted until it is
    /// resolved or cancelled. Finished rows stay for a while so the window can
    /// show history, then OperationPruning deletes the oldest ones.
    /// Only the operation system and its commands change them.
    /// </summary>
    public struct Operation : IHasId
    {
        public int Id { get; internal set; }
        public string TemplateKey { get; internal set; }
        public OperationCategory Category { get; internal set; }   // copied from the template
        public OperationTier Tier { get; internal set; }

        public PlayerId Issuer { get; internal set; }              // the player it is for
        public int RequesterOrgId { get; internal set; }           // 0 = the player directly
        public int ExecutorOrgId { get; internal set; }            // the organization carrying it out
        public EntityId Target { get; internal set; }
        public OperationOrigin Origin { get; internal set; }
        public bool AutoExecute { get; internal set; }             // execute as soon as ready, holding no slot

        public OperationState State { get; internal set; }
        public StallReason Stall { get; internal set; }
        public int MilestonesPaid { get; internal set; }           // provisioned
        public int MilestonesDone { get; internal set; }           // provisioned and worked
        public int StageEndTick { get; internal set; }             // when the current stage's work finishes

        public int CreatedTick { get; internal set; }
        public int ReadyTick { get; internal set; }
        public int ExecuteTick { get; internal set; }
        public int ResolvedTick { get; internal set; }             // when it finished: resolved or cancelled
        public OperationOutcome Outcome { get; internal set; }

        public PlayerMask KnownBy { get; internal set; }           // who can see it. Organization-run operations may stay hidden

        // Placeholders for the risk and information layer. Nothing reads or writes these yet.
        public float PerceivedSuccess { get; internal set; }
        public float Risk { get; internal set; }
        public float Collateral { get; internal set; }
        public float Casualties { get; internal set; }
    }

    /// <summary>
    /// A request for an organization to carry out an operation. A player's own
    /// order to their own organization is a request that is accepted at once;
    /// another organization's request waits for the executor's evaluation.
    /// </summary>
    public struct OperationRequest : IHasId
    {
        public int Id { get; internal set; }
        public string TemplateKey { get; internal set; }
        public PlayerId Issuer { get; internal set; }
        public int RequesterOrgId { get; internal set; }           // 0 = the player directly
        public int ExecutorOrgId { get; internal set; }
        public EntityId Target { get; internal set; }
        public OperationOrigin Origin { get; internal set; }
        public bool AutoExecute { get; internal set; }
        public RequestStatus Status { get; internal set; }
        public int CreatedTick { get; internal set; }
        public int ExpiresTick { get; internal set; }
        public int OperationId { get; internal set; }              // set when accepted
    }

    public delegate void OperationEffectHandler(GameSession session, Operation operation, OperationEffectDef effect);

    /// <summary>Everything about operations in the data layer: session.Data.Operations.</summary>
    public sealed class OperationData
    {
        private readonly System.Collections.Generic.Dictionary<string, OperationEffectHandler> _effects =
            new System.Collections.Generic.Dictionary<string, OperationEffectHandler>(StringComparer.Ordinal);

        public OperationCatalog Templates { get; } = new OperationCatalog();
        public Table<Operation> Operations { get; } = new Table<Operation>();
        public Table<OperationRequest> Requests { get; } = new Table<OperationRequest>();

        /// <summary>How many operations an organization may hold at once. Unlimited until a formula replaces it.</summary>
        public ISlotPolicy Slots { get; set; } = new UnlimitedSlots();

        /// <summary>Where operation costs are drawn from. Unlimited until a real stockpile replaces it.</summary>
        public IStockpile Stockpile { get; set; } = new UnlimitedStockpile();

        /// <summary>Decides whether an organization accepts a request. Replace it to add optimism, drift and so on.</summary>
        public IRequestEvaluator Evaluator { get; set; } = new BasicRequestEvaluator();

        /// <summary>How many finished operations (resolved or cancelled) each player keeps. The oldest beyond this are deleted daily.</summary>
        public int MaxFinishedPerPlayer { get; set; } = 20;

        /// <summary>Answered requests (accepted, declined, expired, cancelled) are deleted after this many days.</summary>
        public int RequestRetentionDays { get; set; } = 7;

        private readonly List<Func<Operation, bool>> _retainers = new List<Func<Operation, bool>>();

        /// <summary>
        /// Keep a finished operation's row for as long as the function returns true (it is also left out of the per-player count).
        /// Detection uses this to keep an operation while something can still trace it. The function must be cheap and deterministic.
        /// </summary>
        public void AddRetainer(Func<Operation, bool> keep) { if (keep != null) _retainers.Add(keep); }

        internal bool IsRetained(Operation operation)
        {
            for (int i = 0; i < _retainers.Count; i++)
                if (_retainers[i](operation)) return true;
            return false;
        }

        /// <summary>Optional text log (the host can point it at Debug.Log).</summary>
        public Action<string> Log { get; set; }

        /// <summary>Raised inside the tick when an operation resolves. The detection system will listen here.</summary>
        public event Action<Operation> Resolved;

        // ---- Work lists. The operation system looks only at these each tick, never at every row.
        // They are derived from the tables (OperationSystem.RebuildSchedule recreates them),
        // and sorted so the order of work is identical on every machine.

        /// <summary>Stage-end ticks of operations that are being worked: (tick, operation id).</summary>
        internal readonly SortedSet<(int Tick, int OperationId)> Due = new SortedSet<(int, int)>();
        /// <summary>Preparing operations with no end time: new ones, and ones stalled on resources or a slot. Retried every tick.</summary>
        internal readonly SortedSet<int> Waiting = new SortedSet<int>();
        /// <summary>Operations that will resolve on the next tick.</summary>
        internal readonly SortedSet<int> Executing = new SortedSet<int>();
        /// <summary>Requests that have not been answered.</summary>
        internal readonly SortedSet<int> PendingRequests = new SortedSet<int>();
        internal readonly SortedSet<int> Scratch = new SortedSet<int>();

        internal int NextOperationId = 1;
        internal int NextRequestId = 1;
        internal void RaiseResolved(Operation operation) => Resolved?.Invoke(operation);

        /// <summary>Operations that are ready and waiting (held) for this organization at this tier.</summary>
        public int SlotsInUse(int organizationId, OperationTier tier)
        {
            int used = 0;
            for (int i = 0; i < Operations.Count; i++)
            {
                Operation op = Operations.At(i);
                if (op.State == OperationState.Ready && op.ExecutorOrgId == organizationId && op.Tier == tier) used++;
            }
            return used;
        }

        public void RegisterEffect(string kind, OperationEffectHandler handler) => _effects[kind] = handler;
        internal bool TryGetEffect(string kind, out OperationEffectHandler handler) => _effects.TryGetValue(kind ?? "", out handler);
    }
}
