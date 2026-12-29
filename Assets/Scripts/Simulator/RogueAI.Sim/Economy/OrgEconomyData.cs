using System;
using System.Collections.Generic;

namespace RogueAI.Sim
{
    public struct ResourceAmount
    {
        public string ResourceId;
        public float Amount;
        public ResourceAmount(string resourceId, float amount) { ResourceId = resourceId; Amount = amount; }
    }

    /// <summary>What an organization brings in, whoever holds it. Per day for a Stock (money, equipment); a size for a Capacity (personnel, compute).</summary>
    public struct OrgIncome : IHasId
    {
        public int Id { get; set; }                        // the organization's id
        public List<ResourceAmount> Amounts { get; set; }
    }

    /// <summary>
    /// A share of an organization's income held by a player who does not run it. The owner is not listed:
    /// they get whatever the stakes leave over. A stake pays, but gives no say in what the organization does.
    /// </summary>
    public struct OrgStake : IHasId
    {
        public int Id { get; set; }
        public int OrgId { get; set; }
        public PlayerId Holder { get; set; }
        public float Share { get; set; }                   // 0..1
    }

    /// <summary>A standing daily payment from a player to an organization, usually one they do not own.</summary>
    public struct OrgSupport : IHasId
    {
        public int Id { get; set; }
        public int OrgId { get; set; }
        public PlayerId Backer { get; set; }
        public string ResourceId { get; set; }             // a Stock resource
        public float PerDay { get; set; }
        public PlayerMask KnownBy { get; set; }            // who knows about it. Nothing reads this yet
    }

    /// <summary>
    /// Income, stakes and support for organizations, and the one place that decides which pool an
    /// organization draws on. Lives at session.Data.OrgEconomy.
    /// </summary>
    public sealed class OrgEconomyData
    {
        public Table<OrgIncome> Incomes { get; } = new Table<OrgIncome>();
        public Table<OrgStake> Stakes { get; } = new Table<OrgStake>();
        public Table<OrgSupport> Supports { get; } = new Table<OrgSupport>();

        private int _nextStakeId = 1, _nextSupportId = 1;
        private readonly Dictionary<int, StatBlock> _local = new Dictionary<int, StatBlock>();

        // This run's organization income per (player, resource). Rebuilt by OrgEconomySystem.Gather, never saved.
        internal readonly Dictionary<(int Player, string Resource), double> Extra = new Dictionary<(int Player, string Resource), double>();

        /// <summary>What a player's organizations and stakes bring in, as of the last economy run.</summary>
        public double IncomeOf(PlayerId player, string resourceId)
            => Extra.TryGetValue((player.Value, resourceId), out double v) ? v : 0.0;

        // ---- Holders: whose pool pays -------------------------------------------------------

        /// <summary>
        /// Gives an organization its own pool (a Blue cell's cache). Any resource that has been Set in the
        /// returned block is then paid from there; every other resource still comes from the owner or nation.
        /// </summary>
        public StatBlock OpenLocalPool(int orgId)
        {
            if (!_local.TryGetValue(orgId, out StatBlock pool)) _local[orgId] = pool = new StatBlock();
            return pool;
        }

        public bool TryGetLocalPool(int orgId, out StatBlock pool) => _local.TryGetValue(orgId, out pool);
        public void CloseLocalPool(int orgId) => _local.Remove(orgId);

        /// <summary>The pool this organization uses for this resource: its own, else its nation's or its owner's. Null if there is none.</summary>
        public StatBlock PoolFor(GameSession session, int orgId, Resource resource)
        {
            if (resource == null) return null;
            if (_local.TryGetValue(orgId, out StatBlock local) && local.Has(resource.Id)) return local;

            if (resource.Scope == ResourceScope.Nation)
            {
                if (!session.Data.Organizations.TryGet(orgId, out Organization org) || org.HomeNationId == 0) return null;
                return session.Data.Stockpiles.ForNation(org.HomeNationId);
            }
            PlayerId owner = session.Ownership.GetOwner(EntityId.Organization(orgId));
            return owner.IsValid ? session.GetPlayer(owner)?.Resources : null;
        }

        // ---- Stakes -------------------------------------------------------------------------

        /// <summary>Sets a player's stake. Zero or less removes it. False if the stakes would add up to more than the whole organization.</summary>
        public bool SetStake(int orgId, PlayerId holder, float share)
        {
            int existing = 0;
            float others = 0f;
            for (int i = 0; i < Stakes.Count; i++)
            {
                OrgStake s = Stakes.At(i);
                if (s.OrgId != orgId) continue;
                if (s.Holder == holder) existing = s.Id; else others += s.Share;
            }

            if (share <= 0f) { if (existing != 0) Stakes.Remove(existing); return true; }
            if (others + share > 1.0001f) return false;

            if (existing != 0) Stakes.Modify(existing, (ref OrgStake s) => { s.Share = share; });
            else Stakes.Add(new OrgStake { Id = _nextStakeId++, OrgId = orgId, Holder = holder, Share = share });
            return true;
        }

        /// <summary>The part of an organization's income a player receives, 0..1.</summary>
        public float ShareOf(GameSession session, int orgId, PlayerId player)
        {
            PlayerId owner = session.Ownership.GetOwner(EntityId.Organization(orgId));
            float mine = 0f, others = 0f;
            for (int i = 0; i < Stakes.Count; i++)
            {
                OrgStake s = Stakes.At(i);
                if (s.OrgId != orgId) continue;
                if (s.Holder == player) mine = s.Share;
                if (s.Holder != owner) others += s.Share;
            }
            return player == owner ? Math.Max(0f, 1f - others) : mine;
        }

        // ---- Support ------------------------------------------------------------------------

        public int AddSupport(int orgId, PlayerId backer, string resourceId, float perDay, PlayerMask knownBy)
        {
            int id = _nextSupportId++;
            Supports.Add(new OrgSupport { Id = id, OrgId = orgId, Backer = backer, ResourceId = resourceId, PerDay = perDay, KnownBy = knownBy });
            return id;
        }

        public bool EndSupport(int supportId) => Supports.Remove(supportId);
    }
}
