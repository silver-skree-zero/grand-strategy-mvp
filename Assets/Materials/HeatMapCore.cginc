// The heat map's arithmetic, shared by the dots and overlay shaders. No Unity macros in here.
//
// Every event is a soft dot added into a small world texture, so dots that overlap build up:
//     r = Detected   g = Own operations   b = Leads (rings)
// The globe then reads that density once per pixel and colours it.

#ifndef HEAT_MAP_CORE_INCLUDED
#define HEAT_MAP_CORE_INCLUDED

// ---- Dots ---------------------------------------------------------------------

// One dot. r = distance from its centre, 0..1. softness 0 = flat disc with a clean edge, 1 = a full blur.
float HeatDot(float r, float softness)
{
    float disc = 1.0 - smoothstep(0.86, 1.0, r);
    float blur = saturate(1.0 - r * r);
    return lerp(disc, blur * blur * blur * 1.6, softness);
}

// The marker around a lead.
float HeatRing(float r)
{
    return 1.0 - smoothstep(0.05, 0.14, abs(r - 0.80));
}

// A degree of longitude shrinks towards the poles, so dots get wider there to stay round on the globe.
float HeatLongitudeStretch(float v)
{
    return 1.0 / max(cos((v - 0.5) * 3.14159265), 0.12);
}

// ---- Overlay --------------------------------------------------------------------
// THE PART TO CHANGE when you want the map to look different.

// 1 on land, 0 at sea. The ID map holds 0 where there is no region.
float HeatLand(sampler2D idMap, float2 uv)
{
    float2 rg = tex2Dlod(idMap, float4(uv, 0.0, 0.0)).rg;
    return step(0.5 / 255.0, rg.x + rg.y);
}

// Colour of one layer at a strength of 0..1, from the ramp texture (one row per layer). Alpha is opacity.
float4 HeatRamp(sampler2D ramps, float strength, float row)
{
    return tex2Dlod(ramps, float4(saturate(strength) * (255.0 / 256.0) + 0.5 / 256.0, (row + 0.5) / 4.0, 0.0, 0.0));
}

// Thin lines where the strength crosses evenly spaced levels, like height lines on a chart.
float HeatContour(float strength, float levels)
{
    float x = strength * levels;
    float width = max(fwidth(x), 0.0001);
    float d = abs(frac(x) - 0.5);                       // lines sit at half steps, so none falls on zero
    return (1.0 - smoothstep(0.6, 1.5, d / width)) * step(0.25, x);
}

float4 HeatOver(float4 under, float4 color)             // under is premultiplied, color is not
{
    return float4(color.rgb * color.a, color.a) + under * (1.0 - color.a);
}

// density: what the dots added up to. gain: how fast each layer saturates. contour: x = line opacity, y = levels.
float4 HeatShade(float4 density, float land, sampler2D ramps, float4 gain, float2 contour, float dimLand, float dimSea, float showSea)
{
    float4 s = 1.0 - exp(-density * gain);
    float lines = HeatContour(s.r, contour.y) * contour.x;
    float shown = lerp(showSea, 1.0, land);

    float4 own = HeatRamp(ramps, s.g, 1.0);
    float4 detected = HeatRamp(ramps, s.r, 0.0);
    float4 leads = HeatRamp(ramps, s.b, 2.0);
    own.a *= shown;
    detected.a *= shown;

    float4 result = float4(0.0, 0.0, 0.0, lerp(dimSea, dimLand, land));
    result = HeatOver(result, own);
    result = HeatOver(result, detected);
    result = HeatOver(result, float4(1.0, 0.97, 0.9, lines * shown));
    result = HeatOver(result, leads);
    return result;
}

#endif
