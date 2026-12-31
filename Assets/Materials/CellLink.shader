// Links between cells: ribbons of constant pixel width that follow the globe, drawn like the map icons
// (over everything, fading out towards the edge of the globe). Built by CellNetworkLayer.
Shader "RogueAI/CellLink"
{
    Properties
    {
        _WidthPx ("Width in pixels", Float) = 2.5
        _DashLength ("Dash length (degrees)", Float) = 1.6
        _PulseSpeed ("Signal speed (degrees per second)", Float) = 9
        _PulseGap ("Distance between signals (degrees)", Float) = 14
    }
    SubShader
    {
        Tags { "Queue"="Transparent+90" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        ZTest Always
        Cull Off

        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float _WidthPx, _DashLength, _PulseSpeed, _PulseGap;

            struct appdata
            {
                float4 vertex : POSITION;     // point on the link, object space
                float3 next   : NORMAL;       // a point slightly further along it
                float3 info   : TEXCOORD0;    // x = side (-1 or 1), y = degrees from the parent, z = 1 if cut off
                fixed4 color  : COLOR;
            };
            struct v2f { float4 pos : SV_POSITION; float3 info : TEXCOORD0; fixed4 color : COLOR; };

            v2f vert(appdata v)
            {
                v2f o;
                float3 world = mul(unity_ObjectToWorld, float4(v.vertex.xyz, 1.0)).xyz;
                float3 centre = float3(unity_ObjectToWorld._m03, unity_ObjectToWorld._m13, unity_ObjectToWorld._m23);
                float facing = dot(normalize(world - centre), normalize(_WorldSpaceCameraPos - world));

                float4 a = UnityObjectToClipPos(v.vertex);
                float4 b = UnityObjectToClipPos(float4(v.next, 1.0));
                float2 along = (b.xy / b.w - a.xy / a.w) * _ScreenParams.xy;
                along = dot(along, along) > 1e-10 ? normalize(along) : float2(1.0, 0.0);
                // One pixel wider than asked, so the edge can be softened.
                a.xy += float2(-along.y, along.x) * v.info.x * (_WidthPx + 1.0) / _ScreenParams.xy * a.w;

                o.pos = a;
                o.info = v.info;
                o.color = v.color;
                o.color.a *= smoothstep(0.0, 0.18, facing);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                fixed4 c = i.color;
                float halfWidth = (_WidthPx + 1.0) * 0.5;
                c.a *= saturate(halfWidth * (1.0 - abs(i.info.x)));

                if (i.info.z > 0.5)
                {
                    c.a *= step(frac(i.info.y / _DashLength), 0.5) * 0.6;             // cut off: dashed and faint
                }
                else
                {
                    float d = frac((i.info.y - _Time.y * _PulseSpeed) / _PulseGap);   // in contact: signals run outwards
                    c.rgb = lerp(c.rgb, float3(1.0, 1.0, 1.0), smoothstep(0.90, 1.0, d) * 0.85);
                }
                return c;
            }
            ENDCG
        }
    }
}
