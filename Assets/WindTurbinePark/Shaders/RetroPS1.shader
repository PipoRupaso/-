// Ретро-шейдер в духе PS1: вершинный «джиттер» (снап в экранную сетку),
// попиксельная выборка (фильтрация задаётся импортом — Point), ламбертова
// подсветка от основного направленного света + ambient + туман.
//
// Один файл на два рендер-пайплайна:
//   * Built-in RP  — проход «ForwardBase», тени и туман из Lighting.cginc;
//   * URP          — проход «UniversalForward», тени и туман через URP-макросы.
// Какой скомпилируется, тот и используется: переключение пайплайна не требует
// правки материалов.
Shader "WindTurbinePark/RetroPS1"
{
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _Snap ("Vertex Snap Resolution", Range(20, 640)) = 180
        _Ambient ("Ambient Boost", Range(0, 1)) = 0.35
        _SpecPower ("Spec Power", Range(1, 64)) = 8
        _SpecIntensity ("Spec Intensity", Range(0, 1)) = 0.15
    }

    // ---------------- URP ----------------
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" "RenderPipeline"="UniversalPipeline" }
        LOD 150

        // ================= URP: основной проход =================
        Pass
        {
            Name "UniversalForward"
            Tags { "LightMode"="UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _SHADOWS_SOFT
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            float4 _MainTex_ST;
            half4 _Color;
            float _Snap;
            float _Ambient;
            float _SpecPower;
            float _SpecIntensity;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 nrm : TEXCOORD1;
                float3 worldPos : TEXCOORD2;
                float fogCoord : TEXCOORD3;
            };

            v2f vert (appdata v)
            {
                v2f o;
                float4 clip = TransformObjectToHClip(v.vertex.xyz);
                // снап в «низкое» разрешение по экрану — дрожащий край PS1
                float2 grid = float2(_Snap, _Snap * 0.75);
                clip.xy = floor(clip.xy / clip.w * grid) / grid * clip.w;
                o.pos = clip;
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.nrm = TransformObjectToWorldNormal(v.normal);
                o.worldPos = TransformObjectToWorld(v.vertex.xyz);
                o.fogCoord = ComputeFogFactor(clip.z);
                return o;
            }

            half4 frag (v2f i) : SV_Target
            {
                half4 tex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv) * _Color;
                float3 n = normalize(i.nrm);

                float4 shadowCoord = TransformWorldToShadowCoord(i.worldPos);
                Light mainLight = GetMainLight(shadowCoord);
                float ndl = saturate(dot(n, mainLight.direction)) * mainLight.shadowAttenuation;
                // ambient: SH + постоянная добавка, иначе небо с одной
                // направленной лампой даёт почти чёрные бока башни
                float3 amb = SampleSH(n) * _Ambient + unity_AmbientSky.rgb * 0.25;
                amb = max(amb, unity_AmbientEquator.rgb * 0.18);

                float3 diffuse = tex.rgb * (ndl * mainLight.color + amb + _Ambient * 0.35);

                float3 viewDir = normalize(_WorldSpaceCameraPos.xyz - i.worldPos);
                float3 h = normalize(mainLight.direction + viewDir);
                float spec = pow(saturate(dot(n, h)), _SpecPower) * _SpecIntensity;
                diffuse += spec * mainLight.color;

                half4 o = half4(diffuse, tex.a);
                o.rgb = MixFog(o.rgb, i.fogCoord);
                return o;
            }
            ENDHLSL
        }

        // ================= URP: проход теней =================
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma vertex vertShadow
            #pragma fragment fragShadow
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;

            struct appdataS { float4 vertex : POSITION; float3 normal : NORMAL; };
            struct v2fS { float4 pos : SV_POSITION; };

            v2fS vertShadow (appdataS v)
            {
                v2fS o;
                float3 wpos = TransformObjectToWorld(v.vertex.xyz);
                float3 wnormal = TransformObjectToWorldNormal(v.normal);
                float4 clip = TransformWorldToHClip(
                    ApplyShadowBias(wpos, wnormal, _LightDirection));
                o.pos = clip;
                return o;
            }

            half4 fragShadow (v2fS i) : SV_Target { return 0; }
            ENDHLSL
        }
    }

    // ---------------- Built-in RP ----------------
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        LOD 150

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            Cull Back
            ZWrite On

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #pragma multi_compile_fwdbase
            #include "UnityCG.cginc"
            #include "Lighting.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            fixed4 _Color;
            float _Snap;
            float _Ambient;
            float _SpecPower;
            float _SpecIntensity;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 nrm : TEXCOORD1;
                float3 worldPos : TEXCOORD2;
                UNITY_FOG_COORDS(3)
            };

            v2f vert (appdata v)
            {
                v2f o;
                float4 clip = UnityObjectToClipPos(v.vertex);
                // снап в «низкое» разрешение по экрану — дрожащий край PS1
                float2 grid = float2(_Snap, _Snap * 0.75);
                clip.xy = floor(clip.xy / clip.w * grid) / grid * clip.w;
                o.pos = clip;
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.nrm = UnityObjectToWorldNormal(v.normal);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 tex = tex2D(_MainTex, i.uv) * _Color;
                float3 n = normalize(i.nrm);
                float3 l = normalize(_WorldSpaceLightPos0.xyz);
                float ndl = saturate(dot(n, l));
                float3 amb = ShadeSH9(float4(n, 1.0)) * _Ambient;
                float3 diffuse = tex.rgb * (ndl * _LightColor0.rgb + amb + _Ambient * 0.35);

                float3 viewDir = normalize(_WorldSpaceCameraPos.xyz - i.worldPos);
                float3 h = normalize(l + viewDir);
                float spec = pow(saturate(dot(n, h)), _SpecPower) * _SpecIntensity;
                diffuse += spec * _LightColor0.rgb;

                fixed4 o = fixed4(diffuse, tex.a);
                UNITY_APPLY_FOG(i.fogCoord, o);
                return o;
            }
            ENDCG
        }
    }

    Fallback "Diffuse"
}
