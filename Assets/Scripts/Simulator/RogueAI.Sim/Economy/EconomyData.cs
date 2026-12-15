using System.Collections.Generic;

namespace RogueAI.Sim
{
    /// <summary>What a nation's controlled regions add up to. Recomputed each economy run, never stored in a table.</summary>
    internal struct NationMetrics
    {
        public double Population, Productivity, Compute;

        public double Of(AccrualBasis basis)
        {
            switch (basis)
            {
                case AccrualBasis.Population: return Population;
                case AccrualBasis.Productivity: return Productivity;
                case AccrualBasis.Compute: return Compute;
                default: return 0.0;
            }
        }
    }

    /// <summary>Everything about the economy in the data layer: session.Data.Economy.</summary>
    public sealed class EconomyData
    {
        public ResourceCatalog Resources { get; } = new ResourceCatalog();

        // Reused every run so the daily update allocates nothing.
        internal readonly Dictionary<int, NationMetrics> Nations = new Dictionary<int, NationMetrics>();
        internal readonly Dictionary<int, NationMetrics> Players = new Dictionary<int, NationMetrics>();
    }
}
