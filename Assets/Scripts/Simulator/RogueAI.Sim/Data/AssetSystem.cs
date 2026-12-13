using System;
using System.Collections.Generic;

namespace RogueAI.Sim
{
    /// <summary>
    /// What it takes to create an asset (seed data or construction during play).
    /// Ids are given out by AssetSystem.
    ///
    /// Where the owner comes from:
    ///   1. OwnerNationId, if set (a Taiwanese fab in Arizona, a leased base)
    ///   2. otherwise the country it sits in (NationId). If NationId is not given,
    ///      it is taken from RegionId, so a facility built in a state belongs to that
    ///      state's nation.
    /// RegionId is only the location. It never changes who owns the asset when the
    /// country is known, so a placeholder region is harmless for ownership.
    /// </summary>
    public sealed class AssetDefinition
    {
        public string Key;                 // required and unique: "asset_tsmc_hsinchu"
        public string Name;
        public AssetKind Kind;
        public int NationId;               // country it sits in; 0 = none
        public int RegionId;               // state it sits in; 0 = not resolved yet
        public int OwnerNationId;          // 0 = work it out as described above
        public double Lat, Lon;
        public float Intensity;
        public string Detail;
        public int Pop;
        public PlayerMask KnownBy = PlayerMask.Everyone;
    }

    /// <summary>
    /// The only code that creates, changes or removes assets (session.Assets).
    /// Seed loading, construction during play, capture, destruction and console
    /// commands all come through here. Writes raise the Assets table's Added /
    /// Changed / Removed events, which is how the map icons and panels find out;
    /// handlers run inside whatever called us (often a tick), so they only note the id.
    /// </summary>
    public sealed class AssetSystem
    {
        private readonly GameSession _session;
        private readonly Dictionary<string, int> _byKey = new Dictionary<string, int>(StringComparer.Ordinal);
        private int _nextId = 1;

        /// <summary>Optional text log (the host can point it at Debug.Log).</summary>
        public Action<string> Log { get; set; }

        internal AssetSystem(GameSession session) { _session = session; }

        /// <summary>Creates an asset. Returns its id, or 0 if it was rejected (see error).</summary>
        public int Create(AssetDefinition def, out string error)
        {
            error = null;
            var data = _session.Data;
            if (def == null || string.IsNullOrEmpty(def.Key)) { error = "An asset needs a key"; return 0; }
            if (_byKey.ContainsKey(def.Key)) { error = "Duplicate asset key \"" + def.Key + "\""; return 0; }
            if (def.Lat < -90.0 || def.Lat > 90.0 || def.Lon < -180.0 || def.Lon > 180.0)
            { error = def.Key + ": latitude/longitude out of range"; return 0; }
            if (def.RegionId != 0 && !data.Regions.Contains(def.RegionId)) { error = def.Key + ": no such region " + def.RegionId; return 0; }
            if (def.OwnerNationId != 0 && !data.Nations.Contains(def.OwnerNationId)) { error = def.Key + ": no such owner nation " + def.OwnerNationId; return 0; }

            // A state tells us the country if the definition did not.
            int nationId = def.NationId;
            if (nationId == 0 && def.RegionId != 0 && data.Regions.TryGet(def.RegionId, out Region region)) nationId = region.NationId;
            int owner = def.OwnerNationId != 0 ? def.OwnerNationId : nationId;

            var asset = new Asset
            {
                Id = _nextId++,
                Key = def.Key,
                Name = string.IsNullOrEmpty(def.Name) ? def.Key : def.Name,
                Kind = def.Kind,
                NationId = nationId,
                RegionId = def.RegionId,
                OwnerNationId = owner,
                Lat = def.Lat, Lon = def.Lon,
                Intensity = def.Intensity,
                Detail = def.Detail ?? "",
                KnownBy = def.KnownBy,
                Pop = def.Pop
            };
            _byKey[asset.Key] = asset.Id;
            data.Assets.Add(asset);
            Log?.Invoke("[Assets] created " + asset.Key + " (#" + asset.Id + ", owner nation " + owner + ")");
            return asset.Id;
        }

        public bool TryGetByKey(string key, out Asset asset)
        {
            if (key != null && _byKey.TryGetValue(key, out int id)) return _session.Data.Assets.TryGet(id, out asset);
            asset = default;
            return false;
        }

        /// <summary>Hands the asset to another nation (sale, seizure, treaty). 0 = nobody.</summary>
        public bool SetOwner(int id, int nationId)
        {
            if (nationId != 0 && !_session.Data.Nations.Contains(nationId)) return false;
            return _session.Data.Assets.Modify(id, (ref Asset a) => { a.OwnerNationId = nationId; });
        }

        /// <summary>Every asset a nation owns, for panels and AI.</summary>
        public void GetOwnedBy(int nationId, List<Asset> results)
        {
            results.Clear();
            var table = _session.Data.Assets;
            for (int i = 0; i < table.Count; i++)
            {
                Asset a = table.At(i);
                if (a.OwnerNationId == nationId) results.Add(a);
            }
        }

        /// <summary>
        /// Who holds the asset right now. Nothing is stored: if the state it sits in is
        /// occupied, the occupier holds it; otherwise its owner does. Because it is read
        /// from the region each time, Territory.Occupy / EndOccupation / Cede change it with
        /// no update to the asset table.
        /// </summary>
        public int ControllerNationOf(Asset asset)
        {
            if (asset.RegionId != 0 && _session.Data.Regions.TryGet(asset.RegionId, out Region region)
                && region.ControllerNationId != 0 && region.ControllerNationId != region.NationId)
                return region.ControllerNationId;      // occupied
            return asset.OwnerNationId;
        }

        public int ControllerNationOf(int assetId)
            => _session.Data.Assets.TryGet(assetId, out Asset a) ? ControllerNationOf(a) : 0;

        /// <summary>True when someone other than the owner holds the asset.</summary>
        public bool IsOccupied(Asset asset) => ControllerNationOf(asset) != asset.OwnerNationId;

        /// <summary>Every asset a nation holds right now (owned and not occupied, or occupied by it).</summary>
        public void GetControlledBy(int nationId, List<Asset> results)
        {
            results.Clear();
            var table = _session.Data.Assets;
            for (int i = 0; i < table.Count; i++)
            {
                Asset a = table.At(i);
                if (ControllerNationOf(a) == nationId) results.Add(a);
            }
        }

        /// <summary>The player who runs the nation that owns the asset, or PlayerId.None.</summary>
        public PlayerId GovernorOf(int assetId)
            => _session.Data.Assets.TryGet(assetId, out Asset a) ? GovernorOfNation(a.OwnerNationId) : PlayerId.None;

        /// <summary>The player who runs the nation that holds the asset now (differs from GovernorOf while it is occupied).</summary>
        public PlayerId ControllingPlayerOf(int assetId)
            => GovernorOfNation(ControllerNationOf(assetId));

        private PlayerId GovernorOfNation(int nationId)
            => nationId != 0 && _session.Data.Nations.TryGet(nationId, out Nation n) ? n.Governor : PlayerId.None;

        /// <summary>Destroyed or decommissioned: the asset is gone for good.</summary>
        public bool Remove(int id)
        {
            if (!_session.Data.Assets.TryGet(id, out Asset asset)) return false;
            _session.Data.Assets.Remove(id);
            _byKey.Remove(asset.Key);
            Log?.Invoke("[Assets] removed " + asset.Key);
            return true;
        }

        /// <summary>Lets a player know the asset exists (discovered by detection or investigation).</summary>
        public bool Reveal(int id, PlayerId player)
            => _session.Data.Assets.Modify(id, (ref Asset a) => { a.KnownBy = a.KnownBy.With(player); });

        public bool SetIntensity(int id, float intensity)
            => _session.Data.Assets.Modify(id, (ref Asset a) => { a.Intensity = intensity; });

        public bool SetRegion(int id, int regionId)
            => _session.Data.Regions.Contains(regionId)
               && _session.Data.Assets.Modify(id, (ref Asset a) => { a.RegionId = regionId; });
    }
}
