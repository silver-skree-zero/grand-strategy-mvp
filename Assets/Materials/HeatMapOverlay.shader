// Colours the density texture over the globe. HeatMapController adds it to the globe's renderer as
// an extra material, so the territory shader is not involved. The look is HeatShade in HeatMapCore.cginc.
Shader "RogueAI/HeatMapOverlay"
{
    Properties
    {
        _HeatTex ("Density", 2D) = "black" {}
        _IdTex ("State ID map", 2D) = "black" {}
        _RampTex ("Colour ramps", 2D) = "black" {}
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }

        Pass
        {
            Blend One OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Offset -1, -1

            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            #include "HeatMapCore.cginc"

            sampler2D _HeatTex, _IdTex, _RampTex;
            float4 _Gain, _Contour, _Dim, _Flip;      // _Dim: x = land, y = sea, z = show heat at sea

            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

            v2f vert(appdata_base v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = lerp(v.texcoord.xy, 1.0 - v.texcoord.xy, _Flip.xy);     // must match how the ID map is read
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                float4 density = tex2Dlod(_HeatTex, float4(i.uv, 0.0, 0.0));
                return HeatShade(density, HeatLand(_IdTex, i.uv), _RampTex, _Gain, _Contour.xy, _Dim.x, _Dim.y, _Dim.z);
            }
            ENDCG
        }
    }
}
