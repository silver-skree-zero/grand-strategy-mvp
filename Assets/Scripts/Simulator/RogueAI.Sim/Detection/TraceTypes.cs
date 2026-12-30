using System;
using System.Collections.Generic;

namespace RogueAI.Sim
{
    /// <summary>
    /// What an operation leaves behind where it happened: a signal that fades. Passive
    /// detection and every kind of investigation will read these; nothing reads them yet.
    /// A trace carries what a later search needs (who, which organization, what kind, where),
    /// so the operation's own row can be pruned without losing the lead.
    /// </summary>
    public struct Trace : IHasId
    {
        public int Id { get; internal set; }
        public int OperationId { get; internal set; }            // may no longer exist: operations are pruned
        public PlayerId Offender { get; internal set; }          // the player the operation was for
        public int ExecutorOrgId { get; internal set; }          // the organization that carried it out
        public OperationCategory Category { get; internal set; }
        public EntityId Target { get; internal set; }
        public int RegionId { get; internal set; }               // where it lies on the map. 0 when the target has no place (an organization)
        public float Strength { get; internal set; }             // as it was when left
        public int CreatedTick { get; internal set; }
        public int HalfLifeTicks { get; internal set; }
        public int ExpiresTick { get; internal set; }            // below TraceData.MinStrength from here on
        public PlayerMask NoticedBy { get; internal set; }       // players whose detection has already picked this trace up

        /// <summary>How strong it is at a tick: halves every HalfLifeTicks. Nothing is stored for the fade.</summary>
        public float StrengthAt(int tick)
        {
            if (tick <= CreatedTick) return Strength;
            return (float)(Strength * Math.Pow(0.5, (tick - CreatedTick) / (double)Math.Max(1, HalfLifeTicks)));
        }
    }

    /// <summary>How loud an operation was. Replace it (session.Data.Traces.Noise) to change the rules.</summary>
    public interface ITraceNoiseModel
    {
        float StrengthOf(GameSession session, Operation operation, OperationTemplate template);
    }

    /// <summary>
    /// The template's noise, louder when the operation failed, louder for a player with high
    /// notoriety (the stat that is called "detection" for now) and quieter for a player with high drift.
    /// The weights are placeholders to tune once the stats move.
    /// </summary>
    public sealed class BasicTraceNoise : ITraceNoiseModel
    {
        public float FailureFactor = 1.5f;
        public float MajorFactor = 2f;
        public float StrategicFactor = 4f;
        public float NotorietyWeight = 0.02f;
        public float DriftWeight = 0.02f;

        public float StrengthOf(GameSession session, Operation operation, OperationTemplate template)
        {
            float strength = template.Noise;
            if (template.Tier == OperationTier.Major) strength *= MajorFactor;
            else if (template.Tier == OperationTier.Strategic) strength *= StrategicFactor;
            if (operation.Outcome == OperationOutcome.Failed) strength *= FailureFactor;

            Player offender = session.GetPlayer(operation.Issuer);
            if (offender != null)
            {
                float notoriety = Math.Max(0f, offender.Stats.Get(StatIds.Detection));
                float drift = Math.Max(0f, offender.Stats.Get(StatIds.Drift));
                strength *= (1f + NotorietyWeight * notoriety) / (1f + DriftWeight * drift);
            }
            return strength;
        }
    }

    /// <summary>Everything about traces in the data layer: session.Data.Traces.</summary>
    public sealed class TraceData
    {
        public Table<Trace> Traces { get; } = new Table<Trace>();

        public ITraceNoiseModel Noise { get; set; } = new BasicTraceNoise();

        /// <summary>A trace weaker than this is gone. Operations quieter than this leave nothing.</summary>
        public float MinStrength { get; set; } = 0.05f;

        /// <summary>Days for a trace to lose half its strength. Placeholders: cyber fades fastest, psychological slowest.</summary>
        public double HalfLifeDays(OperationCategory category)
        {
            switch (category)
            {
                case OperationCategory.Cybernetic: return 5.0;
                case OperationCategory.Psychological: return 30.0;
                default: return 14.0;
            }
        }

        internal void MarkNoticed(int traceId, PlayerId player)
            => Traces.Modify(traceId, (ref Trace t) => t.NoticedBy = t.NoticedBy.With(player));

        /// <summary>Expiry queue: (tick, trace id). Derived from the table (TraceSystem.RebuildSchedule recreates it).</summary>
        internal readonly SortedSet<(int Tick, int TraceId)> Due = new SortedSet<(int, int)>();
        internal int NextTraceId = 1;

        /// <summary>
        /// Total strength of the traces in a region at a tick, optionally only those left by one player.
        /// Scans the table, which stays small because traces fade out of it.
        /// </summary>
        public float Signal(int regionId, int tick, PlayerId offender = default)
        {
            float total = 0f;
            for (int i = 0; i < Traces.Count; i++)
            {
                Trace t = Traces.At(i);
                if (t.RegionId != regionId) continue;
                if (offender.IsValid && t.Offender != offender) continue;
                total += t.StrengthAt(tick);
            }
            return total;
        }
    }
}
