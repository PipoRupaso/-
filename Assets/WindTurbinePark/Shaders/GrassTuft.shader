// Шейдер травы парка ВЭУ (URP + Built-in) — ТОЛЬКО текстура, без вершинного
// смещения. Ветер и приминание игроком считает C# (TrailGrass.cs): так можно
// включить «сдвиг гнётся к кончику» — вершинный шейдер сдвигал бы ВЕСЬ квад,
// и травинка отрывалась бы от земли.
//
// 4 варианта текстуры выбираются по UV1.x: у каждой травинки в меше своё
// значение, поэтому поле не выглядит «обоями» из одной картинки.
Shader "WindTurbinePark/Grass"
{
    Properties
    {
        _MainTex ("Blade 1 (alpha)", 2D) = "white" {}
        _MainTex2 ("Blade 2 (alpha)", 2D) = "white" {}
        _MainTex3 ("Blade 3 (alpha)", 2D) = "white" {}
        _MainTex4 ("Blade 4 (alpha)", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _Cutoff ("Alpha Cutoff", Range(0,1)) = 0.42
        _Ambient ("Ambient Boost", Range(0,1)) = 0.55
        _DistanceFade ("LOD Fade Distance", Float) = 120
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
            TEXTURE2D(_MainTex2);
            SAMPLER(sampler_MainTex2);
            TEXTURE2D(_MainTex3);
            SAMPLER(sampler_MainTex3);
            TEXTURE2D(_MainTex4);
            SAMPLER(sampler_MainTex4);
            half4 _Color;
            float _Cutoff;
            float _Ambient;
            float _DistanceFade;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                float2 uv1 : TEXCOORD1;   // x — вариант текстуры
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float heightFade : TEXCOORD1;
                float variant : TEXCOORD3;
                float fogCoord : TEXCOORD2;
            };

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = TransformObjectToHClip(v.vertex.xyz);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                // 0 у корня, 1 у кончика — для затемнения низа
                o.heightFade = saturate(v.uv.y);
                o.variant = v.uv1.x;
                o.fogCoord = ComputeFogFactor(o.pos.z);
                return o;
            }

            half4 frag (v2f i) : SV_Target
            {
                float vsel = i.variant;
                half4 tex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv);
                if (vsel >= 0.25) tex = SAMPLE_TEXTURE2D(_MainTex2, sampler_MainTex2, i.uv);
                if (vsel >= 0.50) tex = SAMPLE_TEXTURE2D(_MainTex3, sampler_MainTex3, i.uv);
                if (vsel >= 0.75) tex = SAMPLE_TEXTURE2D(_MainTex4, sampler_MainTex4, i.uv);
                tex *= _Color;
                clip(tex.a - _Cutoff);

                Light mainLight = GetMainLight();
                float3 up = float3(0, 1, 0);
                float ndl = saturate(dot(up, mainLight.direction)) * 0.75 + 0.25;
                // корень темнее — объём без нормалей
                float ao = lerp(0.45, 1.05, i.heightFade);
                float3 amb = SampleSH(up) * _Ambient;
                half3 rgb = tex.rgb * (mainLight.color * ndl + amb) * ao;
                rgb = MixFog(rgb, i.fogCoord);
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
            sampler2D _MainTex2;
            sampler2D _MainTex3;
            sampler2D _MainTex4;
            fixed4 _Color;
            float _Cutoff;
            float _Ambient;
            float _DistanceFade;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                float2 uv1 : TEXCOORD1;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float heightFade : TEXCOORD1;
                float variant : TEXCOORD3;
                UNITY_FOG_COORDS(2)
            };

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.heightFade = saturate(v.uv.y);
                o.variant = v.uv1.x;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 tex = tex2D(_MainTex, i.uv);
                if (i.variant >= 0.25) tex = tex2D(_MainTex2, i.uv);
                if (i.variant >= 0.50) tex = tex2D(_MainTex3, i.uv);
                if (i.variant >= 0.75) tex = tex2D(_MainTex4, i.uv);
                tex *= _Color;
                clip(tex.a - _Cutoff);

                float ndl = saturate(dot(float3(0, 1, 0), _WorldSpaceLightPos0.xyz)) * 0.75 + 0.25;
                float ao = lerp(0.45, 1.05, i.heightFade);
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
