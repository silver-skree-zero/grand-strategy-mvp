using Newtonsoft.Json;
using UnityEngine;
using RogueAI.Sim;

/// <summary>
/// Reads the resource catalog into session.Data.Economy.Resources. Order in the data loader:
///
///     EconomyDataLoader.Load(session, resourcesJson.text);       // before operations
///     OperationDataLoader.Load(session, operationsJson.text);
///     EconomyDataLoader.CheckOperations(session);                // after both
///
/// While tuning the rates in the JSON, EconomyDataLoader.LogReport(session, nationId) prints a
/// nation's totals and daily income. Region figures have no fixed scale, so set the rates from that.
/// </summary>
public static class EconomyDataLoader
{
    public static void Load(GameSession session, string json)
    {
        var database = JsonConvert.DeserializeObject<ResourceDatabase>(json);
        foreach (string problem in session.Data.Economy.Resources.Load(database))
            Debug.LogWarning("[Economy] " + problem);
        Debug.Log($"[Economy] {session.Data.Economy.Resources.Count} resources loaded");
    }

    public static void CheckOperations(GameSession session)
    {
        foreach (string problem in EconomySystem.CheckTemplates(session))
            Debug.LogWarning("[Economy] " + problem);
    }

    public static void LogReport(GameSession session, int nationId) => Debug.Log("[Economy]\n" + EconomySystem.Report(session, nationId));
}
