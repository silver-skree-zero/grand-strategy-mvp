using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;
using RogueAI.Sim;

/// <summary>
/// Reads the economy fields of the organizations file: "income", "stakes" and "support" on each row.
/// Pass it the same JSON text the organizations were loaded from, after the resource catalog and the
/// organizations are loaded and owned. All three fields are optional.
/// </summary>
public static class OrgEconomyLoader
{
    private class FileShape { public List<OrgRow> organizations; }

    private class OrgRow
    {
        public int id;
        public string name;
        public Dictionary<string, float> income;     // resource id -> per day (Stock) or size (Capacity)
        public Dictionary<string, float> stakes;     // player slot name -> share, 0..1
        public List<SupportRow> support;
    }

    private class SupportRow { public string backer; public string resource; public float per_day; }

    public static void Load(GameSession session, string organizationsJson)
    {
        var file = JsonConvert.DeserializeObject<FileShape>(organizationsJson);
        if (file == null || file.organizations == null) return;
        var data = session.Data.OrgEconomy;
        var catalog = session.Data.Economy.Resources;
        if (catalog.Count == 0) Warn("the resource catalog is empty: load the economy file first");

        foreach (var row in file.organizations)
        {
            if (row.income == null && row.stakes == null && row.support == null) continue;
            if (!session.Data.Organizations.Contains(row.id)) { Warn(row.name + " was not loaded, its economy fields are skipped"); continue; }

            if (row.income != null)
            {
                var amounts = new List<ResourceAmount>();
                foreach (var kv in row.income)
                {
                    if (!catalog.TryGet(kv.Key, out Resource res)) { Warn(row.name + ": unknown resource '" + kv.Key + "'"); continue; }
                    if (res.Scope != ResourceScope.Player) { Warn(row.name + ": '" + kv.Key + "' is a national resource, organizations cannot pay it to a player"); continue; }
                    amounts.Add(new ResourceAmount(kv.Key, kv.Value));
                }
                data.Incomes.Set(new OrgIncome { Id = row.id, Amounts = amounts });
            }

            if (row.stakes != null)
            {
                foreach (var kv in row.stakes)
                {
                    Player holder = FindPlayer(session, row.name, kv.Key);
                    if (holder == null) continue;
                    if (!data.SetStake(row.id, holder.Id, kv.Value)) Warn(row.name + ": stakes add up to more than 1, " + kv.Key + "'s was skipped");
                }
            }

            if (row.support != null)
            {
                foreach (var s in row.support)
                {
                    Player backer = FindPlayer(session, row.name, s.backer);
                    if (backer == null) continue;
                    if (!catalog.TryGet(s.resource, out Resource res) || res.Kind != ResourceKind.Stock) { Warn(row.name + ": support must be a Stock resource, not '" + s.resource + "'"); continue; }
                    data.AddSupport(row.id, backer.Id, s.resource, s.per_day, PlayerMask.Empty.With(backer.Id));
                }
            }
        }

        Debug.Log("[OrgEconomy] " + data.Incomes.Count + " incomes, " + data.Stakes.Count + " stakes, " + data.Supports.Count + " support payments");
        Debug.Log(OrgEconomySystem.Report(session));
    }

    private static Player FindPlayer(GameSession session, string orgName, string name)
    {
        Player p = PlayerSlots.Find(session, name);
        if (p == null) Warn(orgName + ": no player slot named '" + name + "'");
        return p;
    }

    private static void Warn(string message) => Debug.LogWarning("[OrgEconomy] " + message);
}
