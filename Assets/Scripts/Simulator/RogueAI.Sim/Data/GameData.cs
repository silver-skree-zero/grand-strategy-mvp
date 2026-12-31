namespace RogueAI.Sim
{
    /// <summary>
    /// All shared world data in one place. The simulation (systems, command
    /// handlers) writes it; the UI reads it, typically through IReadOnlyTable.
    /// What each player knows lives on the Player (Player.Knowledge);
    /// ownership and control live in GameSession.Ownership.
    /// </summary>
    public sealed class GameData
    {
        public Table<Nation> Nations { get; } = new Table<Nation>();
        public Table<Region> Regions { get; } = new Table<Region>();
        public Table<Organization> Organizations { get; } = new Table<Organization>();
        public Table<Asset> Assets { get; } = new Table<Asset>();
        public EventCatalog Events { get; } = new EventCatalog();
        public OperationData Operations { get; } = new OperationData();
        public TraceData Traces { get; } = new TraceData();
        public DetectionData Detection { get; } = new DetectionData();
        public Stockpiles Stockpiles { get; } = new Stockpiles();
        public DelegationData Delegation { get; } = new DelegationData();
        public EconomyData Economy { get; } = new EconomyData();
        public OrgEconomyData OrgEconomy { get; } = new OrgEconomyData();
        public CellData Cells { get; } = new CellData();
        /// <summary>One row per region currently held by someone other than its owner. Written only by session.Territory.</summary>
        public Table<Occupation> Occupations { get; } = new Table<Occupation>();

        private readonly OwnershipRegistry _ownership;

        internal GameData(OwnershipRegistry ownership) { _ownership = ownership; }

        /// <summary>Starts a filtered search over organizations.</summary>
        public OrgQuery QueryOrganizations() => new OrgQuery(Organizations, _ownership);

        public bool TryFindNation(string iso3, out Nation nation)
        {
            for (int i = 0; i < Nations.Count; i++)
            {
                Nation n = Nations.At(i);
                if (string.Equals(n.Iso3, iso3, System.StringComparison.OrdinalIgnoreCase)) { nation = n; return true; }
            }
            nation = default;
            return false;
        }
    }
}
