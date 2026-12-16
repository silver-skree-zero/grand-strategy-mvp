using System;
using System.Collections.Generic;

namespace RogueAI.Sim
{
    /// <summary>Everything the operations window needs to draw one operation, with no formatting.</summary>
    public readonly struct OperationProgress
    {
        public readonly OperationTemplate Template;
        public readonly int StagesDone;
        public readonly int StagesTotal;
        public readonly int TicksToStageEnd;     // 0 when no stage is being worked
        public readonly int SlotsUsed;           // of the executor's slots for this tier
        public readonly int SlotsTotal;          // int.MaxValue = unlimited

        public OperationProgress(OperationTemplate template, int done, int total, int ticksToStageEnd, int slotsUsed, int slotsTotal)
        { Template = template; StagesDone = done; StagesTotal = total; TicksToStageEnd = ticksToStageEnd; SlotsUsed = slotsUsed; SlotsTotal = slotsTotal; }
    }

    /// <summary>
    /// The UI's window into operations. It answers what a viewer may see
    /// (their organizations, the operations they know about, their requests) and
    /// raises one Changed event when anything underneath moves.
    ///
    /// Changed fires inside ticks and commands. Handlers should only set a dirty
    /// flag and redraw on the UI's own timer, as the other presenters do.
    /// Failures to create, execute or cancel come back through the command's
    /// CommandResult (HumanController.CommandResolved) with a reason to show.
    /// Dispose when the window closes.
    /// </summary>
    public sealed class OperationsView : IDisposable
    {
        private readonly GameSession _session;
        private bool _disposed;

        public event Action Changed;

        public OperationsView(GameSession session)
        {
            _session = session;
            var data = session.Data.Operations;
            data.Operations.Added += OnRow; data.Operations.Changed += OnRow; data.Operations.Removed += OnRow;
            data.Requests.Added += OnRow; data.Requests.Changed += OnRow; data.Requests.Removed += OnRow;
            session.Ownership.Changed += OnOwnership;
            session.TickCompleted += OnTick;     // organization pools change during ticks
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            var data = _session.Data.Operations;
            data.Operations.Added -= OnRow; data.Operations.Changed -= OnRow; data.Operations.Removed -= OnRow;
            data.Requests.Added -= OnRow; data.Requests.Changed -= OnRow; data.Requests.Removed -= OnRow;
            _session.Ownership.Changed -= OnOwnership;
            _session.TickCompleted -= OnTick;
        }

        private void OnRow(int id) => Changed?.Invoke();
        private void OnOwnership(EntityId e, PlayerId a, PlayerId b, PlayerId c, PlayerId d) => Changed?.Invoke();
        private void OnTick(int tick) => Changed?.Invoke();

        /// <summary>Organizations the viewer owns: the left pane.</summary>
        public void GetOrganizations(Player viewer, List<Organization> results)
        {
            results.Clear();
            var orgs = _session.Data.Organizations;
            for (int i = 0; i < orgs.Count; i++)
            {
                Organization org = orgs.At(i);
                if (_session.Ownership.GetOwner(EntityId.Organization(org.Id)) == viewer.Id) results.Add(org);
            }
        }

        /// <summary>Operations the viewer can see, for one executing organization (0 = all), in id order (oldest first). Hidden organization-run operations are left out.</summary>
        public void GetOperations(Player viewer, int executorOrgId, List<Operation> results)
        {
            results.Clear();
            var ops = _session.Data.Operations.Operations;
            for (int i = 0; i < ops.Count; i++)
            {
                Operation op = ops.At(i);
                if (!op.KnownBy.Contains(viewer.Id)) continue;
                if (executorOrgId != 0 && op.ExecutorOrgId != executorOrgId) continue;
                results.Add(op);
            }
            results.Sort(ById);      // pruning removes rows by swapping, so the table's own order is not stable
        }

        private static readonly Comparison<Operation> ById = (a, b) => a.Id.CompareTo(b.Id);

        /// <summary>Requests the viewer made.</summary>
        public void GetRequests(Player viewer, List<OperationRequest> results)
        {
            results.Clear();
            var requests = _session.Data.Operations.Requests;
            for (int i = 0; i < requests.Count; i++)
            {
                OperationRequest r = requests.At(i);
                if (r.Issuer == viewer.Id) results.Add(r);
            }
        }

        /// <summary>Slots an organization has at a tier. int.MaxValue means unlimited (show it as such).</summary>
        public int SlotsTotal(int organizationId, OperationTier tier)
            => _session.Data.Operations.Slots.SlotsFor(_session, organizationId, tier);

        /// <summary>Templates the viewer's faction may use, for the create dialog.</summary>
        public void GetTemplates(Player viewer, List<OperationTemplate> results)
        {
            results.Clear();
            foreach (var t in _session.Data.Operations.Templates.Templates)
                if (t.AllowsFaction(viewer.Faction)) results.Add(t);
        }

        public OperationProgress Describe(Operation op)
        {
            var data = _session.Data.Operations;
            data.Templates.TryGet(op.TemplateKey, out OperationTemplate template);
            int total = template != null ? template.Milestones.Count : 0;
            int ticksLeft = op.State == OperationState.Preparing && op.MilestonesPaid > op.MilestonesDone
                ? Math.Max(0, op.StageEndTick - _session.Tick)
                : 0;
            return new OperationProgress(template, op.MilestonesDone, total, ticksLeft,
                                         data.SlotsInUse(op.ExecutorOrgId, op.Tier), data.Slots.SlotsFor(_session, op.ExecutorOrgId, op.Tier));
        }
    }
}
