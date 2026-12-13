using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;
using RogueAI.Sim;

/// <summary>
/// Reads strategic assets into session.Assets from the same file format the icon
/// system used (strategic_assets_seed.json: id, name, type, lat, lon, country, priority, detail).
/// Call it after the nations are loaded:
///
///     AssetDataLoader.Load(session, assetsJson.text);
///
/// Each row's owner is a nation, not a player. Optional fields in the seed:
///   "owner":     ISO3 of the owning nation (default: the country it sits in)
///   "region_id": id of the state it sits in; if "owner" is missing, the state's
///                owner is used, and "country" may be left out
/// Who plays that nation does not matter here, so team assignment can happen later.
/// </summary>
public static class AssetDataLoader
{
    /// <summary>
    /// Seed rows without "region_id" are placed in this state until the starting assets
    /// are given real ones. Ownership does not depend on it, but while it is the
    /// default, occupying this state changes who holds EVERY such asset.
    /// </summary>
    public const int PlaceholderRegionId = 1;

    private class Row
    {
        public string id, name, type, country, owner, detail;
        public int region_id, pop;
        public double lat, lon;
        public float priority;           // becomes Intensity for now
        public bool? known_to_all;       // default true
    }

    private class FileShape { public List<Row> assets; }

    private static readonly Dictionary<string, AssetKind> Kinds = new Dictionary<string, AssetKind>(System.StringComparer.OrdinalIgnoreCase)
    {
        { "datacenter", AssetKind.DataCenter }, { "fab", AssetKind.Fab },       { "power", AssetKind.PowerPlant },
        { "military",   AssetKind.Base },       { "port", AssetKind.Port },     { "spaceport", AssetKind.Spaceport },
        { "refinery",   AssetKind.Refinery },   { "lab", AssetKind.Lab },       { "network", AssetKind.Network },
        { "city",   AssetKind.City},    {"capital", AssetKind.Capital}
    };

    public static int Load(GameSession session, string json)
    {
        session.Assets.Log = Debug.Log;
        var file = JsonConvert.DeserializeObject<FileShape>(json);
        if (file?.assets == null) { Debug.LogWarning("[Assets] no \"assets\" list in the file"); return 0; }

        int loaded = 0;
        foreach (Row row in file.assets)
        {
            if (!Kinds.TryGetValue(row.type ?? "", out AssetKind kind))
            { Debug.LogWarning("[Assets] " + row.id + " skipped: unknown type \"" + row.type + "\""); continue; }

            int nationId = 0;
            if (!string.IsNullOrEmpty(row.country))
            {
                if (session.Data.TryFindNation(row.country, out Nation nation)) nationId = nation.Id;
                else Debug.LogWarning("[Assets] " + row.id + ": unknown country \"" + row.country + "\" (created without a nation)");
            }

            int ownerId = 0;
            if (!string.IsNullOrEmpty(row.owner))
            {
                if (session.Data.TryFindNation(row.owner, out Nation owner)) ownerId = owner.Id;
                else Debug.LogWarning("[Assets] " + row.id + ": unknown owner \"" + row.owner + "\" (falling back to where it sits)");
            }

            int regionId = row.region_id != 0 ? row.region_id : PlaceholderRegionId;
            if (!session.Data.Regions.Contains(regionId)) regionId = 0;     // no such state: leave it unplaced

            var def = new AssetDefinition
            {
                Key = row.id, Name = row.name, Kind = kind, NationId = nationId, RegionId = regionId, OwnerNationId = ownerId,
                Lat = row.lat, Lon = row.lon, Intensity = row.priority, Detail = row.detail, Pop = row.pop,
                KnownBy = (row.known_to_all ?? true) ? PlayerMask.Everyone : PlayerMask.Empty
            };

            if (session.Assets.Create(def, out string error) != 0) loaded++;
            else Debug.LogWarning("[Assets] " + row.id + " skipped: " + error);
        }

        Debug.Log("[Assets] " + loaded + " assets loaded");
        return loaded;
    }
}
