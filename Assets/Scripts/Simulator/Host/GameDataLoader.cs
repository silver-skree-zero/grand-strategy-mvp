using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;
using RogueAI.Sim;

/// <summary>
/// Loads nations and organizations from JSON into the session's data tables
/// at startup. Lives on the Unity side so the simulation assembly needs no
/// JSON library. Nation rows are upserted by id, so your map loader can add
/// the real nations too: use the same ids and the rows simply merge.
/// </summary>
public class GameDataLoader : MonoBehaviour
{
    [SerializeField] private TextAsset organizationsJson;
    [SerializeField] private TextAsset stateIdLookupJson;
    [SerializeField] private TextAsset countryIdLookupJson;
    [SerializeField] private string eventFileName = "events.json";

    private class DataFile
    {
        public List<NationRow> nations;
        public List<OrgRow> organizations;
    }

    private class NationRow
    {
        public int id;
        public string iso3;
        public string name;
        public string governor;          // player name, optional
    }

    private class OrgRow
    {
        public int id;
        public string name;
        public string nation;            // iso3, empty for international organizations
        public List<string> roles;
        public string subdomain;
        public bool? known_to_all;       // default true
    }

    private class StateInfo
    {
        public string name;
        public int? origin_country_id;
        public List<int> neighbors;   // new
    }

    private void Start()
    {
        var host = GameSessionBehaviour.Instance;
        if (host == null || organizationsJson == null)
        {
            Debug.LogWarning("GameDataLoader: needs a GameSessionBehaviour in the scene and an organizations JSON file.");
            return;
        }

        GameSession session = host.Session;
        GameData data = session.Data;
        var file = JsonConvert.DeserializeObject<DataFile>(organizationsJson.text);
        if (file == null) return;

        if (file.nations != null)
        {
            foreach (var row in file.nations)
            {
                data.Nations.Set(new Nation
                {
                    Id = row.id, Iso3 = row.iso3, Name = row.name,
                    Governor = FindPlayer(session, row.governor),
                });
            }
        }

        int loaded = 0;
        if (file.organizations != null)
        {
            foreach (var row in file.organizations)
            {
                if (!OrgRoles.TryParse(row.roles, out OrgRole roles, out string error))
                {
                    Debug.LogWarning("Organization '" + row.name + "' skipped: " + error);
                    continue;
                }

                int nationId = 0;
                Nation nation = default;
                if (!string.IsNullOrEmpty(row.nation))
                {
                    if (!data.TryFindNation(row.nation, out nation))
                    {
                        Debug.LogWarning("Organization '" + row.name + "' skipped: unknown nation '" + row.nation + "'");
                        continue;
                    }
                    nationId = nation.Id;
                }

                data.Organizations.Set(new Organization
                {
                    Id = row.id, Name = row.name, HomeNationId = nationId, Roles = roles,
                    Subdomain = row.subdomain,
                    KnownBy = (row.known_to_all ?? true) ? PlayerMask.Everyone : PlayerMask.Empty,
                });

                // Starts owned by the player who governs its home nation, if any.
                if (nationId != 0 && nation.Governor.IsValid)
                    session.Ownership.SetOwner(RogueAI.Sim.EntityId.Organization(row.id), nation.Governor);
                loaded++;
            }
        }

        var _states = JsonConvert.DeserializeObject<Dictionary<int, StateInfo>>(stateIdLookupJson.text);
        if (_states == null) return;

        foreach (var kv in _states)
        {
            int ca = kv.Value.origin_country_id ?? 0;
            string name = kv.Value.name ?? "";
            //Debug.Log("Loading: " + name);
            data.Regions.Set(new Region
            {
                Id = kv.Key,
                Name = name
            });
        }
        LoadEvents(data);
        Debug.Log("GameDataLoader: " + data.Nations.Count + " nations, " + loaded + " organizations, " + data.Regions.Count + " states.");
    }

    private static PlayerId FindPlayer(GameSession session, string name)
    {
        if (string.IsNullOrEmpty(name)) return PlayerId.None;
        foreach (Player p in session.Players)
            if (p.Name == name) return p.Id;
        Debug.LogWarning("GameDataLoader: no player named '" + name + "'");
        return PlayerId.None;
    }

    private void LoadEvents(GameData data)
    {
        string path = Path.Combine(
            Application.streamingAssetsPath,
            eventFileName
        );

        if (!File.Exists(path))
        {
            Debug.LogError($"Event file not found: {path}");
            return;
        }

        string json = File.ReadAllText(path);

        Debug.Log($"Read {json.Length} characters from event file.");

        EventDatabase database = JsonConvert.DeserializeObject<EventDatabase>(json);

        if (database == null || database.events == null)
        {
            Debug.LogError("Failed to load event database.");
            return;
        }

        data.Events.Load(database);

        Debug.Log($"Loaded {database.events.Count} events.");
    }
}
