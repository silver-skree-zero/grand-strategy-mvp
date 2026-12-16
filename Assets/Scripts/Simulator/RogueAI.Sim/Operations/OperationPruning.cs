using System;
using System.Collections.Generic;

namespace RogueAI.Sim
{
    /// <summary>
    /// Keeps the Operations and Requests tables from growing for the whole game.
    /// Once a day it:
    ///   - keeps each player's newest MaxFinishedPerPlayer finished operations and deletes the rest;
    ///   - deletes answered requests older than RequestRetentionDays.
    /// Active operations and unanswered requests are never touched, and nothing is stored
    /// here: each pass works from the tables alone, so there is nothing to save or rebuild.
    ///
    /// Anything that still needs a finished operation (detection, say) registers a
    /// retainer with OperationData.AddRetainer. A retained operation is skipped
    /// entirely until its retainer lets go. Listeners that only need the facts of a
    /// result should copy them when OperationData.Resolved fires, not read the table later.
    /// </summary>
    public static class OperationPruning
    {
        internal static void Register(GameSession session)
            => session.Systems.Add("operation-prune", TimeSpan.FromDays(1), s => Prune(s));

        /// <summary>Runs one pass now. Returns how many operations and requests were deleted.</summary>
        public static (int Operations, int Requests) Prune(GameSession session)
        {
            var data = session.Data.Operations;
            int operations = PruneOperations(data);
            int requests = PruneRequests(session, data);
            if (operations + requests > 0)
                data.Log?.Invoke("[Operations] pruned " + operations + " finished operations and " + requests + " answered requests");
            return (operations, requests);
        }

        private static int PruneOperations(OperationData data)
        {
            int cap = Math.Max(0, data.MaxFinishedPerPlayer);
            var table = data.Operations;

            // Every finished operation nothing is holding on to: (issuer, finished tick, id).
            var finished = new List<(int Issuer, int Tick, int Id)>();
            for (int i = 0; i < table.Count; i++)
            {
                Operation op = table.At(i);
                if (op.State != OperationState.Resolved && op.State != OperationState.Cancelled) continue;
                if (data.IsRetained(op)) continue;
                finished.Add((op.Issuer.Value, op.ResolvedTick, op.Id));
            }
            if (finished.Count == 0) return 0;

            // Per issuer, newest first. Ids are unique, so the order is the same everywhere.
            finished.Sort((a, b) =>
            {
                if (a.Issuer != b.Issuer) return a.Issuer.CompareTo(b.Issuer);
                if (a.Tick != b.Tick) return b.Tick.CompareTo(a.Tick);
                return b.Id.CompareTo(a.Id);
            });

            var doomed = new List<int>();
            int currentIssuer = int.MinValue, kept = 0;
            for (int i = 0; i < finished.Count; i++)
            {
                if (finished[i].Issuer != currentIssuer) { currentIssuer = finished[i].Issuer; kept = 0; }
                if (kept < cap) kept++;
                else doomed.Add(finished[i].Id);
            }

            // Delete after the scan, never during it.
            for (int i = 0; i < doomed.Count; i++)
            {
                int id = doomed[i];
                if (table.TryGet(id, out Operation op)) data.Due.Remove((op.StageEndTick, id));   // a cancelled operation can still be queued
                data.Waiting.Remove(id);
                data.Executing.Remove(id);
                table.Remove(id);
            }
            return doomed.Count;
        }

        private static int PruneRequests(GameSession session, OperationData data)
        {
            var table = data.Requests;
            int keepTicks = session.Clock.TicksFor(TimeSpan.FromDays(Math.Max(0, data.RequestRetentionDays)));
            int tick = session.Tick;

            List<int> doomed = null;
            for (int i = 0; i < table.Count; i++)
            {
                OperationRequest r = table.At(i);
                if (r.Status == RequestStatus.Pending) continue;      // still being answered
                if (tick - r.CreatedTick < keepTicks) continue;
                (doomed ?? (doomed = new List<int>())).Add(r.Id);
            }
            if (doomed == null) return 0;

            for (int i = 0; i < doomed.Count; i++)
            {
                data.PendingRequests.Remove(doomed[i]);
                table.Remove(doomed[i]);
            }
            return doomed.Count;
        }
    }
}
