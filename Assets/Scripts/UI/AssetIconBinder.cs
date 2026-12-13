using System.Collections.Generic;
using UnityEngine;
using RogueAI.Sim;

/// <summary>
/// Makes the map icons for strategic assets a VIEW of session.Data.Assets.
/// Add it next to the MapIconLayer and assign the layer and the HudBootstrap.
///
///   - A row added to the table gets an icon; a removed row loses it.
///   - Only assets the viewing player knows about are drawn (it follows tag switching).
///   - Clicking an asset icon opens the asset panel and makes it the HUD's selected
///     target, which is what "Infiltrate Asset" and other asset-targeted operations use.
///
/// Table events only note an id; icons are added and removed in LateUpdate, never
/// inside a tick. If an icon with the same id is already in the layer (an asset
/// still listed in the old map_icons.json) it is reused, so nothing is doubled.
/// The icon type names match the layer's IconTypeStyle names.
/// </summary>
public class AssetIconBinder : MonoBehaviour
{
    [SerializeField] private MapIconLayer layer;
    [SerializeField] private HudBootstrap hud;

    private GameSession _session;
    private Table<Asset> _assets;
    private readonly HashSet<int> _dirty = new HashSet<int>();
    private readonly HashSet<int> _removed = new HashSet<int>();
    private readonly Dictionary<int, string> _keyById = new Dictionary<int, string>();

    private void Start()
    {
        var host = GameSessionBehaviour.Instance;
        _session = host != null ? host.Session : null;
        if (_session == null || layer == null)
        {
            Debug.LogError("AssetIconBinder: needs the simulation host and a MapIconLayer.");
            enabled = false;
            return;
        }

        _assets = _session.Data.Assets;
        _assets.Added += OnChanged;
        _assets.Changed += OnChanged;
        _assets.Removed += OnRemoved;
        _session.ViewerChanged += OnViewerChanged;
        layer.IconClicked += OnIconClicked;

        MarkAll();          // rows loaded before this component started
    }

    private void OnDestroy()
    {
        if (_assets != null) { _assets.Added -= OnChanged; _assets.Changed -= OnChanged; _assets.Removed -= OnRemoved; }
        if (_session != null) _session.ViewerChanged -= OnViewerChanged;
        if (layer != null) layer.IconClicked -= OnIconClicked;
    }

    // ---- Notifications: only remember ----------------------------------------

    private void OnChanged(int id) { _dirty.Add(id); _removed.Remove(id); }
    private void OnRemoved(int id) { _dirty.Remove(id); _removed.Add(id); }
    private void OnViewerChanged(Player previous, Player current) => MarkAll();

    private void MarkAll()
    {
        for (int i = 0; i < _assets.Count; i++) _dirty.Add(_assets.At(i).Id);
    }

    // ---- Flush ---------------------------------------------------------------------

    private void LateUpdate()
    {
        if (_dirty.Count == 0 && _removed.Count == 0) return;

        foreach (int id in _removed)
        {
            if (_keyById.TryGetValue(id, out string key)) { layer.RemoveIcon(key); _keyById.Remove(id); }
        }
        _removed.Clear();

        Player viewer = _session.Viewer;
        foreach (int id in _dirty)
        {
            if (!_assets.TryGet(id, out Asset asset)) continue;
            bool known = viewer != null && asset.KnownBy.Contains(viewer.Id);
            if (known) Upsert(asset);
            else if (_keyById.TryGetValue(id, out string key)) { layer.RemoveIcon(key); _keyById.Remove(id); }
        }
        _dirty.Clear();
    }

    private void Upsert(Asset asset)
    {
        RogueAI.Sim.EntityId entity = RogueAI.Sim.EntityId.Asset(asset.Id);
        _keyById[asset.Id] = asset.Key;

        if (layer.TryGet(asset.Key, out MapIcon icon))
        {
            icon.name = asset.Name;
            icon.detail = asset.Detail;
            icon.priority = PriorityOf(asset);
            icon.tag = entity;
            if (icon.lat != asset.Lat || icon.lon != asset.Lon) layer.SetPosition(asset.Key, asset.Lat, asset.Lon);
            return;
        }

        layer.AddIcon(new MapIcon
        {
            id = asset.Key,
            name = asset.Name,
            type = StyleName(asset.Kind),
            lat = asset.Lat,
            lon = asset.Lon,
            priority = PriorityOf(asset),
            country = IsoOf(asset.NationId),
            detail = asset.Detail,
            tag = entity,
        });
    }

    // ---- Selection --------------------------------------------------------------------

    private void OnIconClicked(MapIcon icon)
    {
        if (!(icon.tag is RogueAI.Sim.EntityId entity) || entity.Kind != EntityKind.Asset) return;   // cities and others: not a target
        if (hud != null) hud.ShowAsset(entity.Value);     // also makes it the selected target
        layer.Select(icon);
    }

    // ---- Mapping ------------------------------------------------------------------------

    // Placeholder until each kind has its own intensity scale: the seed's priority is the intensity.
    private static int PriorityOf(Asset asset) => Mathf.Clamp(Mathf.RoundToInt(asset.Intensity), 0, 100);

    private string IsoOf(int nationId)
        => nationId != 0 && _session.Data.Nations.TryGet(nationId, out Nation n) ? n.Iso3 : "";

    private static string StyleName(AssetKind kind)
    {
        switch (kind)
        {
            case AssetKind.DataCenter: return "datacenter";
            case AssetKind.Fab:        return "fab";
            case AssetKind.PowerPlant: return "power";
            case AssetKind.Base:       return "military";
            case AssetKind.Port:       return "port";
            case AssetKind.Spaceport:  return "spaceport";
            case AssetKind.Refinery:   return "refinery";
            case AssetKind.Lab:        return "lab";
            case AssetKind.Network:    return "network";
            case AssetKind.City:       return "city";
            case AssetKind.Capital:    return "capital";
            default:                   return "datacenter";
        }
    }
}
