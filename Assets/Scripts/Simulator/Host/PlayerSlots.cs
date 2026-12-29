using System;
using System.Text;
using UnityEngine;
using RogueAI.Sim;

/// <summary>
/// Turns names in the data files into player slots (the entries of the players list on GameSessionBehaviour).
/// An organization belongs to a slot, whoever is driving it. Who governs a nation is a separate fact,
/// used for that nation's income, and only a fallback for ownership.
/// </summary>
public static class PlayerSlots
{
    public static Player Find(GameSession session, string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        foreach (Player p in session.Players)
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p;
        return null;
    }

    /// <summary>The slot that holds neutral organizations: the first Gray player, or null if there is none.</summary>
    public static Player Neutral(GameSession session)
    {
        foreach (Player p in session.Players)
            if (p.Faction == Faction.Gray) return p;
        return null;
    }

    /// <summary>
    /// Gives an organization its starting owner: the named slot, else whoever governs its home nation,
    /// else the Gray slot. A name that matches no slot warns and goes to Gray, not to the governor.
    /// </summary>
    public static void AssignOwner(GameSession session, int orgId, string ownerName)
    {
        if (!session.Data.Organizations.TryGet(orgId, out Organization org)) return;

        Player owner = Find(session, ownerName);
        if (owner == null && !string.IsNullOrEmpty(ownerName))
            Debug.LogWarning("[Slots] " + org.Name + ": no player slot named '" + ownerName + "', treated as neutral");
        else if (owner == null && org.HomeNationId != 0 && session.Data.Nations.TryGet(org.HomeNationId, out Nation nation))
            owner = session.GetPlayer(nation.Governor);

        if (owner == null) owner = Neutral(session);
        if (owner == null) { Debug.LogWarning("[Slots] " + org.Name + " has no owner: add a Gray player slot"); return; }
        session.Ownership.SetOwner(RogueAI.Sim.EntityId.Organization(orgId), owner.Id);
    }

    /// <summary>Sets a nation's governor by ISO code. A governor that is already set is kept.</summary>
    public static void AssignGovernor(GameSession session, string iso3, string playerName)
    {
        if (string.IsNullOrEmpty(playerName)) return;
        if (!session.Data.TryFindNation(iso3, out Nation nation)) { Debug.LogWarning("[Slots] no nation with iso3 '" + iso3 + "'"); return; }
        if (nation.Governor.IsValid) return;
        Player player = Find(session, playerName);
        if (player == null) { Debug.LogWarning("[Slots] " + nation.Name + ": no player slot named '" + playerName + "'"); return; }

        PlayerId governor = player.Id;
        session.Data.Nations.Modify(nation.Id, (ref Nation n) => { n.Governor = governor; });
    }

    /// <summary>One log line per slot: controller, nations governed, organizations owned.</summary>
    public static void LogSummary(GameSession session)
    {
        var sb = new StringBuilder("[Slots]");
        foreach (Player p in session.Players)
        {
            int nations = 0, orgs = 0;
            for (int i = 0; i < session.Data.Nations.Count; i++)
                if (session.Data.Nations.At(i).Governor == p.Id) nations++;
            for (int i = 0; i < session.Data.Organizations.Count; i++)
                if (session.Ownership.GetOwner(RogueAI.Sim.EntityId.Organization(session.Data.Organizations.At(i).Id)) == p.Id) orgs++;
            sb.Append("\n  ").Append(p.Id).Append(' ').Append(p.Name).Append(" [").Append(p.Faction).Append(", ").Append(p.Controller?.Name)
              .Append("]: governs ").Append(nations).Append(", owns ").Append(orgs).Append(" organizations");
        }
        Debug.Log(sb.ToString());
    }
}
