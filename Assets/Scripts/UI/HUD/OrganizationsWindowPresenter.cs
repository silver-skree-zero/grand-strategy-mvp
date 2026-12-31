using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UIElements;
using RogueAI.Sim;

/// <summary>
/// Drives one instance of OrganizationsWindow.uxml: a scrollable list of
/// organizations with an icon each, and an information section for the one you select.
///
///   Yours   organizations you control (they appear in the operations window)
///   Others  organizations you know exist but do not control (neutral, foreign)
///
/// It only READS the data layer, and redraws at most five times a second when an
/// organization, who controls it, or an operation changes, so nothing here runs
/// inside the tick. Configuring your organizations, and infiltrating or acquiring
/// other ones, are later additions to the detail section.
///
/// Icons: pass a lookup from role to texture (or null). A role with no texture gets a
/// coloured two-letter tile, so the list is readable before any art exists.
/// </summary>
public sealed class OrganizationsWindowPresenter
{
    private const int MaxOperationLines = 6;

    // Order that picks the one role an icon shows, most specific first.
    private static readonly OrgRole[] IconPriority =
    {
        OrgRole.Militant, OrgRole.Criminal, OrgRole.Intelligence, OrgRole.Cyber, OrgRole.Military, OrgRole.LawEnforcement,
        OrgRole.Diplomacy, OrgRole.Religious, OrgRole.Finance, OrgRole.Media, OrgRole.Manufacturing, OrgRole.Research,
        OrgRole.Infrastructure, OrgRole.Services, OrgRole.Charity, OrgRole.Corporate,
    };

    // Fallback tile for each role: letters and colour.
    private static readonly Dictionary<OrgRole, (string Code, Color Color)> Tiles = new Dictionary<OrgRole, (string, Color)>
    {
        { OrgRole.Intelligence,   ("IN", new Color(0.35f, 0.30f, 0.62f)) },
        { OrgRole.Cyber,          ("CY", new Color(0.12f, 0.52f, 0.55f)) },
        { OrgRole.Military,       ("MI", new Color(0.55f, 0.28f, 0.25f)) },
        { OrgRole.LawEnforcement, ("LE", new Color(0.25f, 0.38f, 0.60f)) },
        { OrgRole.Diplomacy,      ("DI", new Color(0.30f, 0.50f, 0.35f)) },
        { OrgRole.Finance,        ("FI", new Color(0.55f, 0.48f, 0.20f)) },
        { OrgRole.Corporate,      ("CO", new Color(0.40f, 0.40f, 0.44f)) },
        { OrgRole.Research,       ("RE", new Color(0.50f, 0.32f, 0.55f)) },
        { OrgRole.Media,          ("ME", new Color(0.58f, 0.38f, 0.20f)) },
        { OrgRole.Infrastructure, ("IF", new Color(0.35f, 0.45f, 0.50f)) },
        { OrgRole.Government,     ("GV", new Color(0.30f, 0.34f, 0.50f)) },
        { OrgRole.Charity,        ("CH", new Color(0.55f, 0.30f, 0.38f)) },
        { OrgRole.Civilian,       ("CV", new Color(0.35f, 0.45f, 0.38f)) },
        { OrgRole.Manufacturing,  ("MF", new Color(0.48f, 0.42f, 0.32f)) },
        { OrgRole.Services,       ("SV", new Color(0.32f, 0.46f, 0.46f)) },
        { OrgRole.Religious,      ("RL", new Color(0.52f, 0.44f, 0.60f)) },
        { OrgRole.Criminal,       ("CR", new Color(0.42f, 0.20f, 0.30f)) },
        { OrgRole.Militant,       ("MT", new Color(0.60f, 0.22f, 0.16f)) },
    };

    private readonly TemplateContainer _container;
    private readonly VisualElement _window;
    private readonly GameSession _session;
    private readonly Func<OrgRole, Texture2D> _iconFor;

    private readonly ScrollView _list;
    private readonly Label _count, _dName, _dSub, _dNote, _opsTitle, _delTitle;
    private readonly VisualElement _dIcon, _dRows, _dOps, _dDel;
    private readonly Button _tabYours, _tabOthers;
    private readonly IVisualElementScheduledItem _poll;

    private readonly List<Organization> _shown = new List<Organization>();

    private Player _viewer;
    private bool _othersTab;
    private int _selectedId;                  // 0 = nothing selected
    private bool _dirty = true;
    private bool _closed;

    // ---------------------------------------------------------------------------------

    /// <summary>Opens the window, or closes it if it is already open.</summary>
    public static OrganizationsWindowPresenter Toggle(VisualTreeAsset template, VisualElement layer, GameSession session, Func<OrgRole, Texture2D> iconFor = null)
    {
        if (template == null || layer == null || session == null) return null;

        var existing = layer.Q<VisualElement>("org-window");
        if (existing != null && existing.userData is OrganizationsWindowPresenter open && !open._closed)
        {
            open.Close();
            return null;
        }

        TemplateContainer container = template.Instantiate();
        container.style.flexShrink = 0;
        layer.Add(container);
        return new OrganizationsWindowPresenter(container, session, iconFor);
    }

    private OrganizationsWindowPresenter(TemplateContainer container, GameSession session, Func<OrgRole, Texture2D> iconFor)
    {
        _container = container;
        _session = session;
        _iconFor = iconFor;
        _viewer = session.Viewer;

        _window = container.Q<VisualElement>("org-window");
        _window.userData = this;

        _list = container.Q<ScrollView>("org-list");
        _count = container.Q<Label>("org-count");
        _tabYours = container.Q<Button>("org-tab-yours");
        _tabOthers = container.Q<Button>("org-tab-others");
        _dIcon = container.Q<VisualElement>("org-d-icon");
        _dName = container.Q<Label>("org-d-name");
        _dSub = container.Q<Label>("org-d-sub");
        _dRows = container.Q<VisualElement>("org-d-rows");
        _opsTitle = container.Q<Label>("org-d-ops-title");
        _dOps = container.Q<VisualElement>("org-d-ops");
        _dNote = container.Q<Label>("org-d-note");
        _delTitle = container.Q<Label>("org-d-del-title");
        _dDel = container.Q<VisualElement>("org-d-del");

        container.Q<Button>("org-close").clicked += Close;
        _tabYours.clicked += () => SelectTab(false);
        _tabOthers.clicked += () => SelectTab(true);

        var data = _session.Data;
        data.Organizations.Added += OnRowChanged;
        data.Organizations.Changed += OnRowChanged;
        data.Organizations.Removed += OnRowChanged;
        data.Operations.Operations.Added += OnRowChanged;
        data.Operations.Operations.Changed += OnRowChanged;
        data.Delegation.Settings.Added += OnRowChanged;
        data.Delegation.Settings.Changed += OnRowChanged;
        data.Delegation.Settings.Removed += OnRowChanged;
        _session.Ownership.Changed += OnOwnershipChanged;
        _session.ViewerChanged += OnViewerChanged;

        container.RegisterCallback<DetachFromPanelEvent>(_ => Release());
        _poll = _window.schedule.Execute(() => { if (_dirty) Refresh(); }).Every(200);
        Refresh();
    }

    public void Close() => _container.RemoveFromHierarchy();   // Release() runs on detach

    private void Release()
    {
        if (_closed) return;
        _closed = true;
        _poll.Pause();
        var data = _session.Data;
        data.Organizations.Added -= OnRowChanged;
        data.Organizations.Changed -= OnRowChanged;
        data.Organizations.Removed -= OnRowChanged;
        data.Operations.Operations.Added -= OnRowChanged;
        data.Operations.Operations.Changed -= OnRowChanged;
        data.Delegation.Settings.Added -= OnRowChanged;
        data.Delegation.Settings.Changed -= OnRowChanged;
        data.Delegation.Settings.Removed -= OnRowChanged;
        _session.Ownership.Changed -= OnOwnershipChanged;
        _session.ViewerChanged -= OnViewerChanged;
    }

    // Run inside whatever changed the data (often a tick): note it and return.
    private void OnRowChanged(int id) => _dirty = true;
    private void OnOwnershipChanged(RogueAI.Sim.EntityId e, PlayerId a, PlayerId b, PlayerId c, PlayerId d) { if (e.Kind == EntityKind.Organization) _dirty = true; }
    private void OnViewerChanged(Player previous, Player current) { _viewer = current; _selectedId = 0; _dirty = true; }

    private void SelectTab(bool others)
    {
        _othersTab = others;
        _selectedId = 0;
        _tabYours.EnableInClassList("active", !others);
        _tabOthers.EnableInClassList("active", others);
        Refresh();
    }

    // ---- Which organizations belong where -----------------------------------------

    // "Yours" means you control it (owner, or the player who compromised it). Today owner
    // and controller are the same; this is the one place to change if that ever differs.
    private bool IsYours(Organization org)
        => _viewer != null && _session.Ownership.GetController(RogueAI.Sim.EntityId.Organization(org.Id)) == _viewer.Id;

    private bool IsKnown(Organization org)
        => _viewer != null && org.KnownBy.Contains(_viewer.Id);

    // ---- Drawing -------------------------------------------------------------------------

    private void Refresh()
    {
        _dirty = false;
        var orgs = _session.Data.Organizations;

        _shown.Clear();
        for (int i = 0; i < orgs.Count; i++)
        {
            Organization org = orgs.At(i);
            bool yours = IsYours(org);
            if (_othersTab ? (!yours && IsKnown(org)) : yours) _shown.Add(org);
        }
        _shown.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        _count.text = (_othersTab ? "KNOWN ORGANIZATIONS  (" : "YOUR ORGANIZATIONS  (") + _shown.Count + ")";

        // Rebuild the list, keeping the scroll position.
        Vector2 offset = _list.scrollOffset;
        _list.contentContainer.Clear();
        foreach (Organization org in _shown) _list.Add(Item(org));
        if (_shown.Count == 0)
        {
            var empty = new Label(_othersTab ? "No other organizations are known to you yet." : "You do not control any organizations.");
            empty.AddToClassList("item-sub");
            empty.style.whiteSpace = WhiteSpace.Normal;
            _list.Add(empty);
        }
        _list.schedule.Execute(() => _list.scrollOffset = offset);

        BuildDetail();
    }

    private VisualElement Item(Organization org)
    {
        var item = new VisualElement();
        item.AddToClassList("list-item");
        item.AddToClassList("org-item");
        item.EnableInClassList("selected", org.Id == _selectedId);

        var icon = new VisualElement();
        icon.AddToClassList("org-icon");
        ApplyIcon(icon, org.Roles);
        item.Add(icon);

        var text = new VisualElement();
        text.AddToClassList("item-text");
        var name = new Label(org.Name);
        name.AddToClassList("item-main");
        var sub = new Label(NationName(org.HomeNationId) + "  -  " + RoleSummary(org.Roles, 2));
        sub.AddToClassList("item-sub");
        text.Add(name); text.Add(sub);
        item.Add(text);

        int id = org.Id;
        item.RegisterCallback<ClickEvent>(_ => { _selectedId = id; Refresh(); });
        return item;
    }

    private void BuildDetail()
    {
        _dRows.Clear();
        _dOps.Clear();
        _dDel.Clear();

        if (_selectedId == 0 || !_session.Data.Organizations.TryGet(_selectedId, out Organization org))
        {
            _selectedId = 0;
            _dName.text = "Select an organization";
            _dSub.text = "";
            _dIcon.style.backgroundImage = StyleKeyword.None;
            _dIcon.style.backgroundColor = new Color(1f, 1f, 1f, 0.07f);
            SetText(_dIcon, "");
            _opsTitle.AddToClassList("hidden");
            _delTitle.AddToClassList("hidden");
            _dNote.text = "";
            return;
        }

        bool yours = IsYours(org);

        _dName.text = org.Name;
        _dSub.text = NationName(org.HomeNationId);
        ApplyIcon(_dIcon, org.Roles);

        AddRow("Home nation", NationName(org.HomeNationId));
        AddRow("Sector", org.IsGovernment ? "Government" : "Private");
        AddRow("Roles", RoleSummary(org.Roles, 99));
        if (!string.IsNullOrEmpty(org.Subdomain)) AddRow("Focus", org.Subdomain);
        AddRow("Status", yours ? "Under your control" : "Not under your control");
        AddCellRows(org, yours);
        if (yours) AddStockpileRows(org);

        _opsTitle.EnableInClassList("hidden", !yours);
        if (yours) BuildOperations(org);

        _delTitle.EnableInClassList("hidden", !yours);
        if (yours) BuildDelegation(org);

        _dNote.text = yours ? "" : "You can see that it exists. Infiltrating or acquiring it will be possible later.";
    }

    private void AddCellRows(Organization org, bool yours)
    {
        var cells = _session.Data.Cells;
        if (!cells.TryGetByOrg(org.Id, out Cell cell) || !cell.KnownBy.Contains(_viewer.Id)) return;

        if (_session.Data.Regions.TryGet(cell.RegionId, out Region place)) AddRow("Based in", place.Name + ", " + NationName(place.NationId));
        CellStatus status = cells.StatusOf(cell);
        AddRow("Cell", status == CellStatus.Dark ? (yours ? "Dark: needs rebuilding" : "Broken up")
                    : !yours ? "Active"
                    : status == CellStatus.CutOff ? "Out of contact, acting on its own" : "In contact");

        string above = "Unknown";
        if (cell.LinkKnownBy.Contains(_viewer.Id))
            above = cell.ParentId == 0 ? "Nobody: founding cell"
                : cells.Cells.TryGet(cell.ParentId, out Cell parent) && _session.Data.Organizations.TryGet(parent.OrgId, out Organization boss) ? boss.Name : "Unknown";
        AddRow("Answers to", above);

        if (!yours) return;
        int below = -1;                              // the visit counts the cell itself
        cells.VisitNetwork(cell.Id, (c, depth) => below++);
        AddRow("Cells below it", below.ToString());
    }

    /// <summary>Opens the window on one organization, or switches to it if the window is already open.</summary>
    public static void Show(VisualTreeAsset template, VisualElement layer, GameSession session, Func<OrgRole, Texture2D> iconFor, int orgId)
    {
        var window = layer.Q<VisualElement>("org-window")?.userData as OrganizationsWindowPresenter;
        if (window == null || window._closed) window = Toggle(template, layer, session, iconFor);
        if (window == null || !session.Data.Organizations.TryGet(orgId, out Organization org)) return;
        window.SelectTab(!window.IsYours(org));
        window._selectedId = orgId;
        window.Refresh();
    }

    // What this organization can draw on: the national stockpile of its home nation, and your own pool.
    // A Capacity shows what is free out of its size (people and compute that are out on operations are not).
    private void AddStockpileRows(Organization org)
    {
        var catalog = _session.Data.Economy.Resources;
        for (int i = 0; i < catalog.Count; i++)
        {
            Resource r = catalog.All[i];
            StatBlock pool = _session.Data.OrgEconomy.PoolFor(_session, org.Id, r);
            //if (r.Scope == ResourceScope.Player) pool = _viewer.Resources;
            //else if (org.HomeNationId != 0) _session.Data.Stockpiles.TryGetNation(org.HomeNationId, out pool);
            if (pool == null) continue;

            string text = Mathf.RoundToInt(pool.Get(r.Id)).ToString("N0");
            if (r.Kind == ResourceKind.Capacity) text += " of " + Mathf.RoundToInt(pool.Get(r.CapacityKey)).ToString("N0");
            AddRow(r.Name, text);
        }
    }

    // ---- Delegation: how much this organization may do without being told ----------------------

    private static readonly float[] RiskSteps = { 0.3f, 0.5f, 0.7f };
    private static readonly string[] RiskNames = { "Low", "Medium", "High" };

    private void BuildDelegation(Organization org)
    {
        DelegationSetting setting = default;
        bool configured = _session.Data.Delegation.Settings.TryGet(org.Id, out setting);
        DelegationLevel level = configured ? setting.Level : DelegationLevel.Off;
        OperationTier maxTier = configured ? setting.MaxAutoTier : OperationTier.Minor;
        float risk = configured ? setting.RiskTolerance : 0.5f;
        int orgId = org.Id;

        var bar = new VisualElement();
        bar.AddToClassList("tab-bar");
        AddLevelButton(bar, "Off", DelegationLevel.Off, level, orgId, maxTier, risk);
        AddLevelButton(bar, "Ask", DelegationLevel.Ask, level, orgId, maxTier, risk);
        AddLevelButton(bar, "Auto", DelegationLevel.Auto, level, orgId, maxTier, risk);
        _dDel.Add(bar);

        if (level == DelegationLevel.Auto)
        {
            int step = 0;
            for (int i = 0; i < RiskSteps.Length; i++) if (Mathf.Abs(RiskSteps[i] - risk) < 0.01f) step = i;

            AddCycleRow("Starts on its own", maxTier.ToString() + " operations",
                () => Send(orgId, DelegationLevel.Auto, maxTier == OperationTier.Minor ? OperationTier.Major : OperationTier.Minor, risk));
            AddCycleRow("Risk it will accept", RiskNames[step],
                () => Send(orgId, DelegationLevel.Auto, maxTier, RiskSteps[(step + 1) % RiskSteps.Length]));
        }

        var note = new Label(level == DelegationLevel.Off ? "It does only what you order."
                           : level == DelegationLevel.Ask ? "It will suggest operations in your inbox and wait for your answer."
                           : "It starts low-risk operations itself and asks about the rest.");
        note.AddToClassList("ops-desc");
        _dDel.Add(note);
    }

    private void AddLevelButton(VisualElement bar, string text, DelegationLevel value, DelegationLevel current, int orgId, OperationTier tier, float risk)
    {
        var button = new Button(() => Send(orgId, value, tier, risk)) { text = text };
        button.AddToClassList("tab");
        button.EnableInClassList("active", value == current);
        bar.Add(button);
    }

    private void AddCycleRow(string label, string value, Action onClick)
    {
        var row = new VisualElement();
        row.AddToClassList("row");
        var l = new Label(label); l.AddToClassList("row-label");
        var b = new Button(onClick) { text = value };
        b.AddToClassList("hud-button");
        row.Add(l); row.Add(b);
        _dDel.Add(row);
    }

    private void Send(int orgId, DelegationLevel level, OperationTier tier, float risk)
    {
        if (_viewer?.Controller is HumanController human)
            human.Submit(new SetDelegationCommand { OrgId = orgId, Level = level, MaxAutoTier = tier, RiskTolerance = risk });
    }

    private void BuildOperations(Organization org)
    {
        var table = _session.Data.Operations.Operations;
        int active = 0, listed = 0;
        for (int i = 0; i < table.Count; i++)
        {
            Operation op = table.At(i);
            if (op.ExecutorOrgId != org.Id || !op.KnownBy.Contains(_viewer.Id)) continue;
            if (op.State != OperationState.Preparing && op.State != OperationState.Ready && op.State != OperationState.Executing) continue;
            active++;
            if (listed >= MaxOperationLines) continue;
            listed++;

            _session.Data.Operations.Templates.TryGet(op.TemplateKey, out OperationTemplate template);
            string state = op.State == OperationState.Preparing ? (op.Stall == StallReason.None ? "Preparing" : "Stalled") : op.State.ToString();
            AddOperationLine(template != null ? template.Name : op.TemplateKey, state);
        }

        _opsTitle.text = active > 0 ? "OPERATIONS  (" + active + " active)" : "OPERATIONS";
        if (active == 0) AddOperationLine("None active", "");
        else if (active > listed) AddOperationLine("+ " + (active - listed) + " more", "");
    }

    // ---- Helpers --------------------------------------------------------------------------

    private void AddRow(string label, string value)
    {
        var row = new VisualElement();
        row.AddToClassList("row");
        var l = new Label(label); l.AddToClassList("row-label");
        var v = new Label(value); v.AddToClassList("row-value");
        row.Add(l); row.Add(v);
        _dRows.Add(row);
    }

    private void AddOperationLine(string name, string state)
    {
        var row = new VisualElement();
        row.AddToClassList("row");
        var l = new Label(name); l.AddToClassList("row-label");
        var v = new Label(state); v.AddToClassList("row-value");
        row.Add(l); row.Add(v);
        _dOps.Add(row);
    }

    private string NationName(int nationId)
        => nationId != 0 && _session.Data.Nations.TryGet(nationId, out Nation n) ? n.Name : "International";

    private static string RoleSummary(OrgRole roles, int max)
    {
        var sb = new StringBuilder();
        int n = 0;
        foreach (OrgRole role in IconPriority)
        {
            if ((roles & role) == 0) continue;
            if (n > 0) sb.Append(", ");
            sb.Append(RoleName(role));
            if (++n >= max) break;
        }
        return n == 0 ? "No role" : sb.ToString();
    }

    private static string RoleName(OrgRole role)
    {
        switch (role)
        {
            case OrgRole.LawEnforcement: return "Law enforcement";
            default: return role.ToString();
        }
    }

    // A texture from the lookup if there is one for the organization's main role,
    // otherwise a coloured tile with two letters.
    private void ApplyIcon(VisualElement icon, OrgRole roles)
    {
        OrgRole main = OrgRole.None;
        foreach (OrgRole role in IconPriority) if ((roles & role) != 0) { main = role; break; }

        Texture2D texture = (_iconFor != null && main != OrgRole.None) ? _iconFor(main) : null;
        if (texture != null)
        {
            icon.style.backgroundImage = new StyleBackground(texture);
            icon.style.backgroundColor = new Color(1f, 1f, 1f, 0.07f);
            SetText(icon, "");
        }
        else if (main != OrgRole.None && Tiles.TryGetValue(main, out var tile))
        {
            icon.style.backgroundImage = StyleKeyword.None;
            icon.style.backgroundColor = tile.Color;
            SetText(icon, tile.Code);
        }
        else
        {
            icon.style.backgroundImage = StyleKeyword.None;
            icon.style.backgroundColor = new Color(1f, 1f, 1f, 0.07f);
            SetText(icon, "?");
        }
    }

    // A plain VisualElement has no text, so the monogram lives in a Label child.
    private static void SetText(VisualElement icon, string text)
    {
        var label = icon.Q<Label>("icon-text");
        if (label == null)
        {
            if (string.IsNullOrEmpty(text)) return;
            label = new Label { name = "icon-text", pickingMode = PickingMode.Ignore };
            label.style.flexGrow = 1;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            label.style.color = Color.white;
            label.style.unityFontStyleAndWeight = FontStyle.Bold;
            icon.Add(label);
        }
        label.text = text;
        label.EnableInClassList("hidden", string.IsNullOrEmpty(text));
    }
}
