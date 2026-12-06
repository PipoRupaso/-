// ТРАВА ПАРКА ВЭУ — GPU-инстансинг (Graphics.RenderMeshIndirect).
//
// Всё, что раньше считал C# на CPU (изгиб каждой травинки, приминание
// игроком), теперь делает видеокарта в вершинном шейдере на ОДНОМ вызове
// отрисовки. Ключевой приём: смещение умножается на высоту точки по
// травинке (h = 0 у корня, 1 у кончика), поэтому КОРЕНЬ НЕ ДВИГАЕТСЯ и
// травинка не отрывается от земли — прошлая проблема решена без CPU.
//
// Что есть:
//   • инстансы — один общий буфер кустиков, CPU не трогает вершины;
//   • фрустум-куллинг — считает C# (GrassInstancer): в буфер инстансов
//     попадают только те, что в поле зрения камеры;
//   • ветер — _GrassWind публикует WindSystem (направление + сила);
//   • приминание игроком — _PlayerPos / _PlayerRadius.
Shader "WindTurbinePark/Grass"
{
    Properties
    {
        _MainTex ("Blade 1", 2D) = "white" {}
        _MainTex2 ("Blade 2", 2D) = "white" {}
        _MainTex3 ("Blade 3", 2D) = "white" {}
        _MainTex4 ("Blade 4", 2D) = "white" {}
        // цветы (вариант текстуры 1.0 и выше): ромашка, василёк, лютик, клевер
        _MainTex5 ("Flower 1", 2D) = "white" {}
        _MainTex6 ("Flower 2", 2D) = "white" {}
        _MainTex7 ("Flower 3", 2D) = "white" {}
        _MainTex8 ("Flower 4", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _Cutoff ("Alpha Cutoff", Range(0,1)) = 0.42
        _Ambient ("Ambient Boost", Range(0,1)) = 0.55
        _Sway ("Сила качания", Range(0,1)) = 0.18
        _ColorLow ("Низ травинки", Color) = (0.16, 0.28, 0.09, 1)
        _ColorHigh ("Верх травинки", Color) = (0.55, 0.78, 0.28, 1)
        _TipGlow ("Просвет на кончике", Range(0,2)) = 0.55
    }

    // ================= URP =================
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

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_MainTex);   SAMPLER(sampler_MainTex);
            TEXTURE2D(_MainTex2);  SAMPLER(sampler_MainTex2);
            TEXTURE2D(_MainTex3);  SAMPLER(sampler_MainTex3);
            TEXTURE2D(_MainTex4);  SAMPLER(sampler_MainTex4);
            TEXTURE2D(_MainTex5);  SAMPLER(sampler_MainTex5);
            TEXTURE2D(_MainTex6);  SAMPLER(sampler_MainTex6);
            TEXTURE2D(_MainTex7);  SAMPLER(sampler_MainTex7);
            TEXTURE2D(_MainTex8);  SAMPLER(sampler_MainTex8);
            half4  _Color;
            float  _Cutoff;
            float  _Ambient;
            float  _Sway;
            half4  _ColorLow;
            half4  _ColorHigh;
            float  _TipGlow;

            float4 _GrassWind;        // xy — направление, z — сила, w — порыв
            float  _GrassWindTime;
            float4 _PlayerPos;        // xyz — игрок, w — радиус приминания
            float4 _GrassView;        // x — ближний радиус, y — дальний,
                                      // z — дальний радиус, w — ширина фейда

            StructuredBuffer<float4> _GrassMatrix;   // 2 float4 на кустик

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv     : TEXCOORD0;
                float2 uv1    : TEXCOORD1;   // x — вариант текстуры
                uint   iid    : SV_InstanceID;
            };

            struct v2f
            {
                float4 pos        : SV_POSITION;
                float2 uv         : TEXCOORD0;
                float  heightFade : TEXCOORD1;
                float  variant    : TEXCOORD2;
                float  fogCoord   : TEXCOORD3;
                float  distCam    : TEXCOORD4;
                float  ring       : TEXCOORD5;   // 0 — крупный ярус, 1 — мелкий
            };

            float3 RotateY(float3 v, float a)
            {
                float s, c;
                sincos(a, s, c);
                return float3(v.x * c + v.z * s, v.y, -v.x * s + v.z * c);
            }

            v2f vert (appdata v)
            {
                v2f o;

                // буфер: 2 float4 на кустик
                //   m0 = (позиция.xyz, высота_в_см * 8 + вариант)
                //   m1 = (поворот, фаза ветра, ЯРУС, ширина в метрах)
                // Целое кодирование (см. GrassInstancer.AddCell): точность
                // float хватает, а дробные 0.75-шаги теряли цветы (1.0 → 0).
                // У каждого участка СВОЙ буфер инстансов, данные в нём лежат
                // с нуля, поэтому индекс — просто номер инстанса. Никаких
                // смещений: смещение внутри общего буфера приходилось бы
                // считать по-разному на разных платформах (SV_InstanceID то
                // включает startInstanceLocation, то нет) — и трава молча
                // исчезала.
                float4 m0 = _GrassMatrix[v.iid * 2 + 0];
                float4 m1 = _GrassMatrix[v.iid * 2 + 1];

                float3 origin = m0.xyz;
                float code = m0.w;
                float height = floor(code / 8.0) * 0.01;      // сантиметры → метры
                float variant = code - floor(code / 8.0) * 8.0;  // 0…7: 0-3 трава, 4-7 цветок
                float rot = m1.x;
                float phase = m1.y;
                float ring = m1.z;                      // 0 ближний, 1 дальний
                float width = m1.w;

                // ---- ЯРУС. Трава делится на две ступени детализации:
                //   ring = 0 — крупные ближние кустики,
                //   ring = 1 — мелкая трава дальних колец.
                // Вдали кустик меньше пикселя, но GPU всё равно гоняет его
                // вершины и выборки текстуры — именно это и «пролагивало».
                // Дальний ярус вблизи не рисуем, ближний вдали — тоже.
                float distCam0 = distance(origin, _WorldSpaceCameraPos);
                //   ring = 2 — дальний ярус-силуэт: живёт только за полем
                if (ring < 0.5 && distCam0 > _GrassView.x * 1.35) return o;
                if (ring > 0.5 && distCam0 < _GrassView.x * 0.80) return o;

                float h = saturate(v.vertex.y);       // 0 корень .. 1 кончик
                // xz — половина ширины в единицах меша; множим на метры
                float3 p = float3(v.vertex.x * width, v.vertex.y * height,
                                  v.vertex.z * width);
                p = RotateY(p, rot);

                // ---- ветер: сдвиг растёт к кончику, корень стоит на месте
                float2 windDir = normalize(_GrassWind.xy + float2(0.0001, 0.0001));
                float  windStr = _GrassWind.z * _GrassWind.w;
                float  t = _GrassWindTime;
                // две волны разной частоты — поле «бежит», а не мигает
                float wave = sin(t * 1.7 + phase + (origin.x + origin.z) * 0.08)
                           + 0.5 * sin(t * 2.9 + phase * 1.7);
                float3 wind = float3(windDir.x, 0, windDir.y) * wave
                            * _Sway * windStr * h * h * height;

                // ---- приминание игроком
                float2 toPlayer = origin.xz - _PlayerPos.xz;
                float  d = length(toPlayer);
                float  push = saturate(1.0 - d / max(0.001, _PlayerPos.w));
                float3 bend = float3(toPlayer.x, 0, toPlayer.y) /
                              max(0.001, d) * push * h * h * 0.55;

                // мягкий край поля травы: у самой границы радиуса кустик уходит
                // в землю — так круг травы не выглядит «проплешиной»
                float distCam = distCam0;
                float fade = saturate((_GrassView.z - distCam) / max(0.01, _GrassView.w));
                // Дальний ярус-силуэт НЕ топим у края поля: он специально
                // живёт дальше него, и прежняя формула убирала его целиком —
                // именно поэтому вдали земля оставалась голой.
                float sink = ring > 1.5 ? 0.0 : (1.0 - fade) * height * 1.05;

                float3 world = origin + p + wind + bend + float3(0, -sink, 0);

                o.pos = TransformWorldToHClip(world);
                o.uv = v.uv;
                o.heightFade = h;
                o.variant = variant;
                o.fogCoord = ComputeFogFactor(o.pos.z);
                o.distCam = distCam;      // для сгущения цвета вдали
                o.ring = ring;
                return o;
            }

            half4 frag (v2f i) : SV_Target
            {
                // Слот выбирается вариантом из буфера инстансов:
                //   0.00…0.75 — четыре травинки, 1.00…1.75 — четыре цветка.
                // Цветку цвет НЕ тонируем травяным градиентом (иначе ромашка
                // стала бы зелёной): он берёт свой цвет из карточки.
                bool isFlower = i.variant >= 3.5;      // варианты 4…7 — цветы
                float v = isFlower ? i.variant - 4.0 : i.variant;

                half4 tex;
                if (isFlower)
                {
                    // 4…7 → _MainTex5…8 (ромашка, василёк, лютик, клевер)
                    if      (v < 0.5) tex = SAMPLE_TEXTURE2D(_MainTex5, sampler_MainTex5, i.uv);
                    else if (v < 1.5) tex = SAMPLE_TEXTURE2D(_MainTex6, sampler_MainTex6, i.uv);
                    else if (v < 2.5) tex = SAMPLE_TEXTURE2D(_MainTex7, sampler_MainTex7, i.uv);
                    else              tex = SAMPLE_TEXTURE2D(_MainTex8, sampler_MainTex8, i.uv);
                }
                else
                {
                    // 0…3 → _MainTex1…4
                    if      (v < 0.5) tex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv);
                    else if (v < 1.5) tex = SAMPLE_TEXTURE2D(_MainTex2, sampler_MainTex2, i.uv);
                    else if (v < 2.5) tex = SAMPLE_TEXTURE2D(_MainTex3, sampler_MainTex3, i.uv);
                    else              tex = SAMPLE_TEXTURE2D(_MainTex4, sampler_MainTex4, i.uv);
                }
                tex *= _Color;
                // Силуэт вдали: мип-уровень съедает альфу, и кустик исчезает.
                // Поднимаем её — вдали важна не форма, а само пятно зелени.
                if (i.ring > 1.5) tex.a = saturate(tex.a * 2.2);
                clip(tex.a - _Cutoff);

                float h = i.heightFade;              // 0 у корня, 1 у кончика

                // --- два оттенка: у земли тёмный и холодный, к кончику светлее
                half3 baseCol = lerp(_ColorLow.rgb, _ColorHigh.rgb, smoothstep(0.0, 1.0, h));
                // вдали кустики меньше пикселя: без сгущения цвета ковёр
                // «растворяется» и поле выглядит лысым
                float dense = saturate(1.0 - i.distCam / 90.0);
                baseCol = lerp(baseCol * 1.12, baseCol, dense);
                half3 albedo = tex.rgb * (isFlower ? _Color.rgb : baseCol);

                // --- объём: нормаль «в стороны», поэтому свет лепит кустик
                float3 up = float3(0.35, 0.9, 0.35);   // чуть скошенная нормаль
                Light mainLight = GetMainLight();
                float ndl = saturate(dot(up, mainLight.direction)) * 0.65 + 0.35;

                // --- просвет на кончике (как у настоящей травы на солнце)
                float rim = pow(h, 2.2) * _TipGlow;
                float3 amb = SampleSH(float3(0, 1, 0)) * _Ambient;

                // тёмное основание даёт глубину сплошному ковру травы
                float ao = lerp(0.32, 1.0, smoothstep(0.0, 0.85, h));

                half3 rgb = albedo * (mainLight.color * ndl + amb) * ao
                          + albedo * mainLight.color * rim;

                // лёгкая «фотографичность»: подъём тёмных мест
                rgb = rgb / (1.0 + rgb * 0.18);

                rgb = MixFog(rgb, i.fogCoord);
                return half4(rgb, 1);
            }
            ENDHLSL
        }
    }

    // ================= Built-in RP =================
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
            #pragma target 4.5
            #pragma multi_compile_fog
            #include "UnityCG.cginc"
            #include "Lighting.cginc"

            sampler2D _MainTex;
            sampler2D _MainTex2;
            sampler2D _MainTex3;
            sampler2D _MainTex4;
            sampler2D _MainTex5;
            sampler2D _MainTex6;
            sampler2D _MainTex7;
            sampler2D _MainTex8;
            fixed4 _Color;
            float _Cutoff;
            float _Ambient;
            float _Sway;
            fixed4 _ColorLow;
            fixed4 _ColorHigh;
            float _TipGlow;

            float4 _GrassWind;
            float  _GrassWindTime;
            float4 _PlayerPos;
            float4 _GrassView;

            StructuredBuffer<float4> _GrassMatrix;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv     : TEXCOORD0;
                float2 uv1    : TEXCOORD1;
                uint   iid    : SV_InstanceID;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float heightFade : TEXCOORD1;
                float variant : TEXCOORD2;
                float distCam : TEXCOORD4;
                float ring : TEXCOORD5;
                UNITY_FOG_COORDS(3)
            };

            float3 RotateY(float3 v, float a)
            {
                float s, c;
                sincos(a, s, c);
                return float3(v.x * c + v.z * s, v.y, -v.x * s + v.z * c);
            }

            v2f vert (appdata v)
            {
                v2f o;
                // У каждого участка СВОЙ буфер инстансов, данные в нём лежат
                // с нуля, поэтому индекс — просто номер инстанса. Никаких
                // смещений: смещение внутри общего буфера приходилось бы
                // считать по-разному на разных платформах (SV_InstanceID то
                // включает startInstanceLocation, то нет) — и трава молча
                // исчезала.
                float4 m0 = _GrassMatrix[v.iid * 2 + 0];
                float4 m1 = _GrassMatrix[v.iid * 2 + 1];

                // m0 = (позиция.xyz, высота_в_см * 8 + вариант)
                // m1 = (поворот, фаза ветра, ЯРУС, ширина)
                float3 origin = m0.xyz;
                float code = m0.w;
                float height = floor(code / 8.0) * 0.01;
                float variant = code - floor(code / 8.0) * 8.0;
                float rot = m1.x;
                float phase = m1.y;
                float ring = m1.z;
                float width = m1.w;

                // ярус (см. URP-ветку): 0 — крупный ближний, 1 — мелкий дальний
                float distCam0 = distance(origin, _WorldSpaceCameraPos);
                //   ring = 2 — дальний ярус-силуэт: живёт только за полем
                if (ring < 0.5 && distCam0 > _GrassView.x * 1.35) return o;
                if (ring > 0.5 && distCam0 < _GrassView.x * 0.80) return o;

                float h = saturate(v.vertex.y);
                float3 p = float3(v.vertex.x * width, v.vertex.y * height,
                                  v.vertex.z * width);
                p = RotateY(p, rot);

                float2 windDir = normalize(_GrassWind.xy + float2(0.0001, 0.0001));
                float windStr = _GrassWind.z * _GrassWind.w;
                float t = _GrassWindTime;
                float wave = sin(t * 1.7 + phase + (origin.x + origin.z) * 0.08)
                           + 0.5 * sin(t * 2.9 + phase * 1.7);
                float3 wind = float3(windDir.x, 0, windDir.y) * wave
                            * _Sway * windStr * h * h * height;

                float2 toPlayer = origin.xz - _PlayerPos.xz;
                float d = length(toPlayer);
                float push = saturate(1.0 - d / max(0.001, _PlayerPos.w));
                float3 bend = float3(toPlayer.x, 0, toPlayer.y) /
                              max(0.001, d) * push * h * h * 0.55;

                // мягкий край поля травы: у самой границы радиуса кустик уходит
                // в землю — так круг травы не выглядит «проплешиной»
                float distCam = distCam0;
                float fade = saturate((_GrassView.z - distCam) / max(0.01, _GrassView.w));
                // Дальний ярус-силуэт НЕ топим у края поля: он специально
                // живёт дальше него, и прежняя формула убирала его целиком —
                // именно поэтому вдали земля оставалась голой.
                float sink = ring > 1.5 ? 0.0 : (1.0 - fade) * height * 1.05;

                float3 world = origin + p + wind + bend + float3(0, -sink, 0);
                o.pos = UnityWorldToClipPos(world);
                o.uv = v.uv;
                o.heightFade = h;
                o.variant = variant;
                o.distCam = distCam;      // для сгущения цвета вдали
                o.ring = ring;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                bool isFlower = i.variant >= 3.5;      // варианты 4…7 — цветы
                float v = isFlower ? i.variant - 4.0 : i.variant;

                fixed4 tex;
                if (isFlower)
                {
                    if      (v < 0.5) tex = tex2D(_MainTex5, i.uv);
                    else if (v < 1.5) tex = tex2D(_MainTex6, i.uv);
                    else if (v < 2.5) tex = tex2D(_MainTex7, i.uv);
                    else              tex = tex2D(_MainTex8, i.uv);
                }
                else
                {
                    if      (v < 0.5) tex = tex2D(_MainTex, i.uv);
                    else if (v < 1.5) tex = tex2D(_MainTex2, i.uv);
                    else if (v < 2.5) tex = tex2D(_MainTex3, i.uv);
                    else              tex = tex2D(_MainTex4, i.uv);
                }
                tex *= _Color;
                // Силуэт вдали: мип-уровень съедает альфу, и кустик исчезает.
                // Поднимаем её — вдали важна не форма, а само пятно зелени.
                if (i.ring > 1.5) tex.a = saturate(tex.a * 2.2);
                clip(tex.a - _Cutoff);

                float h = i.heightFade;
                fixed3 baseCol = lerp(_ColorLow.rgb, _ColorHigh.rgb,
                                      smoothstep(0.0, 1.0, h));
                float dense = saturate(1.0 - i.distCam / 90.0);
                baseCol = lerp(baseCol * 1.12, baseCol, dense);
                fixed3 albedo = tex.rgb * (isFlower ? _Color.rgb : baseCol);

                float3 up = float3(0.35, 0.9, 0.35);
                float ndl = saturate(dot(up, _WorldSpaceLightPos0.xyz)) * 0.65 + 0.35;
                float rim = pow(h, 2.2) * _TipGlow;
                float ao = lerp(0.32, 1.0, smoothstep(0.0, 0.85, h));

                fixed3 rgb = albedo * (_LightColor0.rgb * ndl +
                                       ShadeSH9(float4(0, 1, 0, 1)) * _Ambient) * ao
                           + albedo * _LightColor0.rgb * rim;
                rgb = rgb / (1.0 + rgb * 0.18);

                fixed4 result = fixed4(rgb, 1);
                UNITY_APPLY_FOG(i.fogCoord, result);
                return result;
            }
            ENDCG
        }
    }

    Fallback Off
}
