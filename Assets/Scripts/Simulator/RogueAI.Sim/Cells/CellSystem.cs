using System;
using System.Collections.Generic;

namespace RogueAI.Sim
{
    /// <summary>
    /// The life of a cell: set up, supplied, found, raided, rebuilt. Works through three operation effects,
    /// all aimed at a region, and one daily pass.
    ///
    ///   establishCell   id = roles for the organization that will run it. The issuer gets a new cell there
    ///   raidCell        hits a cell the issuer has already found there
    ///   restoreCell     rebuilds the issuer's own dark cell there, under a new name
    /// </summary>
    public static class CellSystem
    {
        /// <summary>Call once, after DetectionSystem.Register.</summary>
        public static void Register(GameSession session)
        {
            var operations = session.Data.Operations;
            operations.RegisterEffect("establishCell", Establish);
            operations.RegisterEffect("raidCell", Raid);
            operations.RegisterEffect("restoreCell", Restore);
            session.Systems.Add("cells", TimeSpan.FromDays(1), Run);
        }

        // ---- Setting up -----------------------------------------------------------------

        /// <summary>
        /// Creates a cell for an organization that has none. parentId 0 makes it a founding cell, which has no
        /// store of its own: it uses the player's pools. Every other cell takes people and equipment with it.
        /// </summary>
        public static bool TryCreate(GameSession session, int orgId, int regionId, int parentId, out int cellId, out string error)
        {
            cellId = 0;
            var data = session.Data.Cells;
            PlayerId ownerId = session.Ownership.GetOwner(EntityId.Organization(orgId));
            Player owner = session.GetPlayer(ownerId);
            if (owner == null) { error = "the organization has no owner"; return false; }
            if (data.TryGetByOrg(orgId, out _)) { error = "the organization already runs a cell"; return false; }
            if (!session.Data.Regions.Contains(regionId)) { error = "no such region"; return false; }
            if (parentId != 0 && !data.Cells.Contains(parentId)) { error = "no such parent cell"; return false; }

            cellId = data.NextId++;
            if (parentId != 0)
            {
                StatBlock store = session.Data.OrgEconomy.OpenLocalPool(orgId);
                store.Set(StatIds.Personnel, 0f);
                store.Set(StatIds.Equipment, 0f);
                store.Set(StatIds.CapacityOf(StatIds.Personnel), data.PersonnelPerCell);
                Move(owner.Resources, store, StatIds.Personnel, data.PersonnelPerCell);
                Move(owner.Resources, store, StatIds.Equipment, data.EquipmentPerCell);
            }
            data.Cells.Add(new Cell
            {
                Id = cellId, OrgId = orgId, ParentId = parentId, RegionId = regionId,
                KnownBy = PlayerMask.Of(ownerId), LinkKnownBy = PlayerMask.Of(ownerId),
            });
            error = null;
            return true;
        }

        private static void Establish(GameSession session, Operation operation, OperationEffectDef effect)
        {
            var data = session.Data.Cells;
            if (!TryRegion(session, operation, out int regionId)) return;
            Player owner = session.GetPlayer(operation.Issuer);
            if (owner == null) return;

            // Who it answers to: the founding cell, or with nesting on, the cell of whoever set it up.
            Cell parent;
            if (!(data.AllowNesting && data.TryGetByOrg(operation.ExecutorOrgId, out parent) && !parent.Dark)
                && !data.TryGetFounding(session, operation.Issuer, out parent))
            { Log(session, owner.Name + " has no founding cell"); return; }

            if (!OrgRoles.TryParse((effect.id ?? "").Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries), out OrgRole roles, out string bad))
            { Log(session, operation.TemplateKey + ": " + bad); return; }

            int orgId = FreeOrganization(session, operation.Issuer, roles, operation.ExecutorOrgId);
            if (orgId == 0) orgId = NewOrganization(session, owner, roles, operation.ExecutorOrgId);
            if (!TryCreate(session, orgId, regionId, parent.Id, out _, out string error)) { Log(session, error); return; }

            Tell(session, owner, "Cell established", NameOf(session, orgId) + " is now operating from " + PlaceOf(session, regionId) + ".", regionId, NotificationSeverity.Notice);
        }

        // One you already own that fits and has no cell; so a front you bought gets used before a new one is made up.
        private static int FreeOrganization(GameSession session, PlayerId player, OrgRole roles, int except)
        {
            var orgs = session.Data.Organizations;
            for (int i = 0; i < orgs.Count; i++)
            {
                Organization o = orgs.At(i);
                if (o.Id != except && (o.Roles & roles) != 0 && session.Ownership.GetOwner(EntityId.Organization(o.Id)) == player
                    && !session.Data.Cells.TryGetByOrg(o.Id, out _)) return o.Id;
            }
            return 0;
        }

        private static int NewOrganization(GameSession session, Player owner, OrgRole roles, int copyDelegationFrom)
        {
            var orgs = session.Data.Organizations;
            int id = 1000;
            for (int i = 0; i < orgs.Count; i++) id = Math.Max(id, orgs.At(i).Id + 1);

            orgs.Set(new Organization
            {
                Id = id, Name = CellNames.For(session, roles), Roles = roles, Behavior = "cautious", KnownBy = PlayerMask.Of(owner.Id),
            });
            session.Ownership.SetOwner(EntityId.Organization(id), owner.Id);

            float money = (roles & (OrgRole.Finance | OrgRole.Criminal)) != 0 ? 12f : (roles & OrgRole.Militant) != 0 ? 1f : 5f;
            session.Data.OrgEconomy.Incomes.Set(new OrgIncome { Id = id, Amounts = new List<ResourceAmount> { new ResourceAmount(StatIds.Money, money) } });

            if (session.Data.Delegation.Settings.TryGet(copyDelegationFrom, out DelegationSetting like))
                DelegationSystem.Configure(session, id, like.Level, like.MaxAutoTier, like.RiskTolerance);
            return id;
        }

        // ---- Raids --------------------------------------------------------------------------

        private static void Raid(GameSession session, Operation operation, OperationEffectDef effect)
        {
            var data = session.Data.Cells;
            if (!TryRegion(session, operation, out int regionId)) return;
            Player raider = session.GetPlayer(operation.Issuer);
            if (raider == null) return;

            if (!TryFindIn(session, regionId, c => !c.Dark && c.KnownBy.Contains(raider.Id) && CellData.OwnerOf(session, c) != raider.Id, out Cell cell))
            {
                Tell(session, raider, "Raid found nothing", "There was no known cell left to hit in " + PlaceOf(session, regionId) + ".", regionId, NotificationSeverity.Notice);
                return;
            }

            Player owner = session.GetPlayer(CellData.OwnerOf(session, cell));
            string name = NameOf(session, cell.OrgId);

            CancelWork(session, cell.OrgId);                       // its people come back to it first, then it takes the losses
            StatBlock store = StoreOf(session, cell, owner);
            float people = 0f, gear = 0f;
            if (store != null)
            {
                // The founding cell uses the player's whole pool, so only a cell's worth is at risk there.
                people = Math.Min(store.Get(StatIds.Personnel), data.PersonnelPerCell) * data.RaidPersonnelLoss;
                gear = Math.Min(store.Get(StatIds.Equipment), data.EquipmentPerCell) * data.RaidEquipmentLoss;
                store.Add(StatIds.Personnel, -people);
                store.Add(StatIds.Equipment, -gear);
            }

            bool parentFound = cell.ParentId != 0 && session.Random.Chance(data.RaidRevealsParent);
            int tick = session.Tick;
            PlayerId raiderId = raider.Id;
            data.Cells.Modify(cell.Id, (ref Cell c) =>
            {
                c.Dark = true; c.DarkSinceTick = tick;
                if (parentFound) c.LinkKnownBy = c.LinkKnownBy.With(raiderId);
            });

            string found = name + " has been broken up in " + PlaceOf(session, regionId) + ".";
            if (parentFound && data.Cells.TryGet(cell.ParentId, out Cell parent))
                found += " Papers point to another cell somewhere in " + PlaceOf(session, parent.RegionId) + ".";
            Tell(session, raider, "Cell raided", found, regionId, NotificationSeverity.Notice);

            if (owner != null)
            {
                int cutOff = -1;                                   // the visit counts the cell itself
                data.VisitNetwork(cell.Id, (c, depth) => cutOff++);
                Tell(session, owner, name + " was raided", "Lost " + people.ToString("0") + " people and " + gear.ToString("0") + " equipment. It has gone dark"
                    + (cutOff > 0 ? ", and " + cutOff + " cell(s) below it are out of contact" : "") + ".", regionId, NotificationSeverity.Urgent);
                CheckCrisis(session, owner, raider);
            }
            Log(session, raider.Name + " raided " + name + " (cell " + cell.Id + ")");
        }

        private static void CancelWork(GameSession session, int orgId)
        {
            var table = session.Data.Operations.Operations;
            var stop = new List<Operation>();
            for (int i = 0; i < table.Count; i++)
            {
                Operation o = table.At(i);
                if (o.ExecutorOrgId == orgId && (o.State == OperationState.Preparing || o.State == OperationState.Ready)) stop.Add(o);
            }
            foreach (Operation o in stop) OperationSystem.CancelOperation(session, o);
        }

        // ---- Rebuilding ------------------------------------------------------------------------

        private static void Restore(GameSession session, Operation operation, OperationEffectDef effect)
        {
            if (!TryRegion(session, operation, out int regionId)) return;
            Player owner = session.GetPlayer(operation.Issuer);
            if (owner == null) return;
            if (!TryFindIn(session, regionId, c => c.Dark && CellData.OwnerOf(session, c) == owner.Id, out Cell cell))
            {
                Tell(session, owner, "Nothing to rebuild", "You have no dark cell in " + PlaceOf(session, regionId) + ".", regionId, NotificationSeverity.Info);
                return;
            }
            BringBack(session, cell, owner);
        }

        // Same people, new name: nobody outside knows it any more.
        private static void BringBack(GameSession session, Cell cell, Player owner)
        {
            var orgs = session.Data.Organizations;
            string before = NameOf(session, cell.OrgId);
            PlayerMask onlyOwner = PlayerMask.Of(owner.Id);
            if (orgs.TryGet(cell.OrgId, out Organization org))
            {
                string name = CellNames.For(session, org.Roles);
                orgs.Modify(cell.OrgId, (ref Organization o) => { o.Name = name; o.KnownBy = onlyOwner; });
            }
            session.Data.Cells.Cells.Modify(cell.Id, (ref Cell c) => { c.Dark = false; c.KnownBy = onlyOwner; c.LinkKnownBy = onlyOwner; });
            Tell(session, owner, "Cell rebuilt", before + " is back in contact, now operating as " + NameOf(session, cell.OrgId) + ".", cell.RegionId, NotificationSeverity.Notice);
            CheckCrisis(session, owner, null);
        }

        private static void CheckCrisis(GameSession session, Player owner, Player raider)
        {
            var data = session.Data.Cells;
            int total = 0, dark = 0;
            for (int i = 0; i < data.Cells.Count; i++)
            {
                Cell c = data.Cells.At(i);
                if (CellData.OwnerOf(session, c) != owner.Id) continue;
                total++; if (c.Dark) dark++;
            }
            bool crisis = total >= data.CrisisMinCells && dark >= total * data.CrisisDarkShare;
            if (!data.SetCrisis(owner.Id, crisis) || !crisis) return;          // no change, or it just ended

            Tell(session, owner, "The network is collapsing", dark + " of " + total + " cells are dark. Desperate measures are on the table.", 0, NotificationSeverity.Urgent);
            if (raider != null) Tell(session, raider, "A network is being cornered", "Hurt them much more and they may have nothing left to lose.", 0, NotificationSeverity.Notice);
            data.RaiseCrisis(owner.Id);
            Log(session, owner.Name + " is in crisis");
        }

        // ---- Every day ----------------------------------------------------------------------------

        private static void Run(GameSession session)
        {
            var data = session.Data.Cells;
            for (int i = 0; i < data.Cells.Count; i++)
            {
                Cell cell = data.Cells.At(i);
                Player owner = session.GetPlayer(CellData.OwnerOf(session, cell));
                if (owner == null) continue;

                if (cell.Dark)
                {
                    if (cell.ParentId == 0 && session.Tick - cell.DarkSinceTick >= session.Clock.TicksFor(TimeSpan.FromDays(data.FoundingRecoveryDays)))
                        BringBack(session, cell, owner);
                    continue;
                }

                Discover(session, data, cell, owner);
                if (cell.ParentId != 0 && data.StatusOf(cell) == CellStatus.Active) Supply(session, data, cell, owner);
            }
        }

        // Only somebody investigating the right region can find a cell. Nothing passive does, so a network is not swept up by accident.
        private static void Discover(GameSession session, CellData data, Cell cell, Player owner)
        {
            var windows = session.Data.Detection.Investigations;
            PlayerMask known = cell.KnownBy;
            for (int i = 0; i < windows.Count; i++)
            {
                Investigation w = windows.At(i);
                if (w.RegionId != cell.RegionId || w.Player == owner.Id || known.Contains(w.Player)) continue;
                if (session.Tick < w.StartTick || session.Tick > w.EndTick || !session.Random.Chance(data.DiscoverChancePerDay * w.Strength)) continue;

                known = known.With(w.Player);
                PlayerId finder = w.Player;
                data.Cells.Modify(cell.Id, (ref Cell c) => { c.KnownBy = c.KnownBy.With(finder); });
                session.Data.Organizations.Modify(cell.OrgId, (ref Organization o) => { o.KnownBy = o.KnownBy.With(finder); });
                Player p = session.GetPlayer(finder);
                if (p != null) Tell(session, p, "Hidden cell found", NameOf(session, w.OrgId) + " has found " + NameOf(session, cell.OrgId) + " operating in " + PlaceOf(session, cell.RegionId) + ".", cell.RegionId, NotificationSeverity.Notice);
                Log(session, finder + " found cell " + cell.Id + " (" + NameOf(session, cell.OrgId) + ")");
            }
        }

        private static void Supply(GameSession session, CellData data, Cell cell, Player owner)
        {
            if (!session.Data.OrgEconomy.TryGetLocalPool(cell.OrgId, out StatBlock store)) return;
            // People out on operations still count, or the cell would be topped up while they are away.
            float people = store.Get(StatIds.Personnel) + Committed(session, cell.OrgId, StatIds.Personnel);
            Move(owner.Resources, store, StatIds.Personnel, Math.Min(data.PersonnelSupplyPerDay, data.PersonnelPerCell - people));
            Move(owner.Resources, store, StatIds.Equipment, Math.Min(data.EquipmentSupplyPerDay, data.EquipmentPerCell - store.Get(StatIds.Equipment)));
        }

        private static float Committed(GameSession session, int orgId, string resourceId)
        {
            var operations = session.Data.Operations;
            float sum = 0f;
            for (int i = 0; i < operations.Operations.Count; i++)
            {
                Operation o = operations.Operations.At(i);
                if (o.ExecutorOrgId != orgId || o.State == OperationState.Resolved || o.State == OperationState.Cancelled) continue;
                if (!operations.Templates.TryGet(o.TemplateKey, out OperationTemplate t)) continue;
                for (int m = 0; m < o.MilestonesPaid && m < t.Milestones.Count; m++)
                    if (t.Milestones[m].cost != null)
                        foreach (ResourceCostDef c in t.Milestones[m].cost) if (c.id == resourceId) sum += c.amount;
            }
            return sum;
        }

        // ---- Small things ------------------------------------------------------------------------------

        private static StatBlock StoreOf(GameSession session, Cell cell, Player owner)
            => session.Data.OrgEconomy.TryGetLocalPool(cell.OrgId, out StatBlock store) ? store : owner?.Resources;

        private static void Move(StatBlock from, StatBlock to, string id, float amount)
        {
            amount = Math.Min(amount, from.Get(id));
            if (amount <= 0f) return;
            from.Add(id, -amount);
            to.Add(id, amount);
        }

        private static bool TryFindIn(GameSession session, int regionId, Predicate<Cell> match, out Cell cell)
        {
            var cells = session.Data.Cells.Cells;
            for (int i = 0; i < cells.Count; i++)
            {
                cell = cells.At(i);
                if (cell.RegionId == regionId && match(cell)) return true;
            }
            cell = default;
            return false;
        }

        private static bool TryRegion(GameSession session, Operation operation, out int regionId)
        {
            regionId = operation.Target.Kind == EntityKind.Region ? operation.Target.Value : 0;
            if (regionId == 0) Log(session, operation.TemplateKey + " needs a region target");
            return regionId != 0;
        }

        private static string NameOf(GameSession session, int orgId) => session.Data.Organizations.TryGet(orgId, out Organization o) ? o.Name : "an unknown group";
        private static string PlaceOf(GameSession session, int regionId) => session.Data.Regions.TryGet(regionId, out Region r) ? r.Name : "an unknown place";
        private static void Log(GameSession session, string text) => session.Data.Operations.Log?.Invoke("[Cells] " + text);

        private static void Tell(GameSession session, Player player, string title, string body, int regionId, NotificationSeverity severity)
            => session.Notify(player, "intel", title, body, regionId != 0 ? EntityId.Region(regionId) : default, false, severity);
    }

    /// <summary>Cover names, picked to fit what the organization claims to be.</summary>
    internal static class CellNames
    {
        private static readonly string[] First =
        {
            "Halden", "Corvane", "Ostrel", "Marrow Bay", "Tidewell", "Brennick", "Sable", "Northlight", "Verrin", "Calder",
            "Ashgrove", "Pellworth", "Ironwick", "Lantern", "Quillon", "Redfern", "Stillwater", "Tamsin", "Umber", "Wexley",
        };

        public static string For(GameSession session, OrgRole roles)
        {
            string[] last =
                (roles & OrgRole.Charity) != 0 ? new[] { "Relief", "Foundation", "Aid Network", "Trust" } :
                (roles & OrgRole.Militant) != 0 ? new[] { "Brigade", "Column", "Front", "Vanguard" } :
                (roles & OrgRole.Finance) != 0 ? new[] { "Holdings", "Exchange", "Capital", "Remittance" } :
                (roles & OrgRole.Cyber) != 0 ? new[] { "Systems", "Networks", "Data Services", "Hosting" } :
                new[] { "Trading", "Logistics", "Group", "Services" };

            string name = "";
            for (int attempt = 0; attempt < 30; attempt++)
            {
                name = First[session.Random.Next(First.Length)] + " " + last[session.Random.Next(last.Length)];
                bool taken = false;
                var orgs = session.Data.Organizations;
                for (int i = 0; i < orgs.Count && !taken; i++) taken = orgs.At(i).Name == name;
                if (!taken) return name;
            }
            return name + " " + session.Random.Next(100, 1000);
        }
    }
}
