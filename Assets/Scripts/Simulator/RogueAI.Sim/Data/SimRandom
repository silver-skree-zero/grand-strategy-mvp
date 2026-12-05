using System;
using System.Diagnostics;

namespace RogueAI.Sim
{
    /// <summary>
    /// The only source of randomness the simulation may use (session.Random).
    /// Never call UnityEngine.Random or System.Random from sim code: they can't
    /// be seeded the same way on every machine, which breaks replays and net play.
    /// </summary>
    public interface IRandom
    {
        /// <summary>Uniform 32-bit value.</summary>
        uint NextUInt();

        /// <summary>Uniform in [0, maxExclusive).</summary>
        int Next(int maxExclusive);

        /// <summary>Uniform in [minInclusive, maxExclusive).</summary>
        int Next(int minInclusive, int maxExclusive);

        /// <summary>Uniform in [0, 1).</summary>
        double NextDouble();
    }

    /// <summary>
    /// Small self-contained generator (SplitMix64). It is written out here, not
    /// wrapped around System.Random, so a given seed produces the same sequence
    /// on every platform and Unity/.NET version. That is what lets us switch
    /// to seeded games later by passing a seed, with nothing else changing.
    /// </summary>
    public sealed class SimRandom : IRandom
    {
        private ulong _state;

        /// <summary>The seed this generator started from. Log it to reproduce a game.</summary>
        public ulong Seed { get; }

        /// <summary>Unseeded: starts from the clock. Different every run.</summary>
        public SimRandom() : this(TimeSeed()) { }

        /// <summary>Seeded: the same seed always gives the same sequence.</summary>
        public SimRandom(ulong seed)
        {
            Seed = seed;
            _state = seed;
        }

        private static ulong TimeSeed()
        {
            unchecked
            {
                return (ulong)DateTime.UtcNow.Ticks ^ ((ulong)Stopwatch.GetTimestamp() << 21)
                       ^ (ulong)Guid.NewGuid().GetHashCode();
            }
        }

        private ulong NextULong()
        {
            unchecked
            {
                ulong z = (_state += 0x9E3779B97F4A7C15UL);
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }

        public uint NextUInt() => (uint)(NextULong() >> 32);

        public int Next(int maxExclusive)
        {
            if (maxExclusive <= 0) throw new ArgumentOutOfRangeException(nameof(maxExclusive), "Must be positive.");
            unchecked
            {
                uint range = (uint)maxExclusive;
                uint threshold = (0u - range) % range;   // reject the biased sliver at the bottom
                uint r;
                do { r = NextUInt(); } while (r < threshold);
                return (int)(r % range);
            }
        }

        public int Next(int minInclusive, int maxExclusive)
        {
            if (maxExclusive <= minInclusive) throw new ArgumentOutOfRangeException(nameof(maxExclusive), "Must be greater than min.");
            return minInclusive + Next(maxExclusive - minInclusive);
        }

        public double NextDouble() => (NextULong() >> 11) * (1.0 / 9007199254740992.0);   // 53 bits / 2^53
    }

    /// <summary>Dice-style helpers. Use these instead of raw Next/NextDouble where they fit, so rolls read like the design.</summary>
    public static class RandomExtensions
    {
        /// <summary>One die: 1..sides. rng.Roll(6) is a d6.</summary>
        public static int Roll(this IRandom rng, int sides) => rng.Next(1, sides + 1);

        /// <summary>Dice notation: rng.Roll(2, 6) is 2d6, rng.Roll(1, 20, 3) is 1d20+3.</summary>
        public static int Roll(this IRandom rng, int count, int sides, int bonus = 0)
        {
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            int total = bonus;
            for (int i = 0; i < count; i++) total += rng.Roll(sides);
            return total;
        }

        /// <summary>True with the given probability (0 never, 1 always).</summary>
        public static bool Chance(this IRandom rng, double probability)
        {
            if (probability <= 0.0) return false;
            if (probability >= 1.0) return true;
            return rng.NextDouble() < probability;
        }

        /// <summary>
        /// Mean-time-to-happen check: true if an event with the given mean (in days)
        /// happens during a span of elapsedDays. Scales with the span, so it stays
        /// correct if the tick length is not a day. Use elapsedDays = 1 for a daily check.
        /// </summary>
        public static bool MeanTimeToHappen(this IRandom rng, double mtthDays, double elapsedDays = 1.0)
        {
            if (mtthDays <= 0.0) return true;
            return rng.Chance(1.0 - Math.Pow(0.5, elapsedDays / mtthDays));
        }

        /// <summary>Picks a uniformly random element. The list must not be empty.</summary>
        public static T Pick<T>(this IRandom rng, System.Collections.Generic.IReadOnlyList<T> items) => items[rng.Next(items.Count)];
    }
}
