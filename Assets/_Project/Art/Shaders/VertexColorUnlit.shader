Shader "GhostLap/VertexColorUnlit"
{
    Properties
    {
        _Boost ("Boost", Range(0.2, 4)) = 1.0
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float _Boost;

            struct v2f { float4 pos : SV_POSITION; fixed4 col : COLOR0; UNITY_VERTEX_OUTPUT_STEREO };

            v2f vert(appdata_full v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.col = v.color;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                fixed4 c = i.col;
                if (c.a < 0.01) c.rgb = fixed3(0.55, 0.54, 0.52);   // no vcolor fallback = building grey
                return fixed4(c.rgb * _Boost, 1.0);
            }
            ENDCG
        }
    }
}
