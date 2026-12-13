using System.Text.RegularExpressions;
using UnityEngine.UIElements;
using RogueAI.Sim;

/// <summary>
/// Drives one instance of AssetPanel.uxml, the info panel shown when a strategic
/// asset's map icon is clicked. It only READS the data layer, and refreshes (at
/// most five times a second) when the asset, its state, a nation or an operation
/// changes, so nothing here runs inside the simulation tick.
///
///   AssetPanelPresenter.Open(template, panelLayer, session, assetId);
///
/// Shows: kind, where it sits, who owns it, who holds it right now (when an
/// occupier does), who plays that nation, its size (population for cities and
/// capitals), a description, and how many
/// operations you have running against it. If the asset is removed the panel closes.
/// </summary>
public sealed class AssetPanelPresenter
{
    // ---- EDIT THIS TO MATCH YOUR ASSET STRUCT --------------------------------------
    // Where a city's population comes from. Change it to whatever you name the field.
    private static long PopulationOf(Asset asset) => asset.Pop;

    private static bool IsCity(AssetKind kind) => kind == AssetKind.City || kind == AssetKind.Capital;
    // ---------------------------------------------------------------------------------

    private readonly TemplateContainer _container;
    private readonly VisualElement _panel, _rows;
    private readonly GameSession _session;
    private readonly Label _title, _subtitle, _banner, _detail;
    private readonly IVisualElementScheduledItem _poll;

    private int _assetId;
    private bool _dirty = true;
    private bool _closed;

    public int AssetId => _assetId;

    public static AssetPanelPresenter Open(VisualTreeAsset template, VisualElement layer, GameSession session, int assetId)
    {
        if (template == null || layer == null || session == null) return null;

        var existing = layer.Q<VisualElement>("asset-panel");
        AssetPanelPresenter presenter;
        if (existing != null && existing.userData is AssetPanelPresenter open && !open._closed)
        {
            presenter = open;
        }
        else
        {
            TemplateContainer container = template.Instantiate();
            container.style.flexShrink = 0;
            layer.Add(container);
            presenter = new AssetPanelPresenter(container, session);
        }

        presenter.Show(assetId);
        return presenter;
    }

    private AssetPanelPresenter(TemplateContainer container, GameSession session)
    {
        _container = container;
        _session = session;
        _panel = container.Q<VisualElement>("asset-panel");
        _panel.userData = this;

        _title = container.Q<Label>("ap-title");
        _subtitle = container.Q<Label>("ap-subtitle");
        _banner = container.Q<Label>("ap-banner");
        _detail = container.Q<Label>("ap-detail");
        _rows = container.Q<VisualElement>("ap-rows");

        container.Q<Button>("ap-close").clicked += Close;

        var data = _session.Data;
        data.Assets.Changed += OnRowChanged;
        data.Assets.Removed += OnRowChanged;
        data.Regions.Changed += OnRowChanged;        // occupation shows up as a region's controller changing
        data.Nations.Changed += OnRowChanged;
        data.Operations.Operations.Added += OnRowChanged;
        data.Operations.Operations.Changed += OnRowChanged;
        _session.ViewerChanged += OnViewerChanged;

        container.RegisterCallback<DetachFromPanelEvent>(_ => Release());
        _poll = _panel.schedule.Execute(() => { if (_dirty) Refresh(); }).Every(200);
    }

    public void Show(int assetId)
    {
        _assetId = assetId;
        Refresh();
    }

    public void Close() => _container.RemoveFromHierarchy();   // Release() runs on detach

    private void Release()
    {
        if (_closed) return;
        _closed = true;
        _poll.Pause();
        var data = _session.Data;
        data.Assets.Changed -= OnRowChanged;
        data.Assets.Removed -= OnRowChanged;
        data.Regions.Changed -= OnRowChanged;
        data.Nations.Changed -= OnRowChanged;
        data.Operations.Operations.Added -= OnRowChanged;
        data.Operations.Operations.Changed -= OnRowChanged;
        _session.ViewerChanged -= OnViewerChanged;
    }

    // Run inside whatever changed the table (often a tick): note it and return.
    private void OnRowChanged(int id) => _dirty = true;
    private void OnViewerChanged(Player previous, Player current) => _dirty = true;

    // ---- Drawing --------------------------------------------------------------------

    private void Refresh()
    {
        _dirty = false;
        var data = _session.Data;

        if (!data.Assets.TryGet(_assetId, out Asset asset)) { Close(); return; }   // destroyed or decommissioned

        // An asset you do not know about should not be on screen at all (the viewer changed).
        Player viewer = _session.Viewer;
        if (viewer == null || !asset.KnownBy.Contains(viewer.Id)) { Close(); return; }

        _title.text = asset.Name;
        _subtitle.text = KindName(asset.Kind) + (asset.NationId != 0 ? "  -  " + NationName(asset.NationId) : "");

        int controller = _session.Assets.ControllerNationOf(asset);
        bool occupied = controller != asset.OwnerNationId;
        _banner.text = occupied ? "Held by " + NationName(controller) + " (owned by " + NationName(asset.OwnerNationId) + ")" : "";
        _banner.EnableInClassList("hidden", !occupied);

        _rows.Clear();
        AddRow("Kind", KindName(asset.Kind));
        if (asset.RegionId != 0 && data.Regions.TryGet(asset.RegionId, out Region region)) AddRow("State", region.Name);
        AddRow("Owner", NationName(asset.OwnerNationId));
        if (occupied) AddRow("Held by", NationName(controller));
        AddRow("Run by", PlayerName(_session.Assets.ControllingPlayerOf(asset.Id)));
        if (IsCity(asset.Kind))
        {
            long population = PopulationOf(asset);
            AddRow("Population", population > 0 ? population.ToString("N0") : "Unknown");
        }
        else AddRow("Size", asset.Intensity.ToString("0"));
        AddRow("Your operations", ActiveOperations(asset.Id, viewer).ToString());

        _detail.text = asset.Detail ?? "";
    }

    private int ActiveOperations(int assetId, Player viewer)
    {
        var table = _session.Data.Operations.Operations;
        EntityId target = EntityId.Asset(assetId);
        int n = 0;
        for (int i = 0; i < table.Count; i++)
        {
            Operation op = table.At(i);
            if (!op.Target.Equals(target) || !op.KnownBy.Contains(viewer.Id)) continue;
            if (op.State == OperationState.Preparing || op.State == OperationState.Ready || op.State == OperationState.Executing) n++;
        }
        return n;
    }

    private string NationName(int nationId)
        => nationId != 0 && _session.Data.Nations.TryGet(nationId, out Nation n) ? n.Name : "None";

    private string PlayerName(PlayerId id)
        => id.IsValid ? (_session.GetPlayer(id)?.Name ?? "None") : "Nobody";

    private static string KindName(AssetKind kind)
    {
        string text = Regex.Replace(kind.ToString(), "(?<=[a-z])(?=[A-Z])", " ");
        return text.Substring(0, 1) + text.Substring(1).ToLowerInvariant();
    }

    private void AddRow(string label, string value)
    {
        var row = new VisualElement();
        row.AddToClassList("row");
        var l = new Label(label); l.AddToClassList("row-label");
        var v = new Label(value); v.AddToClassList("row-value");
        row.Add(l); row.Add(v);
        _rows.Add(row);
    }
}
