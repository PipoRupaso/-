// Трава для парка ВЭУ: карточки-кустики с alpha test и колыханием на ветру.
//
// Почему отдельный шейдер, а не RetroPS1:
//   * траве нужен alpha clip и двусторонняя отрисовка (Cull Off);
//   * колыхание делается в вершинном шейдере по мировой позиции — это
//     бесплатно для GPU и не требует скриптов на каждом кустике;
//   * у нас тысячи карточек, поэтому проход один, без теней и без
//     дополнительных источников света.
//
// Параметры ветра задаются глобально из C# (TrailGrass.cs):
//   _GrassWind      — вектор ветра в мировых XZ (xy), сила в zw
//   _GrassWindTime  — время, чтобы анимация шла одинаково для всех
//
// Один файл на два пайплайна, как RetroPS1: URP и Built-in.
Shader "WindTurbinePark/Grass"
{
    Properties
    {
        _MainTex ("Tuft (alpha)", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _Cutoff ("Alpha Cutoff", Range(0,1)) = 0.45
        _SwayAmount ("Sway Amount", Range(0,1)) = 0.16
        _SwaySpeed ("Sway Speed", Range(0,3)) = 1.1
        _Ambient ("Ambient Boost", Range(0,1)) = 0.55
    }

    // ---------------- URP ----------------
    SubShader
    {
        Tags { "RenderType"="TransparentCutout" "Queue"="AlphaTest"
               "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        LOD 100
        Cull Off
        ZWrite On

        Pass
        {
            Name "UniversalForward"
            Tags { "LightMode"="UniversalForward" }
            Cull Off
            ZWrite On

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            float4 _MainTex_ST;
            half4 _Color;
            float _Cutoff;
            float _SwayAmount;
            float _SwaySpeed;
            float _Ambient;

            float4 _GrassWind;      // xy — направление, zw — (сила, порыв)
            float _GrassWindTime;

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
                float heightFade : TEXCOORD2;
            };

            v2f vert (appdata v)
            {
                v2f o;
                float3 wpos = TransformObjectToWorld(v.vertex.xyz);

                // v.vertex.y в локальных координатах кустика: 0 — корень,
                // 1 — верх. Колышется только верх, корень стоит на месте.
                float bend = saturate(v.vertex.y);

                // две волны разной частоты: медленная «погода» + быстрый порыв
                float phase = wpos.x * 0.35 + wpos.z * 0.29 + _GrassWindTime * _SwaySpeed;
                float wave = sin(phase) * 0.6 + sin(phase * 2.7 + 1.3) * 0.4;
                wave *= _GrassWind.z;                     // сила ветра
                float2 windDir = _GrassWind.xy;
                float push = _SwayAmount * bend * bend * wave;

                wpos.xz += windDir * push;
                // лёгкое «приседание» на порыве — трава приминается
                wpos.y -= abs(push) * 0.35;

                o.pos = TransformWorldToHClip(wpos);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.nrm = TransformObjectToWorldNormal(float3(0, 1, 0));
                o.heightFade = bend;
                return o;
            }

            half4 frag (v2f i) : SV_Target
            {
                half4 tex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv) * _Color;
                clip(tex.a - _Cutoff);

                Light mainLight = GetMainLight();
                float ndl = saturate(dot(normalize(i.nrm), mainLight.direction)) * 0.7 + 0.3;
                // низ кустика темнее: даёт объём без нормалей
                float ao = lerp(0.55, 1.0, i.heightFade);
                float3 amb = SampleSH(float3(0, 1, 0)) * _Ambient;

                half3 rgb = tex.rgb * (mainLight.color * ndl + amb) * ao;
                return half4(rgb, 1);
            }
            ENDHLSL
        }
    }

    // ---------------- Built-in RP ----------------
    SubShader
    {
        Tags { "RenderType"="TransparentCutout" "Queue"="AlphaTest" "IgnoreProjector"="True" }
        LOD 100
        Cull Off

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            Cull Off
            ZWrite On

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"
            #include "Lighting.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            fixed4 _Color;
            float _Cutoff;
            float _SwayAmount;
            float _SwaySpeed;
            float _Ambient;
            float4 _GrassWind;
            float _GrassWindTime;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float heightFade : TEXCOORD1;
                UNITY_FOG_COORDS(2)
            };

            v2f vert (appdata v)
            {
                v2f o;
                float3 wpos = mul(unity_ObjectToWorld, v.vertex).xyz;
                float bend = saturate(v.vertex.y);
                float phase = wpos.x * 0.35 + wpos.z * 0.29 + _GrassWindTime * _SwaySpeed;
                float wave = (sin(phase) * 0.6 + sin(phase * 2.7 + 1.3) * 0.4) * _GrassWind.z;
                float push = _SwayAmount * bend * bend * wave;
                wpos.xz += _GrassWind.xy * push;
                wpos.y -= abs(push) * 0.35;

                o.pos = UnityWorldToClipPos(wpos);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.heightFade = bend;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 tex = tex2D(_MainTex, i.uv) * _Color;
                clip(tex.a - _Cutoff);

                float ndl = saturate(dot(float3(0, 1, 0), _WorldSpaceLightPos0.xyz)) * 0.7 + 0.3;
                float ao = lerp(0.55, 1.0, i.heightFade);
                fixed3 rgb = tex.rgb * (_LightColor0.rgb * ndl +
                                        ShadeSH9(float4(0, 1, 0, 1)) * _Ambient) * ao;
                fixed4 result = fixed4(rgb, 1);
                UNITY_APPLY_FOG(i.fogCoord, result);
                return result;
            }
            ENDCG
        }
    }

    Fallback Off
}
