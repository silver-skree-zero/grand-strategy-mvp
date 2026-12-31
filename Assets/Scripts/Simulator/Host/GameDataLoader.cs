using System;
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

    [Serializable] 
    public class Assignment { public string nationIso3 = "USA"; public string playerName = "White"; }

    [SerializeField] private TextAsset organizationsJson;
    [SerializeField] private TextAsset stateIdLookupJson;
    [SerializeField] private TextAsset countryIdLookupJson;
    [SerializeField] private TextAsset operationsJson;
    [SerializeField] private TextAsset assetsJson;
    [SerializeField] private TextAsset behaviorsJson;
    [SerializeField] private TextAsset economyJson;
    [SerializeField] private string eventFileName = "events.json";
    [SerializeField] private List<Assignment> governors = new List<Assignment> { new Assignment() };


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
        public string behavior;
        public string owner;   // player slot name
    }

    private class StateInfo
    {
        public int id;
        public string name;
        public string country;
        public long population;
        public long productivity;
        public long raster_population;
        public float share;
        public string gdp_source;
        public string notes;
        public int? origin_country_id;
        public string? origin_country_iso;
        public int area_px;
        public List<string> merged_from;   // new
        public List<int> neighbors;   // new
    }

    private class CountryInfo
    {
        public string name;
        public string iso_a3;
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

        var _countries = JsonConvert.DeserializeObject<Dictionary<int, CountryInfo>>(countryIdLookupJson.text);
        if (_countries == null) return;

        foreach (var kv in _countries)
        {
            data.Nations.Set(new Nation { 
                Id = kv.Key, 
                Iso3 = kv.Value.iso_a3,
                Name = kv.Value.name
            });
        }        

        BehaviorDataLoader.Load(session, behaviorsJson.text);
        EconomyDataLoader.Load(session, economyJson.text);

        var file = JsonConvert.DeserializeObject<DataFile>(organizationsJson.text);
        if (file == null) return;

        int loaded = 0;

        if (file.nations != null)
            foreach (var row in file.nations)
                PlayerSlots.AssignGovernor(session, row.iso3, row.governor);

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
                    Behavior = row.behavior
                });

                // Starts owned by the player who governs its home nation, if any.
                PlayerSlots.AssignOwner(session, row.id, row.owner);
                loaded++;
            }

            OrgEconomyLoader.Load(session, organizationsJson.text);
        }

        OperationDataLoader.Load(session, operationsJson.text);

        var _states = JsonConvert.DeserializeObject<Dictionary<int, StateInfo>>(stateIdLookupJson.text);
        if (_states == null) return;

        foreach (var kv in _states)
        {
            var region = new Region { Id = kv.Key, Name = kv.Value.name /* + your starting numbers */ };
            region.Population = kv.Value.population;
            region.Compute = session.Random.NextUInt() % 10000;
            region.Infrastructure = session.Random.NextUInt() % 100;
            region.Production = kv.Value.productivity / 1000000;
            session.Territory.AddRegion(region, kv.Value.origin_country_id ?? 0);
        }

        LoadEvents(data);
        AssignGovernors(session);
        AssetDataLoader.Load(session, assetsJson.text);
        Debug.Log("GameDataLoader: " + data.Nations.Count + " nations, " + loaded + " organizations, " + data.Regions.Count + " states.");
        PlayerSlots.LogSummary(session);
        CellLoader.Load(session, organizationsJson.text);
        
        // TEMPORARY: detection test
        var det = session.Data.Detection;
        det.PassiveChance = 0.5f;        // normally 0.004
        det.PassiveLeadChance = 1f;      // normally 0.03
        det.FalseLeadChance = 0.000f;        // normally 0.002
        det.ActiveChance = 5.0f;
        session.Systems.Add("intel-report", System.TimeSpan.FromDays(7), s =>
        {
            var d = s.Data.Detection;
            string text = "[Intel] tick " + s.Tick + ": " + s.Data.Traces.Traces.Count + " traces, "
                        + d.Investigations.Count + " open investigations, " + d.Leads.Count + " leads";
            for (int i = 0; i < d.Leads.Count; i++)
            {
                Lead l = d.Leads.At(i);
                text += "\n  " + l.Player + " region " + l.RegionId + " " + l.Category + " suspect " + l.Suspect + ", " + l.ReportCount + " report(s)";
            }
            Debug.Log(text);
        });
    }

    private void AssignGovernors(GameSession session)
    {
        var data = session.Data;
        foreach (var a in governors)
        {
            if (!data.TryFindNation(a.nationIso3, out Nation nation))
            { Debug.LogWarning("Governor: unknown nation " + a.nationIso3); continue; }

            PlayerId governor = FindPlayer(session, a.playerName);
            if (!governor.IsValid)
            { Debug.LogWarning("Governor: unknown player " + a.playerName); continue; }

            data.Nations.Modify(nation.Id, (ref Nation n) => { n.Governor = governor; });

            // The nation's organizations belong to its governor.
            for (int i = 0; i < data.Organizations.Count; i++)
            {
                Organization o = data.Organizations.At(i);
                if (o.HomeNationId == nation.Id)
                    session.Ownership.SetOwner(RogueAI.Sim.EntityId.Organization(o.Id), governor);
            }
        }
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
