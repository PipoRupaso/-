// Трава парка ВЭУ: карточки-кустики, alpha clip и НАСТОЯЩИЙ изгиб на ветру.
//
// Ключевая идея изгиба (а не наклона): стебель ЖЁСТКИЙ у корня и мягкий
// к кончику. Смещение точки считается как integral of (1 - t)^p по длине:
//
//     bend(t) = 1 - (1 - t)^(p+1)      при p = 2  ->  t - t^2 + t^3/3
//
// Внизу производная почти 0 (травинка стоит), к кончику растёт (гнётся).
// Именно это даёт «дугу», а не «палку, повёрнутую на угол».
//
// Ветер приходит СНАРУЖИ (WindSystem.cs): _GrassWind = (dirX, dirZ, сила, порыв).
// Трава и гондолы ВЭУ используют один и тот же вектор, поэтому наклон
// всегда совпадает с направлением ветра.
//
// Один файл на URP и Built-in.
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
        _SwayAmount ("Sway Amount", Range(0,2)) = 0.55
        _SwaySpeed ("Sway Speed", Range(0,4)) = 1.2
        _BendPower ("Stem Stiffness (2 = real grass)", Range(1,6)) = 2
        _Ambient ("Ambient Boost", Range(0,1)) = 0.55
        _DistanceFade ("LOD Fade Distance", Float) = 120
        _GrassSwayAmount ("Sway (global)", Float) = 0.55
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
            // 4 варианта одиночной травинки: выбор по uv1.x
            TEXTURE2D(_MainTex2);
            SAMPLER(sampler_MainTex2);
            float4 _MainTex2_ST;
            TEXTURE2D(_MainTex3);
            SAMPLER(sampler_MainTex3);
            float4 _MainTex3_ST;
            TEXTURE2D(_MainTex4);
            SAMPLER(sampler_MainTex4);
            float4 _MainTex4_ST;
            half4 _Color;
            float _Cutoff;
            float _SwayAmount;
            float _SwaySpeed;
            float _BendPower;
            float _Ambient;
            float _DistanceFade;
            float _GrassSwayAmount;

            float4 _GrassWind;
            float _GrassWindTime;
            float4 _GrassPlayerPos;     // xyz — позиция, w — вкл/выкл
            float _GrassPlayerRadius;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                float2 uv1 : TEXCOORD1;   // x — вариант текстуры, y — фаза
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float heightFade : TEXCOORD1;
                float fogCoord : TEXCOORD2;
                float variant : TEXCOORD3;
            };

            // интеграл «мягкости» стебля: 0 у корня, 1 у кончика, кривая — дуга
            float stemBend(float t, float p)
            {
                return 1.0 - pow(saturate(1.0 - t), p + 1.0);
            }

            v2f vert (appdata v)
            {
                v2f o;
                float3 wpos = TransformObjectToWorld(v.vertex.xyz);

                // t: 0 — земля, 1 — кончик (высота квада в локальных координатах)
                float t = saturate(v.vertex.y);
                float bend = stemBend(t, _BendPower);

                // Фаза у КАЖДОЙ травинки своя (v.uv1.y — случайное число из
                // меша), поэтому поле колышется волной, а не «одним кустом».
                float phase = wpos.x * 0.42 + wpos.z * 0.37
                            + v.uv1.y * 6.2831 + _GrassWindTime * _SwaySpeed;
                float wave = sin(phase) * 0.55 + sin(phase * 2.31 + 1.7) * 0.30
                           + sin(phase * 0.47 + 0.6) * 0.15;

                // сила ветра приходит из WindSystem: единая для всей сцены
                float strength = _GrassWind.z;
                float gust = _GrassWind.w;
                float push = _SwayAmount * bend * wave * saturate(strength) * gust;

                float2 windDir = _GrassWind.xy;
                // ВАЖНО: _GrassWind записан как (dirX, dirZ) в мировых осях XZ,
                // поэтому компоненты xy шейдера — это уже (X, Z), без перестановки.
                // гнём вдоль ветра и чуть «приплюскиваем» по высоте
                wpos.xz += windDir * push;
                wpos.y -= abs(push) * (0.45 * bend);

                // --- реакция на игрока: трава у ног приминается в стороны ---
                if (_GrassPlayerPos.w > 0.5)
                {
                    float2 toTuft = wpos.xz - _GrassPlayerPos.xz;
                    float dist = length(toTuft);
                    float r = max(0.35, _GrassPlayerRadius);
                    if (dist < r)
                    {
                        float falloff = 1.0 - saturate(dist / r);
                        float2 away = dist > 0.001 ? toTuft / dist : float2(0, 1);
                        // ближе к игроку — сильнее приминает, и гнётся верх
                        wpos.xz += away * falloff * bend * 0.5 * _GrassSwayAmount;
                        wpos.y -= falloff * bend * 0.22;
                    }
                }

                o.pos = TransformWorldToHClip(wpos);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.heightFade = t;
                o.variant = v.uv1.x;
                o.fogCoord = ComputeFogFactor(o.pos.z);
                return o;
            }

            half4 frag (v2f i) : SV_Target
            {
                // выбор варианта: у каждой травинки своя картинка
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
                float ao = lerp(0.5, 1.05, i.heightFade);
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
            // 4 варианта одиночной травинки
            sampler2D _MainTex2;
            sampler2D _MainTex3;
            sampler2D _MainTex4;
            fixed4 _Color;
            float _Cutoff;
            float _SwayAmount;
            float _SwaySpeed;
            float _BendPower;
            float _Ambient;
            float4 _GrassWind;
            float _GrassWindTime;
            float4 _GrassPlayerPos;     // xyz — позиция, w — вкл/выкл
            float _GrassPlayerRadius;
            // глобальная сила «приминания» из TrailGrass.cs
            float _GrassSwayAmount;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                float2 uv1 : TEXCOORD1;   // x — вариант текстуры, y — фаза
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float heightFade : TEXCOORD1;
                float variant : TEXCOORD3;
                UNITY_FOG_COORDS(2)
            };

            float stemBend(float t, float p)
            {
                return 1.0 - pow(saturate(1.0 - t), p + 1.0);
            }

            v2f vert (appdata v)
            {
                v2f o;
                float3 wpos = mul(unity_ObjectToWorld, v.vertex).xyz;
                float t = saturate(v.vertex.y);
                float bend = stemBend(t, _BendPower);

                float phase = wpos.x * 0.42 + wpos.z * 0.37
                            + v.uv1.y * 6.2831 + _GrassWindTime * _SwaySpeed;
                float wave = sin(phase) * 0.55 + sin(phase * 2.31 + 1.7) * 0.30
                           + sin(phase * 0.47 + 0.6) * 0.15;
                float push = _SwayAmount * bend * wave * saturate(_GrassWind.z) * _GrassWind.w;
                wpos.xz += _GrassWind.xy * push;
                wpos.y -= abs(push) * (0.45 * bend);

                if (_GrassPlayerPos.w > 0.5)
                {
                    float2 toTuft = wpos.xz - _GrassPlayerPos.xz;
                    float dist = length(toTuft);
                    float r = max(0.35, _GrassPlayerRadius);
                    if (dist < r)
                    {
                        float falloff = 1.0 - saturate(dist / r);
                        float2 away = dist > 0.001 ? toTuft / dist : float2(0, 1);
                        wpos.xz += away * falloff * bend * 0.5 * _GrassSwayAmount;
                        wpos.y -= falloff * bend * 0.22;
                    }
                }

                o.pos = UnityWorldToClipPos(wpos);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.heightFade = t;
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
                float ao = lerp(0.5, 1.05, i.heightFade);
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
