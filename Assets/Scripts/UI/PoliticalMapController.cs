using UnityEngine;
using RogueAI.Sim;

public class PoliticalMapController : MonoBehaviour
{
    [SerializeField] private CountryPicker picker;
    [SerializeField] private Renderer overlayRenderer;
    [SerializeField] private Texture2D idMap; // drag country_id_map.png here directly
    [SerializeField] private StateOwnershipRenderer stateOwnershipRenderer;
    [SerializeField] float periodSeconds = 3f;
    [SerializeField, Range(0.01f, 0.5f)] float softness = 0.25f;
    [SerializeField, Range(0f, 1f)] float threshold = 0.5f;  // 0.5 -> occupier color for 1/3 of the cycle
    [SerializeField] HudBootstrap hud;

    private Material _mat;

    private void Start()
    {
        picker.SetIDMap(idMap);
        _mat = overlayRenderer.material;
        _mat.SetTexture("_IDTex", idMap); // redundant if set on the material asset already, but keeps this authoritative at runtime
    }

    private void Update()
    {
        float s = Mathf.Sin(Time.time * (2f * Mathf.PI / periodSeconds));
        float t = Mathf.Clamp01((s - (threshold - softness)) / (2f * softness));
        Shader.SetGlobalFloat("_Pulse", t * t * (3f - 2f * t));   // smoothstep
    }

    private void OnEnable()
    {
        picker.OnCountryHoverChanged += id => _mat.SetFloat("_HighlightID", id);
        picker.OnCountryClicked += id => onClick(id);
        picker.OnCountryMiddleClicked += id => onClick(id);
    }

    private void onClick(int id)
    {
        //stateOwnershipRenderer.SetStateOwner(id, 155);
        var host = GameSessionBehaviour.Instance;
        GameSession session = host.Session;
        GameData data = session.Data;
        hud.ShowRegion(id);
        Debug.Log(data.Regions.Get(id).Name);
    }
}