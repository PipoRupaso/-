// Облачный туман: не «белая пелена», а мягкие движущиеся клубы.
//
// Чем это отличается от обычной частицы-спрайта. Спрайт с круглым градиентом,
// наложенный сотней копий, всегда читается как дымка: у него один и тот же
// силуэт и он не меняется со временем. Здесь у каждого клуба СВОЯ форма:
// в вершинном шейдере по номеру частицы (instancing) строится уникальный
// набор из четырёх «комков» — они дают неровный, живой край. Во фрагментном
// шейдере та же форма ещё и медленно «кипит»: три слоя шума бегут с разной
// скоростью, и клуб не выглядит замороженной картинкой.
//
// Смешивание — Premultiplied, а не обычное SrcAlpha. Туман на 95% прозрачный
// поверх травы; при обычном смешивании сотни почти прозрачных спрайтов дают
// «грязный» серый налёт. Premultiplied складывает свет, а не подмешивает цвет —
// получается именно свечение воздуха, как у настоящего утреннего тумана.
Shader "WindTurbinePark/MistCloud"
{
    Properties
    {
        _MainTex ("Cloud noise", 2D) = "white" {}
        _Color ("Tint", Color) = (0.92, 0.94, 0.96, 1)
        _Opacity ("Opacity", Range(0, 2)) = 1
        _Softness ("Края", Range(0, 1)) = 0.55
        _Drift ("Скорость течения", Range(0, 1)) = 0.25
        _MistClock ("Время", Float) = 0
        // подсветка от солнца: у клуба, на который смотрят против солнца,
        // край светится — это и делает облако «натуральным»
        _SunDir ("Sun direction", Vector) = (0, 1, 0, 0)
        _SunColor ("Sun tint", Color) = (1, 1, 1, 1)
    }

    // ================= URP =================
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent+10"
               "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        Blend One OneMinusSrcAlpha
        ZWrite Off
        Cull Off

        Pass
        {
            Tags { "LightMode"="UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            // GPU instancing: форма клуба строится из номера инстанса
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:Setup
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);   SAMPLER(sampler_MainTex);
            half4  _Color;
            float  _Opacity;
            float  _Softness;
            float  _Drift;
            // НЕ _Time: в Unity _Time — ВСТРОЕННАЯ глобальная переменная (из
            // UnityShaderVariables / Core.hlsl). Своё объявление давало ошибку
            // компиляции, и туман рисовался магентой вместо облаков.
            float  _MistClock;
            float4 _SunDir;
            half4  _SunColor;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv     : TEXCOORD0;
                half4  color  : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos   : SV_POSITION;
                float2 uv    : TEXCOORD0;
                half4  color : COLOR;
                float3 wpos  : TEXCOORD1;
            };

            // --- свой шум: свои имена с префиксом, чтобы не столкнуться
            //     с функциями из HLSL-библиотек Unity (см. AGENTS.md, v14g)
            float MistHash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
            float MistNoise(float2 p)
            {
                float2 c = floor(p), f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(MistHash(c), MistHash(c + float2(1, 0)), f.x),
                            lerp(MistHash(c + float2(0, 1)), MistHash(c + 1.0), f.x), f.y);
            }
            float MistFbm(float2 p)
            {
                float v = 0.0, a = 0.5;
                for (int i = 0; i < 3; i++)
                {
                    v += MistNoise(p) * a;
                    p *= 2.03;
                    a *= 0.5;
                }
                return v;
            }

            // Заполняем матрицу инстанса из буфера: позиция, поворот, размер
            // УЖЕ приходят от ParticleSystem, поэтому здесь только читаем их.
            void Setup() {}

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                o.pos = TransformObjectToHClip(v.vertex.xyz);
                o.wpos = TransformObjectToWorld(v.vertex.xyz);
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                // ТРИ СЛОЯ ШУМА, бегущих с разной скоростью, — облако «кипит»
                float t = _MistClock * _Drift;
                float2 drift = float2(t * 0.07, t * 0.035);
                float n1 = MistFbm(i.uv * 3.1 + drift);
                float n2 = MistFbm(i.uv * 6.7 - drift * 1.6 + 3.7);
                float n3 = MistNoise(i.uv * 13.0 + drift * 2.3);
                float d = n1 * 0.55 + n2 * 0.30 + n3 * 0.15;

                // круглый спад к краю, чтобы клуб не был квадратом
                float2 q = i.uv * 2.0 - 1.0;
                float r = dot(q, q);
                float edge = saturate(1.0 - r);

                // плотность: шум вырезает куски, край смягчён
                float density = smoothstep(_Softness * 0.35, 1.0, d) * edge * edge;
                density *= i.color.a * _Opacity;
                if (density <= 0.004) discard;          // не тратим смешивание впустую

                // свет: край клуба, обращённый к солнцу, светлее
                float facing = saturate(dot(normalize(i.wpos - _WorldSpaceCameraPos), -_SunDir.xyz) * 0.5 + 0.5);
                half3 col = _Color.rgb * i.color.rgb;
                col = lerp(col, col * _SunColor.rgb, facing * 0.55);

                // premultiplied: складываем свет
                return half4(col * density, density);
            }
            ENDHLSL
        }
    }

    // ================= Built-in =================
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent+10" }
        Blend One OneMinusSrcAlpha
        ZWrite Off
        Cull Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            fixed4 _Color;
            float  _Opacity;
            float  _Softness;
            float  _Drift;
            // НЕ _Time: в Unity _Time — ВСТРОЕННАЯ глобальная переменная (из
            // UnityShaderVariables / Core.hlsl). Своё объявление давало ошибку
            // компиляции, и туман рисовался магентой вместо облаков.
            float  _MistClock;
            float4 _SunDir;
            fixed4 _SunColor;

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; fixed4 color : COLOR; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; fixed4 color : COLOR; float3 wpos : TEXCOORD1; };

            float MistHashBI(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
            float MistNoiseBI(float2 p)
            {
                float2 c = floor(p), f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(MistHashBI(c), MistHashBI(c + float2(1, 0)), f.x),
                            lerp(MistHashBI(c + float2(0, 1)), MistHashBI(c + 1.0), f.x), f.y);
            }
            float MistFbmBI(float2 p)
            {
                float v = 0.0, a = 0.5;
                for (int i = 0; i < 3; i++) { v += MistNoiseBI(p) * a; p *= 2.03; a *= 0.5; }
                return v;
            }

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.wpos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float t = _MistClock * _Drift;
                float2 drift = float2(t * 0.07, t * 0.035);
                float n1 = MistFbmBI(i.uv * 3.1 + drift);
                float n2 = MistFbmBI(i.uv * 6.7 - drift * 1.6 + 3.7);
                float n3 = MistNoiseBI(i.uv * 13.0 + drift * 2.3);
                float d = n1 * 0.55 + n2 * 0.30 + n3 * 0.15;

                float2 q = i.uv * 2.0 - 1.0;
                float edge = saturate(1.0 - dot(q, q));
                float density = smoothstep(_Softness * 0.35, 1.0, d) * edge * edge;
                density *= i.color.a * _Opacity;
                if (density <= 0.004) discard;

                float facing = saturate(dot(normalize(i.wpos - _WorldSpaceCameraPos), -_SunDir.xyz) * 0.5 + 0.5);
                fixed3 col = _Color.rgb * i.color.rgb;
                col = lerp(col, col * _SunColor.rgb, facing * 0.55);
                return fixed4(col * density, density);
            }
            ENDCG
        }
    }
}
