Shader "GhostLap/Hologram"
{
    Properties
    {
        _Color ("Color", Color) = (0.25, 0.9, 1.0, 1.0)
        _Intensity ("Intensity", Range(0, 6)) = 1.8
        _ScanSpeed ("ScanSpeed", Range(0, 30)) = 8
        _ScanDensity ("ScanDensity", Range(5, 400)) = 80
        _Flicker ("Flicker", Range(0, 1)) = 0.12
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            fixed4 _Color;
            float _Intensity, _ScanSpeed, _ScanDensity, _Flicker;

            struct v2f { float4 pos : SV_POSITION; float3 world : TEXCOORD0; float3 normal : TEXCOORD1; UNITY_VERTEX_OUTPUT_STEREO };

            v2f vert(appdata_base v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.world = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.normal = UnityObjectToWorldNormal(v.normal);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 viewDir = normalize(_WorldSpaceCameraPos - i.world);
                float fres = pow(1.0 - saturate(abs(dot(normalize(i.normal), viewDir))), 2.0);
                float scan = 0.5 + 0.5 * sin(i.world.y * _ScanDensity - _Time.y * _ScanSpeed);
                float flick = 1.0 - _Flicker * (0.5 + 0.5 * sin(_Time.y * 47.0 + i.world.x * 3.0));
                float glow = (0.55 + 0.75 * fres + 0.20 * scan) * flick;
                fixed4 c;
                c.rgb = _Color.rgb * _Intensity * glow;
                c.a = saturate(0.75 + 0.25 * fres);
                return c;
            }
            ENDCG
        }
    }
}
