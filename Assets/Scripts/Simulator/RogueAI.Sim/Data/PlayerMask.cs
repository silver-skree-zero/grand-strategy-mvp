using System;

namespace RogueAI.Sim
{
    /// <summary>
    /// A set of players as one 64-bit mask (player id N is bit N-1). Use it for
    /// "who knows this", "whose sphere is this in", "who claims this".
    /// Single-valued facts (the one owner, the one controller) stay PlayerId.
    /// </summary>
    public readonly struct PlayerMask : IEquatable<PlayerMask>
    {
        public static readonly PlayerMask Empty = new PlayerMask(0UL);
        public static readonly PlayerMask Everyone = new PlayerMask(ulong.MaxValue);

        public readonly ulong Bits;
        public PlayerMask(ulong bits) { Bits = bits; }

        public static PlayerMask Of(PlayerId id)
            => id.Value >= 1 && id.Value <= PlayerId.MaxPlayers ? new PlayerMask(1UL << (id.Value - 1)) : Empty;

        public bool IsEmpty => Bits == 0UL;
        public bool Contains(PlayerId id) => (Bits & Of(id).Bits) != 0UL;
        public bool Intersects(PlayerMask other) => (Bits & other.Bits) != 0UL;
        public PlayerMask With(PlayerId id) => new PlayerMask(Bits | Of(id).Bits);
        public PlayerMask Without(PlayerId id) => new PlayerMask(Bits & ~Of(id).Bits);

        public int Count
        {
            get
            {
                ulong v = Bits; int n = 0;
                while (v != 0UL) { v &= v - 1UL; n++; }
                return n;
            }
        }

        public static PlayerMask operator |(PlayerMask a, PlayerMask b) => new PlayerMask(a.Bits | b.Bits);
        public static PlayerMask operator &(PlayerMask a, PlayerMask b) => new PlayerMask(a.Bits & b.Bits);
        public static PlayerMask operator ~(PlayerMask a) => new PlayerMask(~a.Bits);

        public bool Equals(PlayerMask other) => Bits == other.Bits;
        public override bool Equals(object obj) => obj is PlayerMask other && Equals(other);
        public override int GetHashCode() => Bits.GetHashCode();
        public static bool operator ==(PlayerMask a, PlayerMask b) => a.Bits == b.Bits;
        public static bool operator !=(PlayerMask a, PlayerMask b) => a.Bits != b.Bits;
        public override string ToString() => "0x" + Bits.ToString("X");
    }
}
