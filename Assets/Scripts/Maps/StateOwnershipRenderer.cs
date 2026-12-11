using System.Collections.Generic;
using UnityEngine;
using Newtonsoft.Json;
using System.Linq;
using RogueAI.Sim;

public enum MapViewMode { State, National }

public class StateOwnershipRenderer : MonoBehaviour
{
    [SerializeField] private TextAsset stateIdLookupJson;
    [SerializeField] private TextAsset countryIdLookupJson;
    [SerializeField] private Renderer overlayRenderer;   // replaces the Material field
    private Material _mat;

    private const int PaletteSize = 256;

    [System.Serializable]
    private class StateInfo
    {
        public string name;
        public int? origin_country_id;
        public List<int> neighbors;   // new
    }

    [System.Serializable]
    private class CountryInfo
    {
        public string iso_a3;
        public string name;
    }

    private Dictionary<int, StateInfo> _states;
    private Texture2D _statePalette;   // static: built once, never changes
    private Texture2D _countryPalette; // static: built once, never changes
    private Texture2D _ownerTex;       // DYNAMIC: seeded from origin, mutated by conquest
    private Texture2D _controllerTex;       // DYNAMIC: seeded from origin, mutated by conquest

    public bool IsReady { get; private set; }
    public event System.Action OnOwnersChanged;

    private IReadOnlyTable<Region> _regions;
    private readonly HashSet<int> _dirty = new HashSet<int>();   // region ids touched since the last draw
    private bool _bound;

    public int GetOwner(int stateId) =>
        _regions != null && _regions.TryGet(stateId, out Region r) ? r.NationId : 0;

    public int GetController(int stateId) =>
        _regions != null && _regions.TryGet(stateId, out Region r) ? r.ControllerNationId : 0;

    private void Start()
    {
        _mat = overlayRenderer.material;   // same instance PoliticalMapController gets
        _states = JsonConvert.DeserializeObject<Dictionary<int, StateInfo>>(stateIdLookupJson.text);

        var countries = JsonConvert.DeserializeObject<Dictionary<int, CountryInfo>>(countryIdLookupJson.text);

        _statePalette = BuildHashPalette(_states.Keys);
        _countryPalette = BuildHashPalette(countries.Keys);
        _ownerTex = CreateEmptyIdTexture();
        _controllerTex = CreateEmptyIdTexture();

        var stateAdj = new Dictionary<int, HashSet<int>>();
        var countryAdj = new Dictionary<int, HashSet<int>>();
        foreach (var kv in _states)
        {
            int ca = kv.Value.origin_country_id ?? 0;

            //Build initial region dictionary

            if (kv.Value.neighbors == null) continue;
            foreach (int nb in kv.Value.neighbors)
            {
                AddEdge(stateAdj, kv.Key, nb);
                if (ca == 0 || !_states.TryGetValue(nb, out var other)) continue;
                int cb = other.origin_country_id ?? 0;
                if (cb != 0 && cb != ca) { AddEdge(countryAdj, ca, cb); AddEdge(countryAdj, cb, ca); }
            }
        }

        _statePalette   = BuildColoredPalette(_states.Keys, stateAdj);
        _countryPalette = BuildColoredPalette(countries.Keys, countryAdj);

        _mat.SetTexture("_StatePaletteTex", _statePalette);
        _mat.SetTexture("_CountryPaletteTex", _countryPalette);
        _mat.SetTexture("_OwnerTex", _ownerTex);
        _mat.SetTexture("_ControllerTex", _controllerTex);
        BindToData();

        IsReady = true;
        OnOwnersChanged?.Invoke();
    }

    private void BindToData()
    {
        var host = GameSessionBehaviour.Instance;
        if (host == null || host.Session == null)
        {
            Debug.LogError("StateOwnershipRenderer: no GameSession yet. Check that the simulation host exists and builds the world in Awake.");
            return;
        }

        _regions = host.Session.Data.Regions;

        // Fill both textures from the table as it is right now...
        for (int i = 0; i < _regions.Count; i++) _dirty.Add(_regions.At(i).Id);
        FlushDirty(raiseEvent: false);

        // ...then follow changes. Handlers only note the id; the work happens in LateUpdate.
        _regions.Added += OnRegionTouched;
        _regions.Changed += OnRegionTouched;
        _regions.Removed += OnRegionTouched;     // the row is gone, so its texel is written back to 0
        _bound = true;

        Debug.Log("Detected " + _regions.Count + " states.");
        int firstId = _regions.Count > 0 ? _regions.At(0).Id : -1;
        Debug.Log($"[Ownership] regions={_regions.Count}, firstId={firstId}, " +
                $"owner={(firstId >= 0 ? GetOwner(firstId) : -1)}, " +
                $"texel R={(firstId >= 0 ? _ownerTex.GetPixel(firstId % PaletteSize, firstId / PaletteSize).r * 255f : -1)}");
    }

    public void SetViewMode(MapViewMode mode)
    {
        _mat.SetFloat("_ColorizeByCountry", mode == MapViewMode.National ? 1f : 0f);
    }

    public void SetPoliticalLayerVisibility(bool visability) {
        if(visability)
            _mat.SetFloat("_FillAlpha", 1f);
        else {
            _mat.SetFloat("_FillAlpha", 0f);
        }
    }

    private Texture2D CreateEmptyIdTexture()
    {
        var tex = new Texture2D(PaletteSize, PaletteSize, TextureFormat.RGBA32, false, true)
        {
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        tex.SetPixels32(new Color32[PaletteSize * PaletteSize]);
        tex.Apply(false, false);
        return tex;
    }

    private Texture2D BuildHashPalette(IEnumerable<int> ids)
    {
        var tex = new Texture2D(PaletteSize, PaletteSize, TextureFormat.RGBA32, false, true)
        {
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        var colors = new Color32[PaletteSize * PaletteSize];

        foreach (int id in ids)
        {
            int x = id % PaletteSize;
            int y = id / PaletteSize;
            colors[y * PaletteSize + x] = HashColor(id);
        }

        tex.SetPixels32(colors);
        tex.Apply(false, false);
        return tex;
    }

    private static Color32 PackId(int id) =>
        new Color32((byte)(id & 0xFF), (byte)((id >> 8) & 0xFF), 0, 255);

    private static Color32 HashColor(int id)
    {
        float hue = Mathf.Abs(Mathf.Sin(id * 12.9898f) * 43758.5453f) % 1f;
        return Color.HSVToRGB(hue, 0.45f, 0.9f);
    }

    private const int SwatchCount = 20;

    private static Color32[] BuildSwatches()
    {
        var swatches = new Color32[SwatchCount];
        for (int h = 0; h < SwatchCount; h++)
        {
            bool even = h % 2 == 0;   // hue-adjacent swatches also differ in brightness
            swatches[h] = Color.HSVToRGB(h / (float)SwatchCount,
                                        even ? 0.55f : 0.80f,
                                        even ? 0.95f : 0.75f);
        }
        return swatches;
    }

    private Texture2D BuildColoredPalette(IEnumerable<int> ids, Dictionary<int, HashSet<int>> adjacency)
    {
        var swatches = BuildSwatches();
        var assigned = new Dictionary<int, int>();
        var useCount = new int[SwatchCount];

        // Most-connected regions first (Welsh-Powell), so the hard cases get free swatches
        var ordered = ids.OrderByDescending(id => adjacency.TryGetValue(id, out var n) ? n.Count : 0)
                        .ThenBy(id => id);

        foreach (int id in ordered)
        {
            var neighborUse = new int[SwatchCount];
            if (adjacency.TryGetValue(id, out var neighbors))
                foreach (int nb in neighbors)
                    if (assigned.TryGetValue(nb, out int c)) neighborUse[c]++;

            // Prefer a swatch no neighbor uses; among those, the least used overall
            int best = 0;
            for (int c = 1; c < SwatchCount; c++)
                if (neighborUse[c] * 100000 + useCount[c] < neighborUse[best] * 100000 + useCount[best])
                    best = c;

            assigned[id] = best;
            useCount[best]++;
        }

        var tex = new Texture2D(PaletteSize, PaletteSize, TextureFormat.RGBA32, false, true)
        {
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        var colors = new Color32[PaletteSize * PaletteSize];
        foreach (var kvp in assigned)
            colors[(kvp.Key / PaletteSize) * PaletteSize + (kvp.Key % PaletteSize)] = swatches[kvp.Value];
        tex.SetPixels32(colors);
        tex.Apply(false, false);
        return tex;
    }

    private static void AddEdge(Dictionary<int, HashSet<int>> g, int a, int b)
    {
        if (!g.TryGetValue(a, out var set)) g[a] = set = new HashSet<int>();
        set.Add(b);
    }

    private void OnDestroy()
    {
        if (_regions == null) return;
        _regions.Added -= OnRegionTouched;
        _regions.Changed -= OnRegionTouched;
        _regions.Removed -= OnRegionTouched;
    }

    // Runs inside whatever changed the table (often a tick). Do nothing here but note the id.
    private void OnRegionTouched(int regionId) => _dirty.Add(regionId);

    private void LateUpdate()
    {
        if (_bound && _dirty.Count > 0) FlushDirty(raiseEvent: true);
    }

    // Writes the texels for every dirty region, uploads each texture once, and
    // tells listeners (DynamicBorderMesh) only if some OWNER changed. A change of
    // controller alone does not move a border, so it does not rebuild the mesh.
    private void FlushDirty(bool raiseEvent)
    {
        bool ownerChanged = false;

        foreach (int id in _dirty)
        {
            if (id < 0 || id >= PaletteSize * PaletteSize) { Debug.LogWarning($"Region id {id} does not fit the {PaletteSize}x{PaletteSize} id texture."); continue; }

            int x = id % PaletteSize;
            int y = id / PaletteSize;

            Color32 owner = PackId(GetOwner(id));
            Color32 before = _ownerTex.GetPixel(x, y);
            if (before.r != owner.r || before.g != owner.g) ownerChanged = true;

            _ownerTex.SetPixel(x, y, owner);
            _controllerTex.SetPixel(x, y, PackId(GetController(id)));
        }
        _dirty.Clear();

        _ownerTex.Apply(false, false);
        _controllerTex.Apply(false, false);

        if (raiseEvent && ownerChanged) OnOwnersChanged?.Invoke();
    }
}