using System;

namespace RogueAI.Sim
{
    /// <summary>
    /// Leaves a trace when an operation resolves, and clears traces once they have faded.
    /// Registered from OperationSystem.Register (after its own Resolved event exists).
    /// </summary>
    public static class TraceSystem
    {
        public static void Register(GameSession session)
        {
            session.Data.Operations.Resolved += operation => Leave(session, operation);
            session.Systems.Add("traces", TimeSpan.FromDays(1), Expire);
        }

        private static void Leave(GameSession session, Operation operation)
        {
            var data = session.Data;
            var traces = data.Traces;
            if (!data.Operations.Templates.TryGet(operation.TemplateKey, out OperationTemplate template)) return;

            float strength = traces.Noise.StrengthOf(session, operation, template);
            if (strength < traces.MinStrength) return;

            int halfLife = Math.Max(1, session.Clock.TicksFor(TimeSpan.FromDays(traces.HalfLifeDays(operation.Category))));
            int life = Math.Max(1, (int)Math.Ceiling(halfLife * Math.Log(strength / traces.MinStrength, 2.0)));
            int tick = session.Tick;

            var trace = new Trace
            {
                Id = traces.NextTraceId++,
                OperationId = operation.Id,
                Offender = operation.Issuer,
                ExecutorOrgId = operation.ExecutorOrgId,
                Category = operation.Category,
                Target = operation.Target,
                RegionId = RegionOf(data, operation.Target),
                Strength = strength,
                CreatedTick = tick,
                HalfLifeTicks = halfLife,
                ExpiresTick = tick + life,
            };
            traces.Traces.Add(trace);
            traces.Due.Add((trace.ExpiresTick, trace.Id));

            string place = trace.RegionId != 0 && data.Regions.TryGet(trace.RegionId, out Region region) ? region.Name : "no region";
            data.Operations.Log?.Invoke("[Traces] " + template.Key + " by " + operation.Issuer + " left strength " + strength.ToString("0.00") + " in " + place);
        }

        private static int RegionOf(GameData data, EntityId target)
        {
            switch (target.Kind)
            {
                case EntityKind.Region: return target.Value;
                case EntityKind.Asset: return data.Assets.TryGet(target.Value, out Asset asset) ? asset.RegionId : 0;
                default: return 0;
            }
        }

        private static void Expire(GameSession session)
        {
            var traces = session.Data.Traces;
            int tick = session.Tick;
            while (traces.Due.Count > 0 && traces.Due.Min.Tick <= tick)
            {
                var next = traces.Due.Min;
                traces.Due.Remove(next);
                traces.Traces.Remove(next.TraceId);
            }
        }

        /// <summary>Recreates the expiry queue from the table. Call it after loading traces from a save.</summary>
        public static void RebuildSchedule(GameSession session)
        {
            var traces = session.Data.Traces;
            traces.Due.Clear();
            for (int i = 0; i < traces.Traces.Count; i++)
            {
                Trace t = traces.Traces.At(i);
                traces.Due.Add((t.ExpiresTick, t.Id));
            }
        }
    }
}
