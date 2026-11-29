Shader "GhostLap/NeonRibbon"
{
    Properties
    {
        _Color ("Color", Color) = (0.1, 0.85, 1.0, 1.0)
        _Intensity ("Intensity", Range(0, 6)) = 2.0
        _FlowSpeed ("FlowSpeed", Range(0, 8)) = 1.6
        _Fade ("Fade", Range(0, 1)) = 1.0
        _Softness ("Softness", Range(0, 1)) = 0.55
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Blend SrcAlpha One
            ZWrite Off
            Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            fixed4 _Color;
            float _Intensity, _FlowSpeed, _Fade, _Softness;

            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };

            v2f vert(appdata_full v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float across = abs(i.uv.x - 0.5) * 2.0;              // 0 center → 1 edge
                float edge = saturate(1.0 - across / max(_Softness, 0.001));
                float core = saturate(1.0 - across * 2.2);
                float flow = 0.6 + 0.4 * sin((i.uv.y * 60.0 - _Time.y * _FlowSpeed * 12.0));
                float a = (edge * 0.55 + core * 0.8) * _Fade * flow;
                fixed4 c;
                c.rgb = _Color.rgb * _Intensity * a;
                c.a = saturate(a);
                return c;
            }
            ENDCG
        }
    }
}
