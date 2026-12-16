using System;
using UnityEngine.UIElements;
using RogueAI.Sim;

/// <summary>
/// Drives one instance of CountryPanel.uxml: a State tab and a Nation tab for
/// the selected region. It only READS the data layer. It refreshes (at most
/// five times a second) when a region, nation or occupation row changes, so
/// nothing here runs inside the simulation tick.
///
///   CountryPanelPresenter.Open(template, panelLayer, session, regionId);
///
/// Opening it again while a panel is showing reuses the same panel.
/// </summary>
public sealed class CountryPanelPresenter
{
    // ---- EDIT THIS TO MATCH YOUR REGION STRUCT -----------------------------------
    // One line per number to show. The State tab shows each value; the Nation tab
    // shows the total over all regions the nation owns.
    private static readonly (string Label, Func<Region, double> Get, Func<Double, String> Format)[] Stats =
    {
        ("Population",     r => r.Population, Count),
        ("Compute",        r => r.Compute, Count),
        ("Productivity",   r => r.Production, RoundedDollars),
        ("Infrastructure", r => r.Infrastructure, Count),
    };
    // -------------------------------------------------------------------------------

    private readonly TemplateContainer _container;
    private readonly VisualElement _panel;
    private readonly GameSession _session;
    private readonly Label _title, _subtitle, _banner;
    private readonly Button _tabState, _tabNation;
    private readonly VisualElement _stateBody, _nationBody, _stateRows, _nationRows;
    private readonly IVisualElementScheduledItem _poll;

    private int _regionId;
    private bool _nationTab;
    private bool _dirty = true;
    private bool _closed;

    public int RegionId => _regionId;

    public static CountryPanelPresenter Open(VisualTreeAsset template, VisualElement layer, GameSession session, int regionId, bool nationTab = false)
    {
        if (template == null || layer == null || session == null) return null;

        var existing = layer.Q<VisualElement>("country-panel");
        CountryPanelPresenter presenter;
        if (existing != null && existing.userData is CountryPanelPresenter open && !open._closed)
        {
            presenter = open;
        }
        else
        {
            TemplateContainer container = template.Instantiate();
            container.style.flexShrink = 0;
            layer.Add(container);
            presenter = new CountryPanelPresenter(container, session);
        }

        presenter.Show(regionId, nationTab);
        return presenter;
    }

    private CountryPanelPresenter(TemplateContainer container, GameSession session)
    {
        _container = container;
        _session = session;
        _panel = container.Q<VisualElement>("country-panel");
        _panel.userData = this;

        _title = container.Q<Label>("cp-title");
        _subtitle = container.Q<Label>("cp-subtitle");
        _banner = container.Q<Label>("cp-banner");
        _tabState = container.Q<Button>("tab-state");
        _tabNation = container.Q<Button>("tab-nation");
        _stateBody = container.Q<VisualElement>("cp-state-body");
        _nationBody = container.Q<VisualElement>("cp-nation-body");
        _stateRows = container.Q<VisualElement>("cp-state-rows");
        _nationRows = container.Q<VisualElement>("cp-nation-rows");

        _tabState.clicked += () => SelectTab(false);
        _tabNation.clicked += () => SelectTab(true);
        container.Q<Button>("cp-close").clicked += Close;

        var data = _session.Data;
        data.Regions.Changed += OnRowChanged;
        data.Nations.Changed += OnRowChanged;
        data.Occupations.Added += OnRowChanged;
        data.Occupations.Changed += OnRowChanged;
        data.Occupations.Removed += OnRowChanged;

        container.RegisterCallback<DetachFromPanelEvent>(_ => Release());
        _poll = _panel.schedule.Execute(() => { if (_dirty) Refresh(); }).Every(200);
    }

    public void Show(int regionId, bool nationTab)
    {
        _regionId = regionId;
        SelectTab(nationTab);
    }

    public void Close() => _container.RemoveFromHierarchy();   // Release() runs on detach

    private void Release()
    {
        if (_closed) return;
        _closed = true;
        _poll.Pause();
        var data = _session.Data;
        data.Regions.Changed -= OnRowChanged;
        data.Nations.Changed -= OnRowChanged;
        data.Occupations.Added -= OnRowChanged;
        data.Occupations.Changed -= OnRowChanged;
        data.Occupations.Removed -= OnRowChanged;
    }

    // Runs inside whatever changed the table (often a tick): note it and return.
    private void OnRowChanged(int id) => _dirty = true;

    private void SelectTab(bool nation)
    {
        _nationTab = nation;
        _tabState.EnableInClassList("active", !nation);
        _tabNation.EnableInClassList("active", nation);
        _stateBody.EnableInClassList("hidden", nation);
        _nationBody.EnableInClassList("hidden", !nation);
        Refresh();
    }

    private void Refresh()
    {
        _dirty = false;
        var data = _session.Data;

        if (!data.Regions.TryGet(_regionId, out Region region))
        {
            _title.text = "Unknown region";
            _subtitle.text = "";
            _banner.AddToClassList("hidden");
            _stateRows.Clear();
            _nationRows.Clear();
            return;
        }

        int owner = region.NationId;
        _title.text = region.Name;
        _subtitle.text = NationName(owner);

        if (data.Occupations.TryGet(_regionId, out Occupation occupation))
        {
            _banner.text = $"Occupied by {NationName(occupation.OccupierNationId)} since {occupation.StartUtc:yyyy-MM-dd}";
            _banner.RemoveFromClassList("hidden");
        }
        else _banner.AddToClassList("hidden");

        if (_nationTab) RefreshNation(owner);
        else RefreshState(region);
    }

    private void RefreshState(Region region)
    {
        _stateRows.Clear();
        AddRow(_stateRows, "Owner", NationName(region.NationId));
        AddRow(_stateRows, "Controller", NationName(region.ControllerNationId));
        foreach (var stat in Stats) 
            AddRow(_stateRows, stat.Label, stat.Format(stat.Get(region)));
    }

    private void RefreshNation(int nationId)
    {
        _nationRows.Clear();
        if (nationId == 0) { AddRow(_nationRows, "Nation", "None"); return; }

        var data = _session.Data;
        var regions = data.Regions;
        int owned = 0, underOccupation = 0, occupying = 0;
        var totals = new double[Stats.Length];

        for (int i = 0; i < regions.Count; i++)
        {
            Region r = regions.At(i);
            if (r.NationId == nationId)
            {
                owned++;
                if (r.ControllerNationId != nationId) underOccupation++;
                for (int k = 0; k < Stats.Length; k++) totals[k] += Stats[k].Get(r);
            }
            else if (r.ControllerNationId == nationId) occupying++;
        }

        string government = "None";
        if (data.Nations.TryGet(nationId, out Nation nation) && nation.Governor.IsValid)
        {
            Player player = _session.GetPlayer(nation.Governor);
            if (player != null) government = player.Name;
        }

        AddRow(_nationRows, "Nation", NationName(nationId));
        AddRow(_nationRows, "Player", government);
        AddRow(_nationRows, "Regions", owned.ToString("N0"));
        AddRow(_nationRows, "Under occupation", underOccupation.ToString("N0"));
        AddRow(_nationRows, "Occupying elsewhere", occupying.ToString("N0"));

        var heading = new Label("TOTALS");
        heading.AddToClassList("section-title");
        _nationRows.Add(heading);
        for (int k = 0; k < Stats.Length; k++)
            AddRow(_nationRows, Stats[k].Label, Stats[k].Format(totals[k]));
    }

    private string NationName(int nationId)
    {
        if (nationId == 0) return "None";
        return _session.Data.Nations.TryGet(nationId, out Nation nation) && !string.IsNullOrEmpty(nation.Name)
            ? nation.Name
            : "Nation " + nationId;
    }

    private static String Count(double val)
    {
        return val.ToString("N0");
    } 

    private static String RoundedDollars(double val)
    {
        if(val < 1000.0)
            return "$" + val.ToString("F1") + " million";
        if(val < 1000000.0)
            return "$" + (val / 1000.0).ToString("F1") + " billion";
        return "$" + (val / 1000000.0).ToString("F1") + " trillion";
    }

    private static void AddRow(VisualElement parent, string label, string value)
    {
        var row = new VisualElement();
        row.AddToClassList("row");
        var name = new Label(label);
        name.AddToClassList("row-label");
        var text = new Label(value);
        text.AddToClassList("row-value");
        row.Add(name);
        row.Add(text);
        parent.Add(row);
    }
}
