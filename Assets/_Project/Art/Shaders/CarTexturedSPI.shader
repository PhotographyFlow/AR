// GhostLap / CarTexturedSPI
// Built-in Render Pipeline shader for the textured 1990 F3 cars.
//
// Purpose: show the RB-F1 1990 car liveries *readably* with NO scene lights
// (AR passthrough scene has no directional light and no ambient probe), while
// still giving the bodywork a paint-like specular and a weak rim so the shape
// does not flatten out. Works with Single-Pass Instanced stereo (Rokid Max Pro).
//
// Lighting model (all analytic, no Unity light loops, no Shader.Find):
//   ambient  = hemisphere blend  (sky above / ground bounce below)
//   sun      = one virtual directional light, fixed in world space
//   specular = Blinn-Phong, car-paint-ish, masked by sun N.L
//   rim      = weak Fresnel edge lift so the silhouette stays visible
//
// _Boost        scales final radiance (OST / outdoor readability, >1 for bloom)
// _DamageDarken 0..1 desaturates + charcoals the surface and kills gloss
//               (used by the crash sequence; 0 = pristine, 1 = burnt shell)

Shader "GhostLap/CarTexturedSPI"
{
    Properties
    {
        _MainTex        ("Base Map (RGB)", 2D) = "white" {}
        _BumpMap        ("Normal Map (optional)", 2D) = "bump" {}
        _BumpScale      ("Normal Strength", Range(0, 2)) = 1.0

        _Color          ("Tint", Color) = (1, 1, 1, 1)
        _Boost          ("Boost", Range(0.25, 3)) = 1.0
        _DamageDarken   ("Damage Darken", Range(0, 1)) = 0.0

        _SpecColor      ("Specular Color", Color) = (1, 1, 1, 1)
        _Shininess      ("Shininess", Range(2, 256)) = 56
        _SpecStrength   ("Specular Strength", Range(0, 3)) = 0.55

        _RimColor       ("Rim Color", Color) = (0.52, 0.68, 1.0, 1)
        _RimPower       ("Rim Power", Range(0.5, 8)) = 3.0
        _RimStrength    ("Rim Strength", Range(0, 2)) = 0.30

        _SkyColor       ("Ambient Sky Color", Color) = (0.62, 0.68, 0.78, 1)
        _GroundColor    ("Ambient Ground Color", Color) = (0.26, 0.24, 0.22, 1)
        _AmbientStrength("Ambient Strength", Range(0, 2)) = 0.92

        _SunDir         ("Virtual Sun Direction (world)", Vector) = (0.35, 0.72, 0.60, 0)
        _SunColor       ("Virtual Sun Color", Color) = (1.0, 0.97, 0.92, 1)
        _SunStrength    ("Virtual Sun Strength", Range(0, 3)) = 0.85

        _FloorLift      ("Dark Floor (never-black guard)", Range(0, 1)) = 0.06
    }

    SubShader
    {
        Tags
        {
            "Queue"           = "Geometry"
            "RenderType"      = "Opaque"
            "IgnoreProjector" = "True"
        }
        LOD 200

        Pass
        {
            // "Always" guarantees this pass is drawn even when the scene has
            // zero lights (ForwardBase would not run in that case).
            Tags { "LightMode" = "Always" }

            Lighting Off
            ZWrite On
            ZTest LEqual
            Cull Back
            Blend Off
            Fog { Mode Off }

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_instancing
            #pragma multi_compile_fog

            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4    _MainTex_ST;
            sampler2D _BumpMap;
            float     _BumpScale;

            float4 _Color;
            float  _Boost;
            float  _DamageDarken;

            float4 _SpecColor;
            float  _Shininess;
            float  _SpecStrength;

            float4 _RimColor;
            float  _RimPower;
            float  _RimStrength;

            float4 _SkyColor;
            float4 _GroundColor;
            float  _AmbientStrength;

            float4 _SunDir;
            float4 _SunColor;
            float  _SunStrength;

            float  _FloorLift;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float4 tangent : TANGENT;
                float2 uv     : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos           : SV_POSITION;
                float2 uv            : TEXCOORD0;
                float3 worldNormal   : TEXCOORD1;
                float3 worldPos      : TEXCOORD2;
                float3 tangentWorld  : TEXCOORD3;
                float3 binormalWorld : TEXCOORD4;
                UNITY_FOG_COORDS(5)
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv  = TRANSFORM_TEX(v.uv, _MainTex);

                float3 wN = UnityObjectToWorldNormal(v.normal);
                float3 wT = UnityObjectToWorldDir(v.tangent.xyz);
                o.worldNormal   = wN;
                o.tangentWorld  = wT;
                // unity_WorldTransformParams.w flips handedness for odd/mirrored scales
                o.binormalWorld = cross(wN, wT) * (v.tangent.w * unity_WorldTransformParams.w);
                o.worldPos      = mul(unity_ObjectToWorld, v.vertex).xyz;

                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                // Single-pass instanced stereo: eye index is set by the vertex
                // stage; this macro keeps the fragment stage legal for SPI.
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                float4 texCol = tex2D(_MainTex, i.uv);
                float3 albedo = texCol.rgb * _Color.rgb;

                // ---- normal mapping (default "bump" is a no-op) ----
                float3 nTS = UnpackNormal(tex2D(_BumpMap, i.uv));
                nTS.xy *= _BumpScale;
                nTS = normalize(nTS);

                float3 Nw = normalize(i.worldNormal);
                float3 Tw = normalize(i.tangentWorld);
                float3 Bw = normalize(i.binormalWorld);
                float3 N  = normalize(Tw * nTS.x + Bw * nTS.y + Nw * nTS.z);
                // Guard against degenerate tangent frames on odd submeshes.
                if (dot(N, N) < 0.001) N = Nw;

                float3 V = normalize(_WorldSpaceCameraPos.xyz - i.worldPos);
                float3 L = normalize(_SunDir.xyz);

                // ---- ambient: hemisphere, so nothing is ever black ----
                float upness = N.y * 0.5 + 0.5;
                float3 ambient = lerp(_GroundColor.rgb, _SkyColor.rgb, upness) * _AmbientStrength;

                // ---- virtual sun, diffuse ----
                float ndl = saturate(dot(N, L));
                // wrap term keeps shaded flanks from going pure black on a car
                float wrapped = ndl * 0.82 + 0.18;
                float3 sun = _SunColor.rgb * _SunStrength * wrapped;

                float3 lit = albedo * (ambient + sun);

                // ---- car paint gloss (Blinn-Phong, sun masked) ----
                float3 H = normalize(L + V);
                float  nDotH = saturate(dot(N, H));
                float  glossMask = lerp(0.35, 1.0, ndl);          // body panels facing sun gloss harder
                float  spec = pow(nDotH, max(_Shininess, 2.0)) * _SpecStrength * glossMask;
                // broad second lobe = soft "paint" sheen rather than hard plastic
                spec += pow(nDotH, max(_Shininess * 0.18, 1.0)) * _SpecStrength * 0.16;
                float3 specular = _SpecColor.rgb * spec;

                // ---- weak Fresnel rim: silhouette readability with no lights ----
                float fres = pow(1.0 - saturate(dot(N, V)), max(_RimPower, 0.5));
                float3 rim = _RimColor.rgb * fres * _RimStrength * (0.55 + 0.45 * albedo);

                float3 col = lit + specular + rim;

                // ---- crash charcoaling ----
                // 0 -> untouched. 1 -> desaturated, darkened, gloss killed.
                float lum = dot(albedo, float3(0.299, 0.587, 0.114));
                float3 charred = lerp(lum.xxx * 0.22, float3(0.055, 0.052, 0.050), 0.55);
                col = lerp(col, charred * (ambient * 0.55 + sun * 0.45), _DamageDarken);
                col *= lerp(1.0, 0.22, _DamageDarken * 0.85);

                // ---- never-black floor + boost ----
                col = max(col, albedo * _FloorLift + 0.012);
                col *= _Boost;
                col = min(col, float3(8.0, 8.0, 8.0));

                fixed4 outCol;
                outCol.rgb = col;
                // Alpha is forced to 1: several source textures ship with a fully
                // transparent alpha channel (e21_dash_glass, E21BLACK) and must
                // still render. This is an opaque pass.
                outCol.a = 1.0;

                UNITY_APPLY_FOG(i.fogCoord, outCol);
                return outCol;
            }
            ENDCG
        }
    }

    FallBack "Diffuse"
}
