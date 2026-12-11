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
    [SerializeField] private Simulator simulator;                    // for the speed-button highlight

    private VisualElement _root, _panelLayer, _windowLayer;
    private GameSession _session;
    private ResourceBarPresenter _resources;
    private TimeControlsPresenter _time;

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
            (StatIds.Money, "Money"), (StatIds.Compute, "Compute"));

        var opsButton = _root.Q<Button>("btn-ops");
        if (opsButton != null) opsButton.clicked += ToggleOperations;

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
    }

    /// <summary>
    /// What is selected on the map right now. Your Country Picker sets it when the
    /// player clicks (EntityId.Region(id), or EntityId.Asset(id) later). The operations
    /// window uses it as the target of a new operation.
    /// </summary>
    public RogueAI.Sim.EntityId SelectedTarget { get; set; }

    public void ToggleOperations()
        => OperationsWindowPresenter.Toggle(operationsWindowTemplate, _windowLayer, _session, () => SelectedTarget);

    public CountryPanelPresenter ShowRegion(int regionId, bool nationTab = false)
    {
        SelectedTarget = RogueAI.Sim.EntityId.Region(regionId);
        return CountryPanelPresenter.Open(countryPanelTemplate, _panelLayer, _session, regionId, nationTab);
    }
}
