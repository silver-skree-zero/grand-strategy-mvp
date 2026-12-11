using Newtonsoft.Json;
using UnityEngine;
using RogueAI.Sim;

/// <summary>
/// Reads the operation templates into session.Data.Operations. Call it from
/// the data loader before the first simulation step:
///
///     OperationDataLoader.Load(session, operationsJson.text);
///
/// Slots and stockpiles are not loaded from files: both are unlimited until
/// their formulas and stockpiles are designed.
/// </summary>
public static class OperationDataLoader
{
    public static void Load(GameSession session, string templatesJson)
    {
        var operations = session.Data.Operations;
        operations.Log = Debug.Log;

        var database = JsonConvert.DeserializeObject<OperationDatabase>(templatesJson);
        foreach (string problem in operations.Templates.Load(database))
            Debug.LogWarning("[Operations] " + problem);

        Debug.Log($"[Operations] {operations.Templates.Templates.Count} templates loaded");
    }
}
