using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using RogueAI.Sim;

/// <summary>
/// The heat map: activity as the viewed player knows it, drawn over the globe as overlapping soft dots.
///
///   Detected   what this player's organizations have noticed (pings; they fade)
///   Own        traces this player's operations have left, which others could find
///   Leads      a ring in each region this player holds a lead in
///
/// The sim only knows which region something is in. Dots are scattered over the region at fixed
/// pseudo-random spots, so they do not reveal anything more exact and do not jump around between ticks.
///
/// It reads the data layer and writes nothing back. While hidden it costs nothing. While shown it redraws a
/// small world texture when a tick has passed, and the globe reads that texture once per pixel.
/// </summary>
public class HeatMapController : MonoBehaviour
{
    public const int Detected = 0, Own = 1, Leads = 2, LayerCount = 3;

    [Serializable]
    public class Layer
    {
        public string label;
        public bool visible = true;
        [Tooltip("How quickly the colour climbs as dots pile up.")] public float gain = 3.2f;
        [Tooltip("Left = nothing (keep it transparent), right = hottest. Alpha is opacity.")] public Gradient ramp;
        public bool enabled = true;
    }

    [Header("Scene")]
    [SerializeField] private Renderer globe;
    [SerializeField] private Texture2D stateIdMap;
    [SerializeField] private Shader dotsShader;
    [SerializeField] private Shader overlayShader;

    [Header("Look")]
    [SerializeField, Range(0.3f, 10f), Tooltip("Size of one dot, in degrees on the globe.")] private float dotRadius = 3.8f;
    [SerializeField, Range(0f, 1f), Tooltip("0 = flat discs, 1 = full blur.")] private float softness = 1f;
    [SerializeField, Range(0f, 1f), Tooltip("Opacity of the level lines. 0 = off.")] private float levelLines = 0f;
    [SerializeField, Range(3, 16)] private int levels = 8;
    [SerializeField, Range(0f, 1f)] private float darkenLand = 0.45f;
    [SerializeField, Range(0f, 1f)] private float darkenSea = 0.3f;
    [SerializeField] private bool showAtSea = false;
    [SerializeField, Range(0.5f, 6f)] private float leadRingRadius = 2.2f;
    [SerializeField] private Layer[] layers = DefaultLayers();

    [Header("Setup")]
    [SerializeField, Tooltip("Activity one dot stands for. Smaller = more dots.")] private float activityPerDot = 0.04f;
    [SerializeField] private int textureWidth = 2048;
    [SerializeField] private float minSecondsBetweenRedraws = 0.25f;
    [Tooltip("Tick these if the heat map comes out mirrored or upside down compared with the states.")]
    [SerializeField] private bool flipU, flipV;
    [Tooltip("-1 = just after the globe's own material.")]
    [SerializeField] private int renderQueue = -1;

    private const int Ids = 256 * 256;
    private const int SpotsPerRegion = 32;

    // Fixed spots in each region (map uv), found once from the ID map.
    private readonly Vector2[][] _spots = new Vector2[Ids][];

    private GameSession _session;
    private Material _dots, _overlay;
    private Texture2D _rampTex;
    private RenderTexture _density;
    private Mesh _mesh;
    private CommandBuffer _commands;
    private readonly List<Vector3> _positions = new List<Vector3>();
    private readonly List<Vector3> _corners = new List<Vector3>();
    private readonly List<Color> _weights = new List<Color>();
    private readonly List<int> _triangles = new List<int>();
    private bool _visible, _dirty = true, _lookDirty = true;
    private float _nextRedraw;

    public bool Visible => _visible;
    /// <summary>Raised when the map is shown or hidden.</summary>
    public event Action<bool> VisibleChanged;

    public string LabelOf(int layer) => layers[layer].label;
    public bool IsLayerVisible(int layer) => layers[layer].visible;
    public bool IsLayerEnabled(int layer) => layers[layer].enabled;
    public void SetLayerVisible(int layer, bool on) { layers[layer].visible = on; _dirty = true; }

    // ---- Lifetime -------------------------------------------------------------------------

    private void Awake()
    {
        if (layers == null || layers.Length != LayerCount) layers = DefaultLayers();
    }

    private void Start()
    {
        var host = GameSessionBehaviour.Instance;
        _session = host != null ? host.Session : null;
        if (_session == null || globe == null || stateIdMap == null || dotsShader == null || overlayShader == null)
        {
            Debug.LogError("HeatMapController: needs a GameSession, the globe renderer, the state ID map and both shaders.");
            _session = null;
            enabled = false;
            return;
        }
        if (stateIdMap.filterMode != FilterMode.Point)
            Debug.LogWarning("HeatMapController: the ID map's filter mode is not Point, so region borders will read wrong ids.");

        _dots = new Material(dotsShader);
        _overlay = new Material(overlayShader) { name = "Heat map (runtime)" };
        _rampTex = new Texture2D(256, 4, TextureFormat.RGBA32, false, false) { name = "HeatRamps", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        _density = new RenderTexture(textureWidth, textureWidth / 2, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
        {
            name = "HeatDensity", filterMode = FilterMode.Bilinear, wrapModeU = TextureWrapMode.Repeat, wrapModeV = TextureWrapMode.Clamp, useMipMap = false,
        };
        _density.Create();
        _mesh = new Mesh { name = "HeatDots", indexFormat = IndexFormat.UInt32 };
        _mesh.MarkDynamic();
        _commands = new CommandBuffer { name = "Heat map" };

        FindSpots();

        _session.TickCompleted += OnTick;
        _session.ViewerChanged += OnViewer;
    }

    private void OnDestroy()
    {
        if (_session != null) { _session.TickCompleted -= OnTick; _session.ViewerChanged -= OnViewer; }
        if (_overlay != null && globe != null) RemoveOverlay();
        if (_density != null) { _density.Release(); Destroy(_density); }
        _commands?.Release();
        Destroy(_dots); Destroy(_overlay); Destroy(_rampTex); Destroy(_mesh);
    }

    private void OnValidate() { _lookDirty = true; _dirty = true; }
    private void OnTick(int tick) => _dirty = true;
    private void OnViewer(Player previous, Player current) { _dirty = true; _nextRedraw = 0f; }

    // ---- Showing and hiding ---------------------------------------------------------------

    public void SetVisible(bool on)
    {
        if (!enabled || _overlay == null || on == _visible) return;
        _visible = on;
        if (on) { AddOverlay(); _dirty = true; _nextRedraw = 0f; }
        else RemoveOverlay();
        VisibleChanged?.Invoke(on);
    }

    // An extra material on a one-submesh renderer draws the same mesh again, on top.
    private void AddOverlay()
    {
        var materials = new List<Material>();
        globe.GetSharedMaterials(materials);
        if (materials.Contains(_overlay)) return;
        int baseQueue = materials.Count > 0 && materials[0] != null ? materials[0].renderQueue : 2000;
        _overlay.renderQueue = renderQueue >= 0 ? renderQueue : baseQueue + 1;
        materials.Add(_overlay);
        globe.sharedMaterials = materials.ToArray();
    }

    private void RemoveOverlay()
    {
        var materials = new List<Material>();
        globe.GetSharedMaterials(materials);
        if (materials.Remove(_overlay)) globe.sharedMaterials = materials.ToArray();
    }

    private void LateUpdate()
    {
        if (!_visible) return;
        if (_lookDirty) ApplyLook();
        if (!_dirty || Time.unscaledTime < _nextRedraw) return;
        _dirty = false;
        _nextRedraw = Time.unscaledTime + minSecondsBetweenRedraws;
        CollectDots();
        DrawDots();
    }

    // ---- Where dots can go --------------------------------------------------------------------

    // Reads the ID map once, a strip at a time (it does not need Read/Write enabled), and keeps a random
    // sample of each region's pixels. Pixels near the poles count for less because they cover less ground.
    private void FindSpots()
    {
        if (!stateIdMap.isReadable)
        {
            Debug.LogError("[HeatMap] tick Read/Write on the import settings of '" + stateIdMap.name + "'. Without it no dots or cells can be placed.");
            return;
        }

        Color32[] pixels = stateIdMap.GetPixels32();      // straight from memory: no colour conversion, no filtering
        int width = stateIdMap.width, height = stateIdMap.height;
        var seen = new int[Ids];
        uint random = 2463534242;                         // fixed seed: the same spots every time

        for (int y = 0; y < height; y++)
        {
            float v = (y + 0.5f) / height;
            uint keep = (uint)(Mathf.Clamp01(Mathf.Cos((v - 0.5f) * Mathf.PI)) * 65535f);
            int line = y * width;
            for (int x = 0; x < width; x++)
            {
                Color32 c = pixels[line + x];
                int id = c.r | (c.g << 8);
                if (id == 0) continue;
                random ^= random << 13; random ^= random >> 17; random ^= random << 5;
                if (seen[id] > 0 && (random & 0xFFFF) > keep) continue;

                Vector2[] spots = _spots[id] ?? (_spots[id] = new Vector2[SpotsPerRegion]);
                int n = seen[id]++;
                int slot = n < SpotsPerRegion ? n : (int)((random >> 8) % (uint)(n + 1));
                if (slot < SpotsPerRegion) spots[slot] = new Vector2((x + 0.5f) / width, v);
            }
        }

        int mapped = 0;
        for (int id = 1; id < Ids; id++)
        {
            Vector2[] spots = _spots[id];
            if (spots == null) continue;
            mapped++;
            int n = Mathf.Min(seen[id], SpotsPerRegion);
            for (int i = n; i < SpotsPerRegion; i++) spots[i] = spots[i % n];     // tiny region: reuse what there is
            for (int i = SpotsPerRegion - 1; i > 0; i--)                          // shuffle, so the first few are spread out
            {
                random ^= random << 13; random ^= random >> 17; random ^= random << 5;
                int j = (int)(random % (uint)(i + 1));
                (spots[i], spots[j]) = (spots[j], spots[i]);
            }
        }

        var regions = _session.Data.Regions;
        int missing = 0;
        string examples = "";
        for (int i = 0; i < regions.Count; i++)
        {
            Region r = regions.At(i);
            if (r.Id > 0 && r.Id < Ids && _spots[r.Id] != null) continue;
            if (missing++ < 8) examples += " " + r.Name + " (" + r.Id + ")";
        }
        Debug.Log("[HeatMap] '" + stateIdMap.name + "' " + width + "x" + height + " " + stateIdMap.format + ": " + mapped + " states in the image, "
                + regions.Count + " in the game, " + missing + " not found." + examples);
    }

    // ---- Data -> dots ---------------------------------------------------------------------------

    private void CollectDots()
    {
        _positions.Clear(); _corners.Clear(); _weights.Clear(); _triangles.Clear();
        Player viewer = _session.Viewer;
        if (viewer == null) return;
        var data = _session.Data;

        if (layers[Detected].visible)
            for (int i = 0; i < data.Regions.Count; i++)
            {
                int id = data.Regions.At(i).Id;
                Scatter(id, 0, data.Detection.PingStrength(_session, viewer, id), Detected);
            }

        if (layers[Own].visible)
            for (int i = 0; i < data.Traces.Traces.Count; i++)
            {
                Trace t = data.Traces.Traces.At(i);
                if (t.Offender == viewer.Id) Scatter(t.RegionId, t.Id, t.StrengthAt(_session.Tick), Own);
            }

        /*
        if (layers[Leads].visible)
            for (int i = 0; i < data.Detection.Leads.Count; i++)
            {
                Lead lead = data.Detection.Leads.At(i);
                if (lead.Player == viewer.Id && TrySpots(lead.RegionId, out Vector2[] spots))
                    AddDot(spots[lead.Id % SpotsPerRegion], leadRingRadius, new Color(0f, 0f, 1f, 0f));
            }
            */
    }

    // One dot per unit of activity. The last one is partial, so fading activity thins out smoothly.
    // Something too big for the region's spots makes every dot stronger instead: a hot core.
    private void Scatter(int regionId, int firstSpot, float activity, int layer)
    {
        if (activity <= 0.001f || !TrySpots(regionId, out Vector2[] spots)) return;
        float unit = Mathf.Max(0.005f, activityPerDot, activity / SpotsPerRegion);
        int count = Mathf.Clamp(Mathf.CeilToInt(activity / unit - 0.001f), 1, SpotsPerRegion);
        for (int k = 0; k < count; k++)
        {
            float amount = Mathf.Min(unit, activity - unit * k);
            AddDot(spots[(firstSpot + k) % SpotsPerRegion], dotRadius, layer == Detected ? new Color(amount, 0f, 0f, 0f) : new Color(0f, amount, 0f, 0f));
        }
    }

    /// <summary>A fixed spot in a region, in map uv. The same seed always gives the same spot.</summary>
    public bool TryGetPlace(int regionId, int seed, out Vector2 uv)
    {
        uv = default;
        if (!TrySpots(regionId, out Vector2[] spots)) return false;
        uv = spots[seed % SpotsPerRegion];
        return true;
    }

    private bool TrySpots(int regionId, out Vector2[] spots)
    {
        spots = regionId > 0 && regionId < Ids ? _spots[regionId] : null;
        return spots != null;
    }

    private void AddDot(Vector2 at, float radius, Color weight)
    {
        AddQuad(at, radius, weight);
        // Draw it again on the other side when it hangs over the left or right edge of the map.
        float reach = radius / 360f / Mathf.Max(Mathf.Cos((at.y - 0.5f) * Mathf.PI), 0.12f);
        if (at.x < reach) AddQuad(new Vector2(at.x + 1f, at.y), radius, weight);
        else if (at.x > 1f - reach) AddQuad(new Vector2(at.x - 1f, at.y), radius, weight);
    }

    private void AddQuad(Vector2 at, float radius, Color weight)
    {
        int v = _positions.Count;
        for (int i = 0; i < 4; i++)
        {
            _positions.Add(new Vector3(at.x, at.y, 0f));
            _corners.Add(new Vector3((i & 1) * 2 - 1, (i >> 1) * 2 - 1, radius));
            _weights.Add(weight);
        }
        _triangles.Add(v); _triangles.Add(v + 2); _triangles.Add(v + 1);
        _triangles.Add(v + 1); _triangles.Add(v + 2); _triangles.Add(v + 3);
    }

    private void DrawDots()
    {
        _mesh.Clear();
        _mesh.SetVertices(_positions);
        _mesh.SetUVs(0, _corners);
        _mesh.SetColors(_weights);
        _mesh.SetTriangles(_triangles, 0, false);

        _dots.SetFloat("_Softness", softness);
        _commands.Clear();
        _commands.SetRenderTarget(_density);
        _commands.ClearRenderTarget(false, true, Color.clear);
        if (_positions.Count > 0) _commands.DrawMesh(_mesh, Matrix4x4.identity, _dots, 0, 0);
        RenderTexture previous = RenderTexture.active;
        Graphics.ExecuteCommandBuffer(_commands);
        RenderTexture.active = previous;
    }

    private void ApplyLook()
    {
        _lookDirty = false;
        for (int row = 0; row < LayerCount; row++)
            for (int x = 0; x < 256; x++)
                _rampTex.SetPixel(x, row, layers[row].ramp.Evaluate(x / 255f));
        _rampTex.Apply(false, false);

        _overlay.SetTexture("_HeatTex", _density);
        _overlay.SetTexture("_IdTex", stateIdMap);
        _overlay.SetTexture("_RampTex", _rampTex);
        _overlay.SetVector("_Gain", new Vector4(layers[Detected].gain, layers[Own].gain, layers[Leads].gain, 0f));
        _overlay.SetVector("_Contour", new Vector4(levelLines, levels, 0f, 0f));
        _overlay.SetVector("_Dim", new Vector4(darkenLand, darkenSea, showAtSea ? 1f : 0f, 0f));
        _overlay.SetVector("_Flip", new Vector4(flipU ? 1f : 0f, flipV ? 1f : 0f, 0f, 0f));
    }

    // ---- Default colours ------------------------------------------------------------------------

    private static Layer[] DefaultLayers() => new[]
    {
        // Weather radar: green, yellow, orange, red, magenta. For stepped bands, set the gradient's Mode to Fixed in the Inspector.
        new Layer { label = "Detected activity", gain = 3.2f, ramp = Ramp(
            (0f, new Color(0.24f, 0.92f, 0.35f), 0f), (0.10f, new Color(0.24f, 0.92f, 0.35f), 0.55f),
            (0.28f, new Color(0.04f, 0.59f, 0.20f), 0.78f), (0.42f, new Color(1f, 0.94f, 0.16f), 0.88f),
            (0.58f, new Color(1f, 0.59f, 0.08f), 0.92f), (0.74f, new Color(0.92f, 0.10f, 0.10f), 0.96f),
            (0.90f, new Color(0.78f, 0.12f, 0.78f), 0.98f), (1f, new Color(1f, 0.60f, 1f), 1f)), enabled = true},
        new Layer { label = "Your operations", gain = 3.2f, ramp = Ramp(
            (0f, new Color(0.16f, 0.47f, 0.86f), 0f), (0.35f, new Color(0.20f, 0.55f, 0.92f), 0.51f),
            (1f, new Color(0.59f, 0.90f, 1f), 0.90f)), enabled = true },
        new Layer { label = "Leads", gain = 3f, ramp = Ramp((0f, Color.white, 0f), (1f, Color.white, 1f)), enabled = false },
    };

    private static Gradient Ramp(params (float At, Color Color, float Alpha)[] stops)
    {
        var colors = new GradientColorKey[stops.Length];
        var alphas = new GradientAlphaKey[stops.Length];
        for (int i = 0; i < stops.Length; i++)
        {
            colors[i] = new GradientColorKey(stops[i].Color, stops[i].At);
            alphas[i] = new GradientAlphaKey(stops[i].Alpha, stops[i].At);
        }
        var g = new Gradient();
        g.SetKeys(colors, alphas);
        return g;
    }

    public int MappedStates { get { int n = 0; foreach (var s in _spots) if (s != null) n++; return n; } }
}
