using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using RogueAI.Sim;

/// <summary>
/// The Blue cells map layer: an icon for every cell the viewed player knows about, and a curved link from
/// each one to the cell it answers to. A link is only drawn when both ends and the link itself are known.
/// It follows the tree in session.Data.Cells to any depth and writes nothing back.
///
/// Put it on an empty child of the Earth, next to the MapIconLayer object and with the same transform
/// (local position 0, no rotation, scale 1). Icons go through the MapIconLayer, so hover, click and the
/// info panel work the same as for assets.
/// </summary>
[RequireComponent(typeof(MeshFilter))]
[RequireComponent(typeof(MeshRenderer))]
public class CellNetworkLayer : MonoBehaviour
{
    [SerializeField] private MapIconLayer icons;
    [SerializeField, Tooltip("Knows where each state is on the map.")] private HeatMapController places;
    [SerializeField] private HudBootstrap hud;
    [SerializeField] private Shader linkShader;
    [SerializeField, Tooltip("Same value as on the MapIconLayer.")] private float sphereRadius = 1f;
    [SerializeField, Tooltip("How high long links rise, as a share of the globe's radius.")] private float arcHeight = 0.12f;
    [SerializeField] private float linkWidthPx = 2.5f;
    [SerializeField] private Color linkColor = new Color(0.35f, 0.68f, 1f, 0.9f);

    private const string Prefix = "cell_";

    private GameSession _session;
    private Material _material;
    private Mesh _mesh;
    private bool _visible, _dirty = true;
    private readonly HashSet<string> _shown = new HashSet<string>();
    private readonly HashSet<string> _wanted = new HashSet<string>();
    private readonly List<Vector3> _points = new List<Vector3>();
    private readonly List<Vector3> _next = new List<Vector3>();
    private readonly List<Vector3> _info = new List<Vector3>();
    private readonly List<Color> _colors = new List<Color>();
    private readonly List<int> _triangles = new List<int>();

    public bool Visible => _visible;
    public event Action<bool> VisibleChanged;

    private void Start()
    {
        var host = GameSessionBehaviour.Instance;
        _session = host != null ? host.Session : null;
        if (_session == null || icons == null || places == null || linkShader == null)
        {
            Debug.LogError("CellNetworkLayer: needs a GameSession, the MapIconLayer, the HeatMapController and the CellLink shader.");
            _session = null;
            enabled = false;
            return;
        }

        icons.EnsureStyle("cell_hq", 11, new Color(0.62f, 0.86f, 1f), 34f);
        icons.EnsureStyle("cell", 12, new Color(0.35f, 0.68f, 1f), 24f);
        icons.EnsureStyle("cell_dark", 13, new Color(0.55f, 0.60f, 0.68f), 24f);
        icons.IconClicked += OnIconClicked;

        _material = new Material(linkShader);
        _material.SetFloat("_WidthPx", linkWidthPx);
        _mesh = new Mesh { name = "CellLinks", indexFormat = IndexFormat.UInt32 };
        GetComponent<MeshFilter>().sharedMesh = _mesh;
        var r = GetComponent<MeshRenderer>();
        r.sharedMaterial = _material;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.enabled = false;

        _session.Data.Cells.Cells.Added += OnCell;
        _session.Data.Cells.Cells.Changed += OnCell;
        _session.Data.Cells.Cells.Removed += OnCell;
        _session.ViewerChanged += OnViewer;
        _session.TickCompleted += OnTick;
    }

    private void OnDestroy()
    {
        if (_session != null)
        {
            _session.Data.Cells.Cells.Added -= OnCell;
            _session.Data.Cells.Cells.Changed -= OnCell;
            _session.Data.Cells.Cells.Removed -= OnCell;
            _session.ViewerChanged -= OnViewer;
            _session.TickCompleted -= OnTick;
            icons.IconClicked -= OnIconClicked;
        }
        Destroy(_material); Destroy(_mesh);
    }

    private void OnCell(int id) => _dirty = true;
    private void OnTick(int tick) => _dirty = true;                  // the people and equipment in the info text
    private void OnViewer(Player previous, Player current) => _dirty = true;

    public void SetVisible(bool on)
    {
        if (!enabled || _session == null || on == _visible) return;
        _visible = on;
        GetComponent<MeshRenderer>().enabled = on;
        _dirty = true;
        if (!on) Rebuild();
        VisibleChanged?.Invoke(on);
        Diagnose();
    }
    public void UsePlaces(HeatMapController source) { if (source != null) places = source; _dirty = true; }
    private void Diagnose()
    {
        if (_session == null) { Debug.Log("[Cells] layer is off: Start() failed, look for a red error above"); return; }
        var data = _session.Data.Cells;
        Player viewer = _session.Viewer;
        string text = "[Cells] viewer " + (viewer != null ? viewer.Name : "nobody") + ", component enabled " + enabled + ", " + data.Cells.Count + " cells exist";
        for (int i = 0; i < data.Cells.Count; i++)
        {
            Cell c = data.Cells.At(i);
            text += "\n  cell " + c.Id + ", org " + c.OrgId + ", region " + c.RegionId
                + ", known to viewer: " + (viewer != null && c.KnownBy.Contains(viewer.Id))
                + ", has a map position: " + TryPlace(c, out Vector2 at) + " " + at;
        }
        foreach (var h in FindObjectsOfType<HeatMapController>(true))
            text += "\n  controller on '" + h.name + "', enabled " + h.enabled + ", active " + h.gameObject.activeInHierarchy
                + ", states mapped " + h.MappedStates + (h == places ? "  <- the one cells use" : "");
        Debug.Log(text);
    }

    private void LateUpdate()
    {
        if (_visible && _dirty) Rebuild();
    }

    // ---- Building ----------------------------------------------------------------------------

    private void Rebuild()
    {
        _dirty = false;
        _wanted.Clear();
        _points.Clear(); _next.Clear(); _info.Clear(); _colors.Clear(); _triangles.Clear();

        Player viewer = _session.Viewer;
        var data = _session.Data.Cells;
        if (_visible && viewer != null)
        {
            for (int i = 0; i < data.Cells.Count; i++)
            {
                Cell cell = data.Cells.At(i);
                if (!cell.KnownBy.Contains(viewer.Id) || !TryPlace(cell, out Vector2 at)) continue;
                CellStatus status = data.StatusOf(cell);
                PutIcon(cell, status, at, CellData.OwnerOf(_session, cell) == viewer.Id);

                if (cell.ParentId != 0 && cell.LinkKnownBy.Contains(viewer.Id) && data.Cells.TryGet(cell.ParentId, out Cell parent)
                    && parent.KnownBy.Contains(viewer.Id) && TryPlace(parent, out Vector2 from))
                    AddLink(from, at, status != CellStatus.Active);
            }
        }

        _shown.ExceptWith(_wanted);
        foreach (string id in _shown) icons.RemoveIcon(id);
        _shown.Clear();
        _shown.UnionWith(_wanted);

        _mesh.Clear();
        _mesh.SetVertices(_points);
        _mesh.SetNormals(_next);
        _mesh.SetUVs(0, _info);
        _mesh.SetColors(_colors);
        _mesh.SetTriangles(_triangles, 0, false);
        _mesh.bounds = new Bounds(Vector3.zero, Vector3.one * sphereRadius * 3f);
    }

    // x = longitude, y = latitude. Cells in the same state get different spots.
    private bool TryPlace(Cell cell, out Vector2 lonLat)
    {
        lonLat = default;
        if (!places.TryGetPlace(cell.RegionId, cell.Id, out Vector2 uv)) return false;
        lonLat = new Vector2((uv.x - 0.5f) * 360f, (uv.y - 0.5f) * 180f);
        return true;
    }

    private void PutIcon(Cell cell, CellStatus status, Vector2 at, bool mine)
    {
        string id = Prefix + cell.Id;
        string type = status == CellStatus.Dark ? "cell_dark" : cell.ParentId == 0 && mine ? "cell_hq" : "cell";
        string title = _session.Data.Organizations.TryGet(cell.OrgId, out Organization org) ? org.Name : "Unknown group";
        _wanted.Add(id);

        if (icons.TryGet(id, out MapIcon old))
        {
            if (old.type == type) { old.name = title; old.detail = Describe(cell, status, mine); return; }
            icons.RemoveIcon(id);
        }
        icons.AddIcon(new MapIcon
        {
            id = id, name = title, type = type, lat = at.y, lon = at.x, priority = 100, pinned = true, detail = Describe(cell, status, mine),
        });
    }

    private string Describe(Cell cell, CellStatus status, bool mine)
    {
        string place = _session.Data.Regions.TryGet(cell.RegionId, out Region r) ? r.Name : "?";
        if (!mine) return "Hidden cell in " + place + (status == CellStatus.Dark ? "\nBroken up" : "\nActive");
        string text = place + "\n" + (status == CellStatus.Active ? "In contact" : status == CellStatus.CutOff ? "Out of contact: acting on its own" : "Dark: needs rebuilding");
        if (_session.Data.OrgEconomy.TryGetLocalPool(cell.OrgId, out StatBlock store))
            text += "\nPeople available: " + store.Get(StatIds.Personnel).ToString("0") + "\nEquipment: " + store.Get(StatIds.Equipment).ToString("0.#");
        return text;
    }

    private Vector3 ToLocal(Vector2 lonLat)
    {
        float lon = lonLat.x * Mathf.Deg2Rad, lat = lonLat.y * Mathf.Deg2Rad, ring = Mathf.Cos(lat);
        return new Vector3(ring * Mathf.Cos(lon), Mathf.Sin(lat), ring * Mathf.Sin(lon));     // same convention as MapIconLayer
    }

    // The shortest way round the globe, rising in the middle so long links stand clear of short ones.
    private void AddLink(Vector2 from, Vector2 to, bool cutOff)
    {
        Vector3 a = ToLocal(from), b = ToLocal(to);
        float degrees = Vector3.Angle(a, b);
        if (degrees < 0.05f) return;
        int steps = Mathf.Clamp(Mathf.CeilToInt(degrees / 1.5f), 8, 96);
        float rise = arcHeight * Mathf.Clamp01(degrees / 90f);

        Vector3 Point(float t) => Vector3.Slerp(a, b, t) * (sphereRadius * (1.002f + rise * Mathf.Sin(Mathf.PI * Mathf.Clamp01(t))));

        int first = _points.Count;
        for (int i = 0; i <= steps; i++)
        {
            float t = i / (float)steps;
            const float Ahead = 0.002f;
            Vector3 p = Point(t);
            // Slerp stops at the ends, so the last point looks back and continues straight on.
            Vector3 further = i < steps ? Point(t + Ahead) : p + (p - Point(t - Ahead));
            for (int side = -1; side <= 1; side += 2)
            {
                _points.Add(p); _next.Add(further); _info.Add(new Vector3(side, t * degrees, cutOff ? 1f : 0f)); _colors.Add(linkColor);
            }
            if (i == steps) break;
            int v = first + i * 2;
            _triangles.Add(v); _triangles.Add(v + 1); _triangles.Add(v + 2);
            _triangles.Add(v + 1); _triangles.Add(v + 3); _triangles.Add(v + 2);
        }
    }

    // Clicking a cell opens its state, which also makes that state the target for Raid Cell or Rebuild Dark Cell.
    private void OnIconClicked(MapIcon icon)
    {
        if (!icon.id.StartsWith(Prefix) || !int.TryParse(icon.id.Substring(Prefix.Length), out int id)) return;
        if (hud != null && _session.Data.Cells.Cells.TryGet(id, out Cell cell)) hud.ShowOrganization(cell.OrgId, RogueAI.Sim.EntityId.Region(cell.RegionId));
    }
}
