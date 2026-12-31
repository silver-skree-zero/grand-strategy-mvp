using System;
using System.Collections.Generic;

namespace RogueAI.Sim
{
    /// <summary>
    /// A physical base run by one organization. Cells form a tree: each has the cell it answers to, and the
    /// founding cell has none. Who owns it is whoever owns its organization, so that is not stored twice.
    /// </summary>
    public struct Cell : IHasId
    {
        public int Id { get; internal set; }
        public int OrgId { get; internal set; }            // the organization that runs it
        public int ParentId { get; internal set; }         // 0 = the founding cell
        public int RegionId { get; internal set; }
        public bool Dark { get; internal set; }            // raided, and not rebuilt yet
        public int DarkSinceTick { get; internal set; }
        public PlayerMask KnownBy { get; internal set; }       // who has found this cell
        public PlayerMask LinkKnownBy { get; internal set; }   // who knows which cell it answers to
    }

    public enum CellStatus
    {
        Active,     // working, and in contact with the founding cell
        CutOff,     // working on its own: a cell somewhere above it has gone dark
        Dark,       // raided: does nothing until it is rebuilt
    }

    /// <summary>Everything about cells in the data layer: session.Data.Cells. All numbers are placeholders.</summary>
    public sealed class CellData
    {
        public Table<Cell> Cells { get; } = new Table<Cell>();

        // ---- Tuning ----------------------------------------------------------------
        public float PersonnelPerCell = 40f;          // moved in when it is set up, and topped back up to this
        public float EquipmentPerCell = 10f;
        public float PersonnelSupplyPerDay = 1f;      // only while in contact
        public float EquipmentSupplyPerDay = 0.5f;
        public float RaidPersonnelLoss = 0.35f;       // share lost in a raid; the rest slips away
        public float RaidEquipmentLoss = 0.5f;
        public float RaidRevealsParent = 0.35f;       // chance a raid shows which cell it answered to
        public double DiscoverChancePerDay = 0.03;    // for each open investigation in the cell's region
        public double FoundingRecoveryDays = 30;      // nobody is above the founding cell to rebuild it, so it does so itself
        public int CrisisMinCells = 3;                // smaller networks cannot have a crisis
        public float CrisisDarkShare = 0.5f;
        /// <summary>Off: every new cell answers to the founding cell. On: it answers to the cell of whoever set it up, to any depth.</summary>
        public bool AllowNesting = true;

        /// <summary>Raised once when too much of a player's network is dark, and again only after it has recovered. Hail Mary options hang off this.</summary>
        public event Action<PlayerId> CrisisStarted;
        internal void RaiseCrisis(PlayerId player) => CrisisStarted?.Invoke(player);
        private readonly HashSet<int> _inCrisis = new HashSet<int>();
        public bool IsInCrisis(PlayerId player) => _inCrisis.Contains(player.Value);
        internal bool SetCrisis(PlayerId player, bool on) => on ? _inCrisis.Add(player.Value) : _inCrisis.Remove(player.Value);

        internal int NextId = 1;
        private const int MaxDepth = 64;              // stops a bad save from looping forever

        // ---- Finding cells -----------------------------------------------------------

        /// <summary>The cell an organization runs. Networks are small, so this is a plain scan.</summary>
        public bool TryGetByOrg(int orgId, out Cell cell)
        {
            for (int i = 0; i < Cells.Count; i++)
                if (Cells.At(i).OrgId == orgId) { cell = Cells.At(i); return true; }
            cell = default;
            return false;
        }

        public static PlayerId OwnerOf(GameSession session, Cell cell) => session.Ownership.GetOwner(EntityId.Organization(cell.OrgId));

        /// <summary>A player's founding cell, or false if they have none.</summary>
        public bool TryGetFounding(GameSession session, PlayerId player, out Cell cell)
        {
            for (int i = 0; i < Cells.Count; i++)
            {
                cell = Cells.At(i);
                if (cell.ParentId == 0 && OwnerOf(session, cell) == player) return true;
            }
            cell = default;
            return false;
        }

        // ---- The tree ------------------------------------------------------------------

        /// <summary>Works out a cell's status. Being cut off is never stored: it follows from the cells above.</summary>
        public CellStatus StatusOf(Cell cell)
        {
            if (cell.Dark) return CellStatus.Dark;
            int parent = cell.ParentId;
            for (int depth = 0; parent != 0 && depth < MaxDepth; depth++)
            {
                if (!Cells.TryGet(parent, out Cell above) || above.Dark) return CellStatus.CutOff;
                parent = above.ParentId;
            }
            return CellStatus.Active;
        }

        /// <summary>Visits a cell and everything below it, however deep. The second argument is the depth, 0 for the cell itself.</summary>
        public void VisitNetwork(int cellId, Action<Cell, int> visit) => Visit(cellId, 0, visit);

        private void Visit(int cellId, int depth, Action<Cell, int> visit)
        {
            if (depth > MaxDepth || !Cells.TryGet(cellId, out Cell cell)) return;
            visit(cell, depth);
            for (int i = 0; i < Cells.Count; i++)
                if (Cells.At(i).ParentId == cellId) Visit(Cells.At(i).Id, depth + 1, visit);
        }

        // ---- What a cell's state means for its organization --------------------------------

        /// <summary>False if the organization cannot take on this work now. Organizations without a cell always can.</summary>
        public bool CanOperate(int orgId, bool orderedByPlayer, out string reason)
        {
            reason = null;
            if (!TryGetByOrg(orgId, out Cell cell)) return true;
            CellStatus status = StatusOf(cell);
            if (status == CellStatus.Dark) { reason = "That organization has gone dark"; return false; }
            if (status == CellStatus.CutOff && orderedByPlayer) { reason = "That cell is out of contact"; return false; }
            return true;
        }

        /// <summary>A dark or cut-off cell sends nothing home.</summary>
        public bool SendsIncome(int orgId) => !TryGetByOrg(orgId, out Cell cell) || StatusOf(cell) == CellStatus.Active;
    }
}
