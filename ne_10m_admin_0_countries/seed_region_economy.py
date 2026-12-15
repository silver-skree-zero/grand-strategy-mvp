#!/usr/bin/env python3
"""
seed_region_economy.py -- seed Region.Population and Region.Productivity.

Standalone. It reads the outputs of generate_state_id_map.py and never modifies them.

  1. Sums a gridded population raster (WorldPop 1 km) over your state ID map,
     giving a raw population per state id.
  2. Gets national population and GDP (World Bank API, cached to disk, with an
     optional CSV of manual overrides).
  3. For each state:
         share        = state raster pop / sum of raster pop over its country's states
         population   = national population * share      (or the raw raster value)
         productivity = national GDP * share
  4. Runs the error check: per country, raster total vs national population,
     plus a list of everything that could not be matched.

Usage:
  python seed_region_economy.py \
      --id-map state_id_map.png --lookup state_id_lookup.json \
      --pop-raster ppp_2020_1km_Aggregated.tif --out region_seed.json

Requires: numpy, pillow, rasterio (GDAL >= 3.1 for sum resampling).
Optional: scipy (coastal fill). Without scipy the coastal fill is skipped.

Output files (next to --out):
  region_seed.json     one row per state id: population, productivity, notes
  seed_check.csv       per-country comparison, every country, flagged ones marked
  missing_national.csv countries with no national figure (fill and pass as --overrides)
"""
import argparse
import csv
import datetime
import json
import os
import sys
import urllib.request

import numpy as np
from PIL import Image

Image.MAX_IMAGE_PIXELS = None  # the ID map is 134 Mpx; that is expected

# Natural Earth style codes -> World Bank (ISO 3166-1 alpha-3) codes.
# The generator's own SDS/SSD alias is included in both directions.
ISO_ALIASES = {
    "SDS": "SSD",   # South Sudan
    "KOS": "XKX",   # Kosovo
    "PSX": "PSE",   # Palestine
    "SAH": "ESH",   # Western Sahara
    "ROM": "ROU",   # Romania (old code)
    "ZAR": "COD",   # DR Congo (old code)
    "TMP": "TLS",   # Timor-Leste (old code)
}

WB = "https://api.worldbank.org/v2"


# --------------------------------------------------------------------------- #
# Loading the map and lookup
# --------------------------------------------------------------------------- #
def load_lookup(path):
    with open(path, "r", encoding="utf-8") as f:
        raw = json.load(f)
    if isinstance(raw, dict) and "states" in raw:
        raw = raw["states"]
    states = {}
    try:
        if isinstance(raw, dict):
            for k, v in raw.items():
                states[int(k)] = v
        else:
            for v in raw:
                states[int(v["id"])] = v
    except Exception as e:
        first = (list(raw.items())[:1] if isinstance(raw, dict) else raw[:1])
        sys.exit(f"Could not read {path} as id -> record ({e}). First entry: {first}")
    return states


def norm_iso(code):
    if not code:
        return ""
    code = str(code).strip().upper()
    if code in ("-99", "-1", "NONE", "NULL"):
        return ""
    return ISO_ALIASES.get(code, code)


def load_id_array(path):
    img = Image.open(path)
    if img.mode not in ("RGB", "RGBA"):
        img = img.convert("RGB")
    arr = np.asarray(img)  # (H, W, 3|4) uint8, row 0 = north
    return arr


def ids_for_rows(arr, r0, r1):
    r = arr[r0:r1, :, 0].astype(np.uint16)
    g = arr[r0:r1, :, 1].astype(np.uint16)
    return r | (g << 8)


# --------------------------------------------------------------------------- #
# Raster sum
# --------------------------------------------------------------------------- #
def population_strip(src, width, height, r0, r1, resampling, rasterio_mod):
    """Population of the ID-map rows [r0, r1) summed into ID-map pixels."""
    from rasterio.transform import from_bounds
    north = 90.0 - r0 * 180.0 / height
    south = 90.0 - r1 * 180.0 / height
    h = r1 - r0
    dst = np.zeros((h, width), dtype=np.float32)
    nodata = src.nodata
    rasterio_mod.warp.reproject(
        source=rasterio_mod.band(src, 1),
        destination=dst,
        dst_transform=from_bounds(-180.0, south, 180.0, north, width, h),
        dst_crs=src.crs,
        resampling=resampling,
        src_nodata=nodata,
        dst_nodata=0,
    )
    np.clip(dst, 0, None, out=dst)
    return dst


def coastal_fill(ids_padded, pop, pad, k):
    """Give land people that fell on ID 0 to the nearest state within k pixels.

    ids_padded has `pad` extra rows on top and bottom; pop covers only the core rows.
    Returns the core ids with ocean pixels that hold population reassigned.
    """
    from scipy.ndimage import distance_transform_edt
    h = pop.shape[0]
    core = ids_padded[pad:pad + h]
    need = (core == 0) & (pop > 0)
    if not need.any():
        return core
    dist, idx = distance_transform_edt(ids_padded == 0, return_indices=True)
    near_r, near_c = idx[0][pad:pad + h], idx[1][pad:pad + h]
    ok = need & (dist[pad:pad + h] <= k)
    out = core.copy()
    out[ok] = ids_padded[near_r[ok], near_c[ok]]
    return out


def sum_population(arr, raster_path, strip_rows, coast_px, sampler=None):
    """Returns (pop_by_id float64[65536], total_raster_pop)."""
    height, width = arr.shape[:2]
    have_scipy = True
    if coast_px > 0:
        try:
            import scipy.ndimage  # noqa: F401
        except ImportError:
            have_scipy = False
            print("  scipy not installed: skipping coastal fill (pip install scipy)")

    if sampler is None:
        import rasterio
        import rasterio.warp
        from rasterio.enums import Resampling
        src = rasterio.open(raster_path)
        if src.crs is None or src.crs.to_epsg() != 4326:
            print(f"  WARNING: raster CRS is {src.crs}; expected EPSG:4326 (WorldPop).")
        sampler = lambda r0, r1: population_strip(
            src, width, height, r0, r1, Resampling.sum, rasterio)

    bins = np.zeros(65536, dtype=np.float64)
    total = 0.0
    for r0 in range(0, height, strip_rows):
        r1 = min(height, r0 + strip_rows)
        pop = sampler(r0, r1)
        total += float(pop.sum(dtype=np.float64))
        if coast_px > 0 and have_scipy:
            p0, p1 = max(0, r0 - coast_px), min(height, r1 + coast_px)
            ids_p = ids_for_rows(arr, p0, p1)
            ids = coastal_fill(ids_p, pop, r0 - p0, coast_px)
        else:
            ids = ids_for_rows(arr, r0, r1)
        bins += np.bincount(ids.ravel(), weights=pop.ravel().astype(np.float64),
                            minlength=65536)[:65536]
        print(f"  rows {r0:5d}-{r1:5d} of {height}", end="\r", flush=True)
    print()
    return bins, total


# --------------------------------------------------------------------------- #
# National figures
# --------------------------------------------------------------------------- #
def wb_get(url):
    req = urllib.request.Request(url, headers={"User-Agent": "seed_region_economy/1.0"})
    with urllib.request.urlopen(req, timeout=60) as r:
        return json.loads(r.read().decode("utf-8"))


def wb_indicator(code):
    """Most recent non-empty value per country: {iso3: (value, year)}."""
    data = wb_get(f"{WB}/country/all/indicator/{code}?format=json&per_page=20000&mrnev=1")
    out = {}
    for row in data[1] or []:
        v = row.get("value")
        iso = row.get("countryiso3code")
        if v is None or not iso or len(iso) != 3:
            continue
        out[iso] = (float(v), row.get("date"))
    return out


def wb_countries():
    """ISO3 codes of real countries (aggregates like WLD or EUU removed)."""
    data = wb_get(f"{WB}/country?format=json&per_page=400")
    keep = set()
    for c in data[1] or []:
        if (c.get("region") or {}).get("value") != "Aggregates":
            keep.add(c["id"])
    return keep


def load_national(cache_path, gdp_indicator, refresh, offline):
    if os.path.exists(cache_path) and not refresh:
        with open(cache_path, "r", encoding="utf-8") as f:
            cache = json.load(f)
        if cache.get("gdp_indicator") == gdp_indicator:
            print(f"  using cached national data ({cache.get('fetched')})")
            return cache
        print("  cache was built with a different GDP indicator; refetching")
    if offline:
        sys.exit(f"--offline given but no usable cache at {cache_path}")
    print("  fetching from the World Bank API ...")
    try:
        countries = wb_countries()
        pop = wb_indicator("SP.POP.TOTL")
        gdp = wb_indicator(gdp_indicator)
    except Exception as e:
        sys.exit(f"World Bank fetch failed: {e}\n"
                 f"Run again later, or build {cache_path} / an --overrides CSV by hand.")
    cache = {
        "fetched": datetime.date.today().isoformat(),
        "gdp_indicator": gdp_indicator,
        "population": {k: v for k, v in pop.items() if k in countries},
        "gdp": {k: v for k, v in gdp.items() if k in countries},
    }
    with open(cache_path, "w", encoding="utf-8") as f:
        json.dump(cache, f)
    print(f"  cached to {cache_path}")
    return cache


def apply_overrides(cache, path):
    pop = {k: v[0] if isinstance(v, (list, tuple)) else v for k, v in cache["population"].items()}
    gdp = {k: v[0] if isinstance(v, (list, tuple)) else v for k, v in cache["gdp"].items()}
    src = {k: "worldbank" for k in gdp}
    if path:
        with open(path, newline="", encoding="utf-8") as f:
            for row in csv.DictReader(f):
                iso = norm_iso(row.get("iso3"))
                if not iso:
                    continue
                if (row.get("population") or "").strip():
                    pop[iso] = float(row["population"])
                if (row.get("gdp") or "").strip():
                    gdp[iso] = float(row["gdp"])
                    src[iso] = "override"
    return pop, gdp, src


# --------------------------------------------------------------------------- #
# Main
# --------------------------------------------------------------------------- #
def main(argv=None, sampler=None):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--id-map", required=True)
    ap.add_argument("--lookup", required=True)
    ap.add_argument("--pop-raster", help="WorldPop GeoTIFF (not needed in tests)")
    ap.add_argument("--out", default="region_seed.json")
    ap.add_argument("--cache", default=None, help="national data cache (default: next to --out)")
    ap.add_argument("--overrides", help="CSV with columns iso3,population,gdp")
    ap.add_argument("--gdp-indicator", default="NY.GDP.MKTP.PP.CD",
                    help="World Bank indicator (default PPP current intl $; NY.GDP.MKTP.CD for nominal)")
    ap.add_argument("--refresh", action="store_true", help="refetch national data")
    ap.add_argument("--offline", action="store_true", help="never touch the network")
    ap.add_argument("--raw-population", action="store_true",
                    help="write raster population instead of scaling to the national total")
    ap.add_argument("--coast-px", type=int, default=3,
                    help="reassign land population on ocean pixels within N pixels (0 = off)")
    ap.add_argument("--strip-rows", type=int, default=1024)
    ap.add_argument("--tolerance", type=float, default=0.10,
                    help="flag countries whose raster total differs from the national figure by more than this")
    args = ap.parse_args(argv)

    out_dir = os.path.dirname(os.path.abspath(args.out))
    cache_path = args.cache or os.path.join(out_dir, "national_cache.json")

    print("Reading lookup and ID map ...")
    states = load_lookup(args.lookup)
    arr = load_id_array(args.id_map)
    height, width = arr.shape[:2]
    print(f"  {len(states)} states, map {width}x{height}")
    if width != 2 * height:
        print("  WARNING: map is not 2:1; an equirectangular world map should be.")

    print("Summing population over the map ...")
    if sampler is None and not args.pop_raster:
        sys.exit("--pop-raster is required")
    bins, raster_total = sum_population(arr, args.pop_raster, args.strip_rows, args.coast_px, sampler)

    print("National figures ...")
    cache = load_national(cache_path, args.gdp_indicator, args.refresh, args.offline)
    nat_pop, nat_gdp, gdp_src = apply_overrides(cache, args.overrides)

    # ---- group states by country ----
    by_country = {}
    problems = []
    for sid, rec in states.items():
        iso = norm_iso(rec.get("origin_country_iso"))
        if not iso:
            problems.append(f"state {sid} '{rec.get('name')}' has no country iso")
        by_country.setdefault(iso, []).append(sid)

    raster_by_country = {iso: float(sum(bins[s] for s in sids)) for iso, sids in by_country.items()}

    # ---- fallback GDP per capita for countries with no figure ----
    per_cap = [nat_gdp[i] / nat_pop[i] for i in nat_gdp if nat_pop.get(i, 0) > 0]
    fallback_pc = float(np.median(per_cap)) if per_cap else 0.0

    rows = []
    rows_output = {}
    check = []
    for iso, sids in sorted(by_country.items()):
        rtot = raster_by_country[iso]
        npop = nat_pop.get(iso)
        ngdp = nat_gdp.get(iso)
        notes = []
        if iso == "":
            notes.append("no country")
        if npop is None:
            notes.append("no national population: raster value used")
        if ngdp is None:
            base_pop = npop if npop is not None else rtot
            ngdp = fallback_pc * base_pop
            gdp_src[iso] = "median_fallback"
            notes.append(f"no national GDP: median per-capita {fallback_pc:,.0f} used")

        for sid in sids:
            rp = float(bins[sid])
            if rtot > 0:
                share = rp / rtot
            else:
                share = 1.0 / len(sids)
                notes.append("country raster total is zero: equal split")
            population = rp if (args.raw_population or npop is None) else npop * share

            rows_output[sid] = {
                "id": sid,
                "name": states[sid].get("name"),
                "country": iso,
                "population": int(round(population)),
                "productivity": int(round(ngdp * share)),
                "raster_population": int(round(rp)),
                "share": round(share, 6),
                "gdp_source": gdp_src.get(iso, "worldbank"),
                "notes": "; ".join(sorted(set(notes))),
                "origin_country_id": states[sid].get("origin_country_id"),
                "origin_country_iso": states[sid].get("origin_country_iso"),
                "area_px": states[sid].get("area_px"),
                "merged_from": states[sid].get("merged_from"),
                "neighbors": states[sid].get("neighbors"),
            }

            rows.append({
                "id": sid,
                "name": states[sid].get("name"),
                "country": iso,
                "population": int(round(population)),
                "productivity": int(round(ngdp * share)),
                "raster_population": int(round(rp)),
                "share": round(share, 6),
                "gdp_source": gdp_src.get(iso, "worldbank"),
                "notes": "; ".join(sorted(set(notes))),
                "origin_country_id": states[sid].get("origin_country_id"),
                "origin_country_iso": states[sid].get("origin_country_iso"),
                "area_px": states[sid].get("area_px"),
                "merged_from": states[sid].get("merged_from"),
                "neighbors": states[sid].get("neighbors"),
            })
        err = (rtot / npop - 1.0) if npop else None
        check.append({
            "iso3": iso, "regions": len(sids), "raster_population": int(round(rtot)),
            "national_population": int(round(npop)) if npop else "",
            "error": round(err, 4) if err is not None else "",
            "flag": ("NO_NATIONAL" if npop is None
                     else "OFF" if abs(err) > args.tolerance else ""),
        })

    # ---- write outputs ----
    rows.sort(key=lambda r: r["id"])
    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(rows_output, f, indent=1)
    check_path = os.path.join(out_dir, "seed_check.csv")
    with open(check_path, "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=list(check[0].keys()))
        w.writeheader()
        w.writerows(check)
    miss_path = os.path.join(out_dir, "missing_national.csv")
    with open(miss_path, "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["iso3", "raster_population", "population", "gdp"])
        for iso in sorted(by_country):
            if iso == "":
                continue
            if iso not in nat_pop or iso not in nat_gdp:
                w.writerow([iso, int(round(raster_by_country[iso])),
                            nat_pop.get(iso, ""), nat_gdp.get(iso, "")])

    # ---- the error check, printed ----
    print("\n=== ERROR CHECK ===")
    lost = bins[0]
    print(f"World raster population      : {raster_total:,.0f}")
    print(f"Assigned to a state          : {raster_total - lost:,.0f}")
    pct = 100.0 * lost / raster_total if raster_total else 0.0
    print(f"On unmapped pixels (id 0)    : {lost:,.0f}  ({pct:.2f}%)")

    seen = {s for sids in by_country.values() for s in sids}
    stray = [i for i in range(1, 65536) if bins[i] > 0 and i not in seen]
    if stray:
        tot = sum(bins[i] for i in stray)
        print(f"Ids on the map but not in the lookup: {len(stray)} ({tot:,.0f} people): {stray[:10]}")
    empty = [s for s in seen if bins[s] <= 0]
    if empty:
        names = ", ".join(f"{states[s].get('name')} ({s})" for s in empty[:15])
        print(f"States with zero population  : {len(empty)}  e.g. {names}")

    flagged = [c for c in check if c["flag"] == "OFF"]
    flagged.sort(key=lambda c: -(c["national_population"] or 0))
    print(f"\nCountries off by more than {args.tolerance:.0%} (largest first):")
    if flagged:
        print(f"  {'iso':5} {'regions':>7} {'raster':>15} {'national':>15} {'error':>8}")
        for c in flagged[:40]:
            print(f"  {c['iso3']:5} {c['regions']:7d} {c['raster_population']:15,d} "
                  f"{c['national_population']:15,d} {c['error']:+8.1%}")
        if len(flagged) > 40:
            print(f"  ... and {len(flagged) - 40} more in {check_path}")
    else:
        print("  none")

    nomatch = [c for c in check if c["flag"] == "NO_NATIONAL" and c["iso3"]]
    if nomatch:
        print("\nCountries on the map with no national population:",
              ", ".join(c["iso3"] for c in nomatch))
    absent = sorted(((nat_pop[i], i) for i in nat_pop if i not in by_country and nat_pop[i] > 1e6),
                    reverse=True)
    if absent:
        print("Countries over 1M people in the national data but absent from the map:",
              ", ".join(f"{i} ({p/1e6:.1f}M)" for p, i in absent[:20]))
    fb = [r["country"] for r in rows if r["gdp_source"] == "median_fallback"]
    if fb:
        print("GDP filled from the median per-capita value for:", ", ".join(sorted(set(fb))))
    for p in problems[:10]:
        print("  note:", p)

    tp = sum(r["population"] for r in rows)
    tg = sum(r["productivity"] for r in rows)
    print(f"\nTotals written: population {tp:,}  productivity {tg:,}")
    print(f"Wrote {args.out}, {check_path}, {miss_path}")


if __name__ == "__main__":
    main()