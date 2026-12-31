using System;
using System.Collections.Generic;

namespace RogueAI.Sim
{
    public enum RequestDecision { Wait, Accept, Decline }

    /// <summary>
    /// How an organization judges a request. This is where internal dynamics
    /// (optimism, drift, compliance, risk appetite) will plug in. Set
    /// session.Data.Operations.Evaluator to replace the default.
    /// </summary>
    public interface IRequestEvaluator
    {
        RequestDecision Evaluate(GameSession session, OperationRequest request, OperationTemplate template, out string reason);
    }

    /// <summary>Stand-in rule: accept if the executor can ever hold an operation of that tier and can afford the first milestone. Decline if it never can; wait if it is only short of resources.</summary>
    public sealed class BasicRequestEvaluator : IRequestEvaluator
    {
        public RequestDecision Evaluate(GameSession session, OperationRequest request, OperationTemplate template, out string reason)
        {
            var data = session.Data.Operations;
            reason = null;

            if (data.Slots.SlotsFor(session, request.ExecutorOrgId, template.Tier) <= 0)
            { reason = "it cannot run " + template.Tier + " operations"; return RequestDecision.Decline; }

            if (!data.Stockpile.CanAfford(session, request.ExecutorOrgId, template.Milestones[0].cost))
            { reason = "it is short of resources"; return RequestDecision.Wait; }

            return RequestDecision.Accept;
        }
    }

    /// <summary>
    /// The operation pipeline, shared by the player, other organizations and (later)
    /// organizations acting on their own:
    ///
    ///   request -> accepted -> operation: Preparing (milestones: provision, then work)
    ///           -> Ready (holds a slot) -> Executing -> Resolved
    ///
    /// Each tick, in order: resolve what was executed last tick, evaluate pending
    /// requests, advance preparation. Everything here is deterministic given
    /// session.Random.
    /// </summary>
    public static class OperationSystem
    {
        /// <summary>Call once when the session is created, after Data and Commands exist.</summary>
        public static void Register(GameSession session)
        {
            var data = session.Data.Operations;

            // Built-in effects. Register more with data.RegisterEffect(kind, handler).
            data.RegisterEffect("notify", (s, op, e) =>
            {
                Player p = s.GetPlayer(op.Issuer);
                if (p != null) s.Notify(p, "operation", "Operation result", e.id);
            });
            data.RegisterEffect("adjustResource", (s, op, e) => s.GetPlayer(op.Issuer)?.Resources.Add(e.id, e.amount));
            data.RegisterEffect("adjustStat", (s, op, e) => s.GetPlayer(op.Issuer)?.Stats.Add(e.id, e.amount));

            OperationCommands.Register(session.Commands);
            session.Systems.Add("operations", session.Clock.TickLength, Run);
            OperationPruning.Register(session);
            TraceSystem.Register(session);
            DetectionSystem.Register(session);
        }

        private static void Run(GameSession session)
        {
            ResolveExecuting(session);
            EvaluateRequests(session);
            AdvancePreparation(session);
        }

        // ---- Creating ---------------------------------------------------------------

        /// <summary>
        /// Validates and records a request. A player's order to an organization they
        /// own is accepted immediately; anything else waits for the executor.
        /// </summary>
        public static bool CreateRequest(GameSession session, PlayerId issuer, string templateKey, int requesterOrgId, int executorOrgId,
                                         EntityId target, bool autoExecute, OperationOrigin origin, out string error)
        {
            error = null;
            var data = session.Data;
            var ops = data.Operations;

            if (!ops.Templates.TryGet(templateKey, out OperationTemplate template)) { error = "Unknown operation \"" + templateKey + "\""; return false; }
            Player player = session.GetPlayer(issuer);
            if (player == null) { error = "No such player"; return false; }
            if (!template.AllowsFaction(player.Faction)) { error = player.Faction + " cannot run " + template.Name; return false; }
            if (!data.Organizations.Contains(executorOrgId)) { error = "No such organization"; return false; }
            if (requesterOrgId != 0 && !data.Organizations.Contains(requesterOrgId)) { error = "No such requesting organization"; return false; }
            if (target.Kind != template.TargetKind || !TargetExists(data, target)) { error = template.Name + " needs a " + template.TargetKind + " target"; return false; }
            if (autoExecute && template.RequiresPlayer) { error = template.Name + " needs the player's approval to execute"; return false; }

            if (origin == OperationOrigin.Player)
            {
                // You may order your own organization, or have one you own make a request of another.
                int controlling = requesterOrgId != 0 ? requesterOrgId : executorOrgId;
                if (session.Ownership.GetOwner(EntityId.Organization(controlling)) != issuer)
                { error = "You do not control that organization"; return false; }
            }

            if (!data.Cells.CanOperate(executorOrgId, origin == OperationOrigin.Player, out error)) return false;
            int tick = session.Tick;
            var request = new OperationRequest
            {
                Id = ops.NextRequestId++,
                TemplateKey = templateKey,
                Issuer = issuer,
                RequesterOrgId = requesterOrgId,
                ExecutorOrgId = executorOrgId,
                Target = target,
                Origin = origin,
                AutoExecute = autoExecute,
                Status = RequestStatus.Pending,
                CreatedTick = tick,
                ExpiresTick = tick + session.Clock.TicksFor(TimeSpan.FromDays(7)),
            };
            ops.Requests.Add(request);
            ops.PendingRequests.Add(request.Id);

            // Immediate: your own order to your own organization, or an organization acting for itself. Anything else waits for the executor.
            if ((origin == OperationOrigin.Player && requesterOrgId == 0) || (origin == OperationOrigin.SelfInitiated && requesterOrgId == executorOrgId))
                Accept(session, request.Id);
            return true;
        }

        private static bool TargetExists(GameData data, EntityId target)
        {
            switch (target.Kind)
            {
                case EntityKind.Region: return data.Regions.Contains(target.Value);
                case EntityKind.Organization: return data.Organizations.Contains(target.Value);
                case EntityKind.Asset: return data.Assets.Contains(target.Value);
                default: return false;
            }
        }

        private static void Accept(GameSession session, int requestId)
        {
            var data = session.Data.Operations;
            if (!data.Requests.TryGet(requestId, out OperationRequest request)) return;
            if (!data.Templates.TryGet(request.TemplateKey, out OperationTemplate template)) return;

            PlayerMask known = PlayerMask.Of(request.Issuer);
            PlayerId executorOwner = session.Ownership.GetOwner(EntityId.Organization(request.ExecutorOrgId));
            if (executorOwner.IsValid) known = known.With(executorOwner);

            var operation = new Operation
            {
                Id = data.NextOperationId++,
                TemplateKey = request.TemplateKey,
                Category = template.Category,
                Tier = template.Tier,
                Issuer = request.Issuer,
                RequesterOrgId = request.RequesterOrgId,
                ExecutorOrgId = request.ExecutorOrgId,
                Target = request.Target,
                Origin = request.Origin,
                AutoExecute = request.AutoExecute,
                State = OperationState.Preparing,
                CreatedTick = session.Tick,
                KnownBy = known,
            };
            data.Operations.Add(operation);
            data.Waiting.Add(operation.Id);
            data.Requests.Modify(requestId, (ref OperationRequest r) => { r.Status = RequestStatus.Accepted; r.OperationId = operation.Id; });
        }

        // ---- Player actions (called by the commands) ------------------------------------

        internal static void BeginExecution(GameSession session, int operationId)
        {
            int tick = session.Tick;
            session.Data.Operations.Operations.Modify(operationId, (ref Operation o) =>
            {
                o.State = OperationState.Executing;
                o.ExecuteTick = tick;
            });
            session.Data.Operations.Executing.Add(operationId);
        }

        internal static void CancelOperation(GameSession session, Operation operation)
        {
            var data = session.Data.Operations;
            if (data.Templates.TryGet(operation.TemplateKey, out OperationTemplate template))
            {
                // Everything paid so far goes back.
                for (int i = 0; i < operation.MilestonesPaid; i++)
                    data.Stockpile.Credit(session, operation.ExecutorOrgId, template.Milestones[i].cost, onlyReturning: false);
            }
            int tick = session.Tick;
            data.Operations.Modify(operation.Id, (ref Operation o) => { o.State = OperationState.Cancelled; o.Stall = StallReason.None; o.ResolvedTick = tick; });
        }

        // ---- Per-tick steps ----------------------------------------------------------------

        private static void ResolveExecuting(GameSession session)
        {
            var data = session.Data.Operations;
            if (data.Executing.Count == 0) return;

            // Take the list first: resolving can start new work.
            var ids = new List<int>(data.Executing);
            data.Executing.Clear();
            foreach (int id in ids)
                if (data.Operations.TryGet(id, out Operation op) && op.State == OperationState.Executing) Resolve(session, op);
        }

        private static void Resolve(GameSession session, Operation op)
        {
            var data = session.Data.Operations;
            if (!data.Templates.TryGet(op.TemplateKey, out OperationTemplate template))
            {
                int cancelTick = session.Tick;
                data.Operations.Modify(op.Id, (ref Operation o) => { o.State = OperationState.Cancelled; o.ResolvedTick = cancelTick; });
                return;
            }

            bool success = session.Random.Chance(template.BaseSuccess);
            if (success)
            {
                foreach (var effect in template.Effects)
                {
                    if (data.TryGetEffect(effect.kind, out OperationEffectHandler handler)) handler(session, op, effect);
                    else data.Log?.Invoke("[Operations] " + template.Key + ": no handler for effect kind \"" + effect.kind + "\"");
                }
            }

            // People come home; consumed assets stay spent.
            for (int i = 0; i < op.MilestonesPaid; i++)
                data.Stockpile.Credit(session, op.ExecutorOrgId, template.Milestones[i].cost, onlyReturning: true);

            int tick = session.Tick;
            OperationOutcome outcome = success ? OperationOutcome.Succeeded : OperationOutcome.Failed;
            data.Operations.Modify(op.Id, (ref Operation o) =>
            {
                o.State = OperationState.Resolved;
                o.Outcome = outcome;
                o.ResolvedTick = tick;
            });

            // A failed major or strategic operation is urgent; everything else waits in the inbox.
            Tell(session, op.Issuer, "Operation " + (success ? "succeeded" : "failed"), template.Name,
                 success || template.Tier < OperationTier.Major ? NotificationSeverity.Notice : NotificationSeverity.Urgent, op.Target);

            data.Log?.Invoke("[Operations] " + (success ? "succeeded" : "failed") + ": " + template.Name + " (issuer " + op.Issuer + ", executor org " + op.ExecutorOrgId + ")");

            data.RaiseResolved(data.Operations.Get(op.Id));
        }

        private static void EvaluateRequests(GameSession session)
        {
            var data = session.Data.Operations;
            if (data.PendingRequests.Count == 0) return;

            var ids = new List<int>(data.PendingRequests);
            foreach (int id in ids)
            {
                if (data.Requests.TryGet(id, out OperationRequest request) && request.Status == RequestStatus.Pending)
                    EvaluateRequest(session, request);

                // Answered, cancelled or gone: it leaves the list.
                if (!data.Requests.TryGet(id, out OperationRequest after) || after.Status != RequestStatus.Pending)
                    data.PendingRequests.Remove(id);
            }
        }

        private static void EvaluateRequest(GameSession session, OperationRequest request)
        {
            var data = session.Data.Operations;
            var requests = data.Requests;

            if (!data.Templates.TryGet(request.TemplateKey, out OperationTemplate template))
            {
                SetStatus(requests, request.Id, RequestStatus.Declined);
                return;
            }

            if (session.Tick >= request.ExpiresTick)
            {
                SetStatus(requests, request.Id, RequestStatus.Expired);
                Tell(session, request.Issuer, "Request expired", template.Name, NotificationSeverity.Info);
                return;
            }

            switch (data.Evaluator.Evaluate(session, request, template, out string reason))
            {
                case RequestDecision.Accept:
                    Accept(session, request.Id);
                    break;
                case RequestDecision.Decline:
                    SetStatus(requests, request.Id, RequestStatus.Declined);
                    Tell(session, request.Issuer, "Request declined", template.Name + ": " + reason, NotificationSeverity.Info, request.Target);
                    break;
            }
        }

        // Works only the operations that need it this tick: stages that have finished
        // (from the due list) and operations waiting on something (retried every tick).
        private static void AdvancePreparation(GameSession session)
        {
            var data = session.Data.Operations;
            int tick = session.Tick;
            var run = data.Scratch;
            run.Clear();

            while (data.Due.Count > 0 && data.Due.Min.Tick <= tick)
            {
                var next = data.Due.Min;
                data.Due.Remove(next);
                run.Add(next.OperationId);
            }
            foreach (int id in data.Waiting) run.Add(id);
            if (run.Count == 0) return;

            foreach (int id in run)       // ascending id: the same order everywhere
            {
                Step(session, id, tick);
                Reschedule(data, id);
            }
        }

        // Decides where an operation goes next: stalled or unstarted -> retry every tick,
        // working a stage -> wake at its end tick, anything else -> off the lists.
        private static void Reschedule(OperationData data, int id)
        {
            data.Waiting.Remove(id);
            if (!data.Operations.TryGet(id, out Operation o) || o.State != OperationState.Preparing) return;

            if (o.Stall == StallReason.None && o.MilestonesPaid > o.MilestonesDone) data.Due.Add((o.StageEndTick, id));
            else data.Waiting.Add(id);
        }

        /// <summary>
        /// Recreates the work lists from the tables. Call it after loading operations
        /// from a save or seed; normal play keeps them up to date by itself.
        /// </summary>
        public static void RebuildSchedule(GameSession session)
        {
            var data = session.Data.Operations;
            data.Due.Clear(); data.Waiting.Clear(); data.Executing.Clear(); data.PendingRequests.Clear();

            for (int i = 0; i < data.Operations.Count; i++)
            {
                Operation o = data.Operations.At(i);
                if (o.State == OperationState.Preparing) Reschedule(data, o.Id);
                else if (o.State == OperationState.Executing) data.Executing.Add(o.Id);
            }
            for (int i = 0; i < data.Requests.Count; i++)
            {
                OperationRequest r = data.Requests.At(i);
                if (r.Status == RequestStatus.Pending) data.PendingRequests.Add(r.Id);
            }
        }

        private static void Step(GameSession session, int operationId, int tick)
        {
            var data = session.Data.Operations;
            var table = data.Operations;
            if (!table.TryGet(operationId, out Operation o) || o.State != OperationState.Preparing) return;   // cancelled since it was listed
            if (!data.Templates.TryGet(o.TemplateKey, out OperationTemplate template)) return;

            StallReason before = o.Stall;
            OperationState stateBefore = o.State;
            bool changed = false;
            int total = template.Milestones.Count;

            // 1. Finish the current stage's work.
            if (o.MilestonesPaid > o.MilestonesDone && tick >= o.StageEndTick) { o.MilestonesDone++; changed = true; }

            if (o.MilestonesDone >= total)
            {
                // 2. Everything is built: take a slot (or go straight to executing if it auto-executes).
                if (o.AutoExecute)
                {
                    o.State = OperationState.Executing; o.ExecuteTick = tick; o.Stall = StallReason.None; changed = true;
                }
                else if (data.SlotsInUse(o.ExecutorOrgId, template.Tier) < data.Slots.SlotsFor(session, o.ExecutorOrgId, template.Tier))
                {
                    o.State = OperationState.Ready; o.ReadyTick = tick; o.Stall = StallReason.None; changed = true;
                }
                else o.Stall = StallReason.Slot;
            }
            else if (o.MilestonesPaid == o.MilestonesDone)
            {
                // 3. Start the next milestone: provision it all at once, or stall.
                MilestoneDef milestone = template.Milestones[o.MilestonesDone];
                if (data.Stockpile.TryPay(session, o.ExecutorOrgId, milestone.cost))
                {
                    o.MilestonesPaid++;
                    o.StageEndTick = tick + StageTicks(session, milestone);
                    o.Stall = StallReason.None;
                    changed = true;
                }
                else o.Stall = StallReason.Resources;
            }

            if (o.Stall != before) changed = true;
            if (!changed) return;

            Operation updated = o;
            table.Modify(o.Id, (ref Operation x) => x = updated);

            if (o.State == OperationState.Executing && stateBefore == OperationState.Preparing) data.Executing.Add(o.Id);

            if (o.Stall != before && o.Stall != StallReason.None)
                Tell(session, o.Issuer, "Operation stalled", template.Name + (o.Stall == StallReason.Resources ? ": waiting for resources" : ": waiting for a free slot"),
                    NotificationSeverity.Info, o.Target);
            if (stateBefore == OperationState.Preparing && o.State == OperationState.Ready)
                Tell(session, o.Issuer, "Operation ready", template.Name, NotificationSeverity.Notice, o.Target);
        }

        // ---- Helpers ----------------------------------------------------------------------

        private static int StageTicks(GameSession session, MilestoneDef milestone)
            => milestone.GetDuration() <= TimeSpan.Zero ? 0 : session.Clock.TicksFor(milestone.GetDuration());

        private static void SetStatus(Table<OperationRequest> requests, int id, RequestStatus status)
            => requests.Modify(id, (ref OperationRequest r) => { r.Status = status; });

        private static void Tell(GameSession session, PlayerId id, string title, string body,
                                 NotificationSeverity severity = NotificationSeverity.Notice, EntityId subject = default)
        {
            Player player = id.IsValid ? session.GetPlayer(id) : null;
            if (player != null) session.Notify(player, "operation", title, body, subject, false, severity);
        }
    }
}
