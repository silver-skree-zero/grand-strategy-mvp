using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using RogueAI.Sim;

/// <summary>
/// Puts the HUD presenters to work. Add it to the same GameObject as the
/// UIDocument that uses HudRoot.uxml, then assign the country panel template
/// and (optionally) the Simulator for the speed-button highlight.
///
/// Your Country Picker opens the panel with one call:
///     hud.ShowRegion(stateId);                  // State tab
///     hud.ShowRegion(stateId, nationTab: true); // Nation tab
/// </summary>
[RequireComponent(typeof(UIDocument))]
public class HudBootstrap : MonoBehaviour
{
    [SerializeField] private VisualTreeAsset countryPanelTemplate;   // CountryPanel.uxml
    [SerializeField] private VisualTreeAsset operationsWindowTemplate; // OperationsWindow.uxml
    [SerializeField] private VisualTreeAsset organizationsWindowTemplate; // OperationsWindow.uxml
    [SerializeField] private VisualTreeAsset assetPanelTemplate; 
    [SerializeField] private VisualTreeAsset inboxWindowTemplate;          // InboxWindow.uxml
    [SerializeField] private List<OrgRoleIcon> orgRoleIcons = new List<OrgRoleIcon>();   // optional art; roles without one get a coloured tile
    [SerializeField] private Simulator simulator;                    // for the speed-button highlight
    [SerializeField] private HeatMapController heatMap;
    [SerializeField] private CellNetworkLayer cells;

    [System.Serializable]
    public class OrgRoleIcon { public OrgRole role; public Texture2D icon; }

    private VisualElement _root, _panelLayer, _windowLayer;
    private GameSession _session;
    private ResourceBarPresenter _resources;
    private TimeControlsPresenter _time;
    private InboxBadgePresenter _inboxBadge;

    public bool IsPointerOverUI
    {
        get
        {
            if (_root == null || _root.panel == null) return false;
            Vector2 screen = Input.mousePosition;
            Vector2 p = RuntimePanelUtils.ScreenToPanel(_root.panel, new Vector2(screen.x, Screen.height - screen.y));
            var hit = _root.panel.Pick(p);
            return hit != null && hit != _root;
        }
    }

    private void Start()
    {
        _root = GetComponent<UIDocument>().rootVisualElement;
        _panelLayer = _root.Q<VisualElement>("PanelLayer");
        _windowLayer = _root.Q<VisualElement>("WindowLayer");

        var host = GameSessionBehaviour.Instance;
        _session = host != null ? host.Session : null;
        if (_session == null)
        {
            Debug.LogError("HudBootstrap: no GameSession. Check that the simulation host exists and builds the world in Awake.");
            return;
        }

        _resources = new ResourceBarPresenter(_root.Q<VisualElement>("ResourceBar"), _session,
            (StatIds.Money, "Money"), (StatIds.Compute, "Compute"), (StatIds.Personnel, "Personnel"), (StatIds.Equipment, "Equipment"));

        var opsButton = _root.Q<Button>("btn-ops");
        if (opsButton != null) opsButton.clicked += ToggleOperations;

        var orgsButton = _root.Q<Button>("btn-orgs");
        if (orgsButton != null) orgsButton.clicked += ToggleOrganizations;

        var inboxButton = _root.Q<Button>("btn-inbox");
        if (inboxButton != null)
        {
            inboxButton.clicked += ToggleInbox;
            _inboxBadge = new InboxBadgePresenter(inboxButton, _session);
        }

        if (simulator != null) _time = new TimeControlsPresenter(_root, simulator);

        var v = _session.Viewer;
        Debug.Log($"Viewer={v?.Name} faction={v?.Faction} human={v?.Controller?.IsHuman}");
        var data = _session.Data;
        Debug.Log("Organizations: " + data.Organizations.Count + " Nations: " + data.Nations.Count);
        for (int i = 0; i < data.Organizations.Count; i++)
        {
            var o = data.Organizations.At(i);
            var owner = _session.Ownership.GetOwner(RogueAI.Sim.EntityId.Organization(o.Id));
            Debug.Log($"org {o.Id} {o.Name} nation={o.HomeNationId} owner={owner}");
        }
            
        if (data.TryFindNation("USA", out var usa))
            Debug.Log($"USA governor={usa.Governor} / {_session.GetPlayer(usa.Governor)?.Name}");

        new HeatMapHud(_root, heatMap);
        if (cells != null) cells.UsePlaces(heatMap);
        new CellNetworkHud(_root, cells);
    }

    #if UNITY_EDITOR
    private void Update()
    {
        if (_session == null || _session.Viewer == null || !Input.GetKeyDown(KeyCode.F9)) return;
        var v = _session.Viewer;
        _session.Notify(v, "alert",     "Test: info",   "A low-key message.", default, false, NotificationSeverity.Info);
        _session.Notify(v, "operation", "Test: notice", "Something is ready.\nSecond line.", RogueAI.Sim.EntityId.Region(1), false, NotificationSeverity.Notice);
        _session.Notify(v, "alert",     "Test: urgent", "This should also open an event window.", default, false, NotificationSeverity.Urgent);
    }
    #endif

    /// <summary>
    /// What is selected on the map right now. Your Country Picker sets it when the
    /// player clicks (EntityId.Region(id), or EntityId.Asset(id) later). The operations
    /// window uses it as the target of a new operation.
    /// </summary>
    public RogueAI.Sim.EntityId SelectedTarget { get; set; }

    // One window at a time: they are centered in the same layer and would sit on top of each other.
    private static readonly string[] WindowNames = { "ops-window", "org-window", "inbox-window" };

    public void ToggleOperations()
    {
        CloseWindowsExcept("ops-window");
        OperationsWindowPresenter.Toggle(operationsWindowTemplate, _windowLayer, _session, () => SelectedTarget);
    }

    public void ToggleOrganizations()
    {
        CloseWindowsExcept("org-window");
        OrganizationsWindowPresenter.Toggle(organizationsWindowTemplate, _windowLayer, _session, IconForRole);
    }

    public void ShowOrganization(int orgId, RogueAI.Sim.EntityId target)
    {
        CloseWindowsExcept("org-window");
        CloseInfoPanel("country-panel");
        CloseInfoPanel("asset-panel");
        SelectedTarget = target;
        OrganizationsWindowPresenter.Show(organizationsWindowTemplate, _windowLayer, _session, IconForRole, orgId);
    }

    public void ToggleInbox()
    {
        CloseWindowsExcept("inbox-window");
        InboxWindowPresenter.Toggle(inboxWindowTemplate, _windowLayer, _session, ShowSubject, OpenCategory);
    }

    private void CloseWindowsExcept(string keep)
    {
        foreach (string name in WindowNames)
        {
            if (name == keep) continue;
            var window = _windowLayer.Q<VisualElement>(name);
            if (window == null) continue;
            if (window.userData is OperationsWindowPresenter ops) ops.Close();
            else if (window.userData is OrganizationsWindowPresenter orgs) orgs.Close();
            else if (window.userData is InboxWindowPresenter inbox) inbox.Close();
        }
    }

    // What a message is about: a state, an asset, or an organization.
    private void ShowSubject(RogueAI.Sim.EntityId subject)
    {
        switch (subject.Kind)
        {
            case EntityKind.Asset:        ShowAsset(subject.Value); break;
            case EntityKind.Region:       ShowRegion(subject.Value); break;
            case EntityKind.Organization: ToggleOrganizations(); break;
        }
    }

    // The window a message category belongs to.
    private void OpenCategory(string kind)
    {
        if (kind == "operation") ToggleOperations();
        else if (kind == "delegation" || kind == "proposal") ToggleOrganizations();
    }

    private void CloseWindow(string name)
    {
        var window = _windowLayer.Q<VisualElement>(name);
        if (window == null) return;
        if (window.userData is OperationsWindowPresenter ops) ops.Close();
        else if (window.userData is OrganizationsWindowPresenter orgs) orgs.Close();
    }

    private Texture2D IconForRole(OrgRole role)
    {
        for (int i = 0; i < orgRoleIcons.Count; i++)
            if (orgRoleIcons[i].role == role && orgRoleIcons[i].icon != null) return orgRoleIcons[i].icon;
        return null;
    }

    public CountryPanelPresenter ShowRegion(int regionId, bool nationTab = false)
    {
        CloseInfoPanel("asset-panel");
        SelectedTarget = RogueAI.Sim.EntityId.Region(regionId);
        return CountryPanelPresenter.Open(countryPanelTemplate, _panelLayer, _session, regionId, nationTab);
    }

    /// <summary>Shows the asset panel and makes the asset the selected target. Replaces an open state / nation panel.</summary>
    public AssetPanelPresenter ShowAsset(int assetId)
    {
        CloseInfoPanel("country-panel");
        SelectedTarget = RogueAI.Sim.EntityId.Asset(assetId);
        return AssetPanelPresenter.Open(assetPanelTemplate, _panelLayer, _session, assetId);
    }

    // The info slot holds one panel at a time.
    private void CloseInfoPanel(string name)
    {
        var panel = _panelLayer.Q<VisualElement>(name);
        if (panel == null) return;
        if (panel.userData is CountryPanelPresenter country) country.Close();
        else if (panel.userData is AssetPanelPresenter asset) asset.Close();
    }
}
