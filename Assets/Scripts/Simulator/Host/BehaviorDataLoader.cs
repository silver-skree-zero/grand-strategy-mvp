using Newtonsoft.Json;
using UnityEngine;
using RogueAI.Sim;

/// <summary>
/// Reads organization behaviors into session.Data.Delegation.Behaviors. Call it from the data
/// loader BEFORE it loads organizations, then log the check:
///
///     BehaviorDataLoader.Load(session, behaviorsJson.text);
///     ... load organizations ...
///     BehaviorDataLoader.Check(session);
/// </summary>
public static class BehaviorDataLoader
{
    public static void Load(GameSession session, string json)
    {
        var database = JsonConvert.DeserializeObject<BehaviorDatabase>(json);
        foreach (string problem in session.Data.Delegation.Behaviors.Load(database))
            Debug.LogWarning("[Behaviors] " + problem);
        Debug.Log("[Behaviors] loaded");
    }

    public static void Check(GameSession session)
    {
        foreach (string problem in DelegationSystem.CheckBehaviors(session))
            Debug.LogWarning("[Behaviors] " + problem);
    }
}
