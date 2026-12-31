using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;
using RogueAI.Sim;

/// <summary>
/// Places founding cells from the organizations file: "cell_region" on an organization's row is a state name
/// or id. Call it with the same JSON text, after regions, organizations and owners are loaded.
/// </summary>
public static class CellLoader
{
    private class FileShape { public List<OrgRow> organizations; }
    private class OrgRow { public int id; public string name; public string cell_region; }

    public static void Load(GameSession session, string organizationsJson)
    {
        var file = JsonConvert.DeserializeObject<FileShape>(organizationsJson);
        if (file == null || file.organizations == null) return;
        int placed = 0;
        foreach (var row in file.organizations)
        {
            if (string.IsNullOrEmpty(row.cell_region)) continue;
            int region = FindRegion(session, row.cell_region);
            if (region == 0) { Debug.LogWarning("[Cells] " + row.name + ": no state named '" + row.cell_region + "'"); continue; }
            if (CellSystem.TryCreate(session, row.id, region, 0, out _, out string error)) placed++;
            else Debug.LogWarning("[Cells] " + row.name + ": " + error);
        }
        Debug.Log("[Cells] " + placed + " founding cells placed");
    }

    private static int FindRegion(GameSession session, string text)
    {
        var regions = session.Data.Regions;
        if (int.TryParse(text, out int id)) return regions.Contains(id) ? id : 0;

        string name = text, iso = null;
        int comma = text.LastIndexOf(',');
        if (comma > 0) { name = text.Substring(0, comma).Trim(); iso = text.Substring(comma + 1).Trim(); }

        int found = 0;
        string matches = "";
        int count = 0;
        for (int i = 0; i < regions.Count; i++)
        {
            Region r = regions.At(i);
            if (!string.Equals(r.Name, name, System.StringComparison.OrdinalIgnoreCase)) continue;
            string country = session.Data.Nations.TryGet(r.NationId, out Nation n) ? n.Iso3 : "?";
            if (iso != null && !string.Equals(country, iso, System.StringComparison.OrdinalIgnoreCase)) continue;
            if (found == 0) found = r.Id;
            matches += " " + r.Name + ", " + country + " (" + r.Id + ")";
            count++;
        }
        if (count > 1) Debug.LogWarning("[Cells] '" + text + "' matches " + count + " states:" + matches + ". Using the first; add the country code to choose.");
        return found;
    }
}
