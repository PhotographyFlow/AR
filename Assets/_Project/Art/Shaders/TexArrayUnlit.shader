Shader "GhostLap/TexArrayUnlit"
{
    Properties
    {
        _Arr ("Texture Array", 2DArray) = "" {}
        _Boost ("Boost", Range(0.2, 3)) = 1.35
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma require 2darray
            #include "UnityCG.cginc"

            UNITY_DECLARE_TEX2DARRAY(_Arr);
            float _Boost;

            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; fixed4 col : COLOR0; UNITY_VERTEX_OUTPUT_STEREO };

            v2f vert(appdata_full v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord;
                o.col = v.color;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float slice = round(i.col.r * 255.0);
                float3 uv3 = float3(i.uv, slice);
                fixed4 c = UNITY_SAMPLE_TEX2DARRAY(_Arr, uv3);
                return fixed4(c.rgb * _Boost, 1.0);
            }
            ENDCG
        }
    }
}
