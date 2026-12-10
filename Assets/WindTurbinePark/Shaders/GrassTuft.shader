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
            float4 _GrassLodDistances;   // close, near, mid, far — границы ступеней, м
            float4 _GrassLodDensities;   // 60 / 16 / 5 / 1 шт/м²
            float4 _GrassEdge;           // x — плотность самой дальней ступени,
                                         // y — радиус травы (viewDistance),
                                         // z — ширина мягкого края, м
            float4 _GrassView;        // x — ближний радиус, y — дальний,
                                      // z — дальний радиус, w — ширина фейда
            float4 _GrassCarA;        // «лысый» прямоугольник под машиной: x, y — центр (x, z), z, w — куда смотрит нос
            float4 _GrassCarB;        // x — полуширина, y — полудлина (0 — прямоугольника нет)

            TEXTURE2D(_GrassTracks);
            SAMPLER(sampler_GrassTracks);
            float4 _GrassTrackArea;
            float4 _GrassLamp0;
            float4 _GrassLamp1;
            float4 _GrassLampDir;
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
                float3 worldPos   : TEXCOORD6;
            };

            // Для indirect-травы — собственная пара мягких конусов фар, без теней.
            float GrassHeadlight(float3 pos, float4 lamp)
            {
                float3 delta = pos - lamp.xyz;
                float d = length(delta);
                float range = max(_GrassLampDir.w, 0.01);
                float cone = smoothstep(0.72, 0.96, dot(delta / max(d, 0.001), normalize(_GrassLampDir.xyz + 0.00001)));
                float edge = saturate(1.0 - d / range);
                return lamp.w * cone * edge * edge / (1.0 + d * d * 0.025);
            }

            // Гасит насыщенность, сохраняя яркость: цвет «пыльный», как у травы
            // на солнце, а не кислотно-зелёный.
            // ВАЖНО: имя НЕ Desaturate. URP объявляет real3 Desaturate(real3, real)
            // в Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl,
            // и он попадает сюда по цепочке Core.hlsl -> ShaderVariablesFunctions.hlsl
            // -> Debug/DebuggingCommon.hlsl -> Color.hlsl. Второе определение функции —
            // ошибка компиляции шейдера, и ТРАВА НЕ РИСОВАЛАСЬ ВООБЩЕ (так вышло в v14e).
            // Свои функции в шейдерах проекта называем с префиксом (Grass.../Park...).
            float3 GrassDull(float3 c, float keep)
            {
                float l = dot(c, float3(0.299, 0.587, 0.114));
                return lerp(l.xxx, c, keep);
            }

            float3 RotateY(float3 v, float a)
            {
                float s, c;
                sincos(a, s, c);
                return float3(v.x * c + v.z * s, v.y, -v.x * s + v.z * c);
            }

            v2f vert (appdata v)
            {
                v2f o = (v2f)0;

                // буфер: 2 float4 на кустик
                //   m0 = (позиция.xyz, высота_в_см * 8 + вариант)
                //   m1 = (поворот, фаза ветра, ЯРУС, ширина в метрах)
                // Целое кодирование (см. GrassInstancer.AddCell): точность
                // float хватает, а дробные 0.75-шаги теряли цветы (1.0 → 0).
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
                float lodDistance = distance(origin.xz, _PlayerPos.xz);
                float transition = 2.0;
                // ПЯТЬ СТУПЕНЕЙ. ring — «ранг плотности» кустика (номер кустика,
                // делённый на площадь ячейки): при 60 шт/м² в ячейке 12×12 лежит
                // 8640 кустиков с рангами 0…60. Сравнивая ранг с разрешённой на
                // этой дистанции плотностью, получаем прореживание: вдали остаются
                // только НИЗКИЕ ранги — те же кустики, что видны и вблизи,
                // поэтому поле не «мигает» при шаге игрока.
                float targetDensity = lerp(_GrassLodDensities.x, _GrassLodDensities.y,
                    smoothstep(_GrassLodDistances.x - transition, _GrassLodDistances.x + transition, lodDistance));
                targetDensity = lerp(targetDensity, _GrassLodDensities.z,
                    smoothstep(_GrassLodDistances.y - transition, _GrassLodDistances.y + transition, lodDistance));
                targetDensity = lerp(targetDensity, _GrassLodDensities.w,
                    smoothstep(_GrassLodDistances.z - transition, _GrassLodDistances.z + transition, lodDistance));
                // ПЯТАЯ СТУПЕНЬ — край поля. Без неё трава обрывалась ровной
                // линией, и дальше была плоская зелёная заливка земли.
                targetDensity = lerp(targetDensity, _GrassEdge.x,
                    smoothstep(_GrassLodDistances.w - transition, _GrassEdge.y, lodDistance));
                // ПЛАВНОЕ ПОЯВЛЕНИЕ/ИСЧЕЗНОВЕНИЕ КУСТИКА.
                //
                // Было saturate((плотность − ранг) * 0.75): на границе
                // плотностей кустик возникал и пропадал ОДНИМ кадром, то есть
                // «щёлкал». При езде это читалось как рябь и мигание — именно
                // то, что просили сделать плавнее.
                //
                // Стало: окно 1.6 «ранга» вместо 0.75/1 — кустик появляется
                // постепенно и плавно теряет высоту (ниже), пока не исчезнет.
                // Ширина окна НЕ равна шагу плотности, поэтому вдали оно
                // захватывает больше кустиков — это компенсируется тем, что
                // окно сужается на дальнем краю поля (см. edge01 ниже).
                float lodFade = saturate((targetDensity - ring) * 1.6);

                // ЧЕМ ДАЛЬШЕ, ТЕМ ХУЖЕ: у дальних ступеней кустик мельче, ниже,
                // почти не качается и не приминается. Детали там всё равно
                // меньше пикселя, а платить за них приходится каждый кадр.
                float far01 = saturate((lodDistance - _GrassLodDistances.y) /
                                       max(1.0, _GrassEdge.y - _GrassLodDistances.y));
                float farScale = lerp(1.0, 0.55, far01);
                // ПЛАВНЫЙ РОСТ: кустик, который только что «разрешён» по
                // плотности (lodFade < 1), растёт из земли, а не выскакивает.
                // Корень не двигается — умножаем только высоту.
                // КОРЕНЬ ИЗВЛЕКАЕМ: при lodFade 0.1 высота уже 32%, иначе
                // кустик «висит» еле заметной щепкой почти всё окно. На нуле
                // высота нулевая — квад вырождается и не рисуется вовсе.
                float growScale = sqrt(saturate(lodFade));
                farScale *= growScale;

                // Растительность остаётся под игроком и машиной; деформация ниже.

                float h = saturate(v.vertex.y);       // 0 корень .. 1 кончик
                // xz — половина ширины в единицах меша; множим на метры
                float3 p = float3(v.vertex.x * width * farScale, v.vertex.y * height * farScale,
                                  v.vertex.z * width * farScale);
                p = RotateY(p, rot);
                // Прижимаем, но не удаляем растения под кузовом.
                float2 carRel = origin.xz - _GrassCarA.xy;
                float carAcross = carRel.x * _GrassCarA.w - carRel.y * _GrassCarA.z;
                float carAlong = carRel.x * _GrassCarA.z + carRel.y * _GrassCarA.w;
                float carPress = _GrassCarB.x > 0.0 && abs(carAcross) < _GrassCarB.x && abs(carAlong) < _GrassCarB.y ? 0.65 : 0.0;
                p.y *= 1.0 - carPress;
                p.xz += float2(_GrassCarA.z, _GrassCarA.w) * carPress * h * height * 0.65;
                // Текстура — только недавние отпечатки в окне вокруг машины.
                float2 trackOffset = abs(origin.xz - _GrassTrackArea.xy);
                if (_GrassTrackArea.w > 0.5 && max(trackOffset.x, trackOffset.y) < _GrassTrackArea.z)
                {
                    float4 track = SAMPLE_TEXTURE2D_LOD(_GrassTracks, sampler_GrassTracks, frac(origin.xz / 64.0), 0);
                    float amount = track.b;
                    float2 direction = track.rg * 2.0 - 1.0;
                    p.y *= 1.0 - amount * 0.78;
                    p.xz += direction * amount * h * height * 0.72;
                }

                // ---- ветер: сдвиг растёт к кончику, корень стоит на месте
                float2 windDir = normalize(_GrassWind.xy + float2(0.0001, 0.0001));
                float  windStr = _GrassWind.z * _GrassWind.w;
                float  t = _GrassWindTime;
                // две волны разной частоты — поле «бежит», а не мигает
                float wave = sin(t * 1.7 + phase + (origin.x + origin.z) * 0.08)
                           + 0.5 * sin(t * 2.9 + phase * 1.7);
                // вдали качание не читается — там его не считаем
                float3 wind = float3(windDir.x, 0, windDir.y) * wave
                            * _Sway * windStr * h * h * height * (1.0 - far01);

                // ---- приминание игроком
                float2 toPlayer = origin.xz - _PlayerPos.xz;
                float  d = length(toPlayer);
                float  push = saturate(1.0 - d / max(0.001, _PlayerPos.w));
                float3 bend = float3(toPlayer.x, 0, toPlayer.y) /
                              max(0.001, d) * push * h * h * 0.55;

                // МЯГКИЙ КРАЙ ПОЛЯ — и ничего кроме него.
                //
                // Здесь было ДВЕ ошибки подряд, и обе делали даль пустой.
                //
                // 1. sink = (1 − fade·lodFade)·height: кустик топился в землю не
                //    только у края, но и «за невидимость» по прореживанию. При
                //    малой плотности дальней ступени ранг кустика почти всегда
                //    больше плотности → lodFade ≈ 0 → sink ≈ 1.05 высоты.
                //
                // 2. fade считался от РАССТОЯНИЯ ДО КАМЕРЫ. Камера у нас на
                //    высоте ~10 м (обзор от машины / полёт), поэтому distCam в
                //    12 м от игрока — это уже 16 м, а 190 − 16 = 174 при ширине
                //    края 26 даёт fade = 1 только в упор: вся трава, кроме
                //    ближних ~12 м, уходила под землю. На земле оставалась
                //    только низкая текстура поля, и рисунок ложился на неё
                //    тёмными пятнами по границам ячеек.
                //
                // Теперь fade считается по РАССТОЯНИЮ ДО ИГРОКА (по горизонтали)
                // и только у самой границы радиуса травы.
                float distField = lodDistance;              // до игрока, а не до камеры
                // СГЛАЖЕННЫЙ край поля: было линейное saturate, из-за которого
                // на границе кустики «срезались» ровным кольцом. smoothstep
                // гасит их постепенно — кромка поля растворяется в ковре
                // дальней травы (GrassCarpet), а не обрывается.
                float fade = smoothstep(0.0, 1.0, saturate((_GrassEdge.y - distField) / max(0.01, _GrassEdge.z)));
                float sink = (1.0 - fade) * height * 1.05;
                // для сгущения цвета вдали нужно расстояние ДО КАМЕРЫ
                float distCam = distCam0;

                float3 world = origin + p + wind + bend + float3(0, -sink, 0);

                o.pos = TransformWorldToHClip(world);
                // Цветочные карточки — атлас 4 вариантов; трава использует полную текстуру.
                o.uv = variant >= 4.0 ? float2((v.uv.x + floor(phase * (4.0 / 6.2831853))) * 0.25, v.uv.y) : v.uv;
                o.heightFade = h;
                o.variant = variant;
                o.fogCoord = ComputeFogFactor(o.pos.z);
                o.distCam = distCam;      // для сгущения цвета вдали
                o.ring = ring;
                o.worldPos = world;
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
                clip(tex.a - _Cutoff);

                float h = i.heightFade;              // 0 у корня, 1 у кончика

                // --- два оттенка: у земли тёмный и холодный, к кончику светлее
                half3 baseCol = lerp(_ColorLow.rgb, _ColorHigh.rgb, smoothstep(0.0, 1.0, h));
                // вдали кустики меньше пикселя: без сгущения цвета ковёр
                // «растворяется» и поле выглядит лысым
                float dense = saturate(1.0 - i.distCam / 90.0);
                baseCol = lerp(baseCol * 1.12, baseCol, dense);
                // НАСЫЩЕННОСТЬ: текстура травы и так зелёная, а поверх работают
                // ещё блум и квантование — получался «зелёный перебор».
                baseCol = GrassDull(baseCol, 0.78);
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
                          + albedo * mainLight.color * rim * 0.6;

                // При выключенных фарах вообще не считаем два конуса для каждого пикселя травы.
                if (_GrassLamp0.w > 0.001)
                    rgb += albedo * (GrassHeadlight(i.worldPos, _GrassLamp0) + GrassHeadlight(i.worldPos, _GrassLamp1)) * ao;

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
            float4 _GrassLodDistances;
            float4 _GrassLodDensities;
            float4 _GrassEdge;
            float4 _GrassView;
            float4 _GrassCarA;
            float4 _GrassCarB;

            sampler2D _GrassTracks;
            float4 _GrassTrackArea;
            float4 _GrassLamp0;
            float4 _GrassLamp1;
            float4 _GrassLampDir;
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
                float3 worldPos : TEXCOORD6;
                UNITY_FOG_COORDS(3)
            };

            // Для indirect-травы — собственная пара мягких конусов фар, без теней.
            float GrassHeadlight(float3 pos, float4 lamp)
            {
                float3 delta = pos - lamp.xyz;
                float d = length(delta);
                float range = max(_GrassLampDir.w, 0.01);
                float cone = smoothstep(0.72, 0.96, dot(delta / max(d, 0.001), normalize(_GrassLampDir.xyz + 0.00001)));
                float edge = saturate(1.0 - d / range);
                return lamp.w * cone * edge * edge / (1.0 + d * d * 0.025);
            }

            // Гасит насыщенность, сохраняя яркость: цвет «пыльный», как у травы
            // на солнце, а не кислотно-зелёный.
            // ВАЖНО: имя НЕ Desaturate. URP объявляет real3 Desaturate(real3, real)
            // в Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl,
            // и он попадает сюда по цепочке Core.hlsl -> ShaderVariablesFunctions.hlsl
            // -> Debug/DebuggingCommon.hlsl -> Color.hlsl. Второе определение функции —
            // ошибка компиляции шейдера, и ТРАВА НЕ РИСОВАЛАСЬ ВООБЩЕ (так вышло в v14e).
            // Свои функции в шейдерах проекта называем с префиксом (Grass.../Park...).
            float3 GrassDull(float3 c, float keep)
            {
                float l = dot(c, float3(0.299, 0.587, 0.114));
                return lerp(l.xxx, c, keep);
            }

            float3 RotateY(float3 v, float a)
            {
                float s, c;
                sincos(a, s, c);
                return float3(v.x * c + v.z * s, v.y, -v.x * s + v.z * c);
            }

            v2f vert (appdata v)
            {
                v2f o = (v2f)0;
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
                float lodDistance = distance(origin.xz, _PlayerPos.xz);
                float transition = 2.0;
                // ПЯТЬ СТУПЕНЕЙ. ring — «ранг плотности» кустика (номер кустика,
                // делённый на площадь ячейки): при 60 шт/м² в ячейке 12×12 лежит
                // 8640 кустиков с рангами 0…60. Сравнивая ранг с разрешённой на
                // этой дистанции плотностью, получаем прореживание: вдали остаются
                // только НИЗКИЕ ранги — те же кустики, что видны и вблизи,
                // поэтому поле не «мигает» при шаге игрока.
                float targetDensity = lerp(_GrassLodDensities.x, _GrassLodDensities.y,
                    smoothstep(_GrassLodDistances.x - transition, _GrassLodDistances.x + transition, lodDistance));
                targetDensity = lerp(targetDensity, _GrassLodDensities.z,
                    smoothstep(_GrassLodDistances.y - transition, _GrassLodDistances.y + transition, lodDistance));
                targetDensity = lerp(targetDensity, _GrassLodDensities.w,
                    smoothstep(_GrassLodDistances.z - transition, _GrassLodDistances.z + transition, lodDistance));
                // ПЯТАЯ СТУПЕНЬ — край поля. Без неё трава обрывалась ровной
                // линией, и дальше была плоская зелёная заливка земли.
                targetDensity = lerp(targetDensity, _GrassEdge.x,
                    smoothstep(_GrassLodDistances.w - transition, _GrassEdge.y, lodDistance));
                // ПЛАВНОЕ ПОЯВЛЕНИЕ/ИСЧЕЗНОВЕНИЕ КУСТИКА.
                //
                // Было saturate((плотность − ранг) * 0.75): на границе
                // плотностей кустик возникал и пропадал ОДНИМ кадром, то есть
                // «щёлкал». При езде это читалось как рябь и мигание — именно
                // то, что просили сделать плавнее.
                //
                // Стало: окно 1.6 «ранга» вместо 0.75/1 — кустик появляется
                // постепенно и плавно теряет высоту (ниже), пока не исчезнет.
                // Ширина окна НЕ равна шагу плотности, поэтому вдали оно
                // захватывает больше кустиков — это компенсируется тем, что
                // окно сужается на дальнем краю поля (см. edge01 ниже).
                float lodFade = saturate((targetDensity - ring) * 1.6);

                // ЧЕМ ДАЛЬШЕ, ТЕМ ХУЖЕ: у дальних ступеней кустик мельче, ниже,
                // почти не качается и не приминается. Детали там всё равно
                // меньше пикселя, а платить за них приходится каждый кадр.
                float far01 = saturate((lodDistance - _GrassLodDistances.y) /
                                       max(1.0, _GrassEdge.y - _GrassLodDistances.y));
                float farScale = lerp(1.0, 0.55, far01);
                // ПЛАВНЫЙ РОСТ: кустик, который только что «разрешён» по
                // плотности (lodFade < 1), растёт из земли, а не выскакивает.
                // Корень не двигается — умножаем только высоту.
                // КОРЕНЬ ИЗВЛЕКАЕМ: при lodFade 0.1 высота уже 32%, иначе
                // кустик «висит» еле заметной щепкой почти всё окно. На нуле
                // высота нулевая — квад вырождается и не рисуется вовсе.
                float growScale = sqrt(saturate(lodFade));
                farScale *= growScale;

                // Растительность остаётся под игроком и машиной; деформация ниже.

                float h = saturate(v.vertex.y);
                float3 p = float3(v.vertex.x * width * farScale, v.vertex.y * height * farScale,
                                  v.vertex.z * width * farScale);
                p = RotateY(p, rot);
                // Прижимаем, но не удаляем растения под кузовом.
                float2 carRel = origin.xz - _GrassCarA.xy;
                float carAcross = carRel.x * _GrassCarA.w - carRel.y * _GrassCarA.z;
                float carAlong = carRel.x * _GrassCarA.z + carRel.y * _GrassCarA.w;
                float carPress = _GrassCarB.x > 0.0 && abs(carAcross) < _GrassCarB.x && abs(carAlong) < _GrassCarB.y ? 0.65 : 0.0;
                p.y *= 1.0 - carPress;
                p.xz += float2(_GrassCarA.z, _GrassCarA.w) * carPress * h * height * 0.65;
                // Текстура — только недавние отпечатки в окне вокруг машины.
                float2 trackOffset = abs(origin.xz - _GrassTrackArea.xy);
                if (_GrassTrackArea.w > 0.5 && max(trackOffset.x, trackOffset.y) < _GrassTrackArea.z)
                {
                    float4 track = tex2Dlod(_GrassTracks, float4(frac(origin.xz / 64.0), 0, 0));
                    float amount = track.b;
                    float2 direction = track.rg * 2.0 - 1.0;
                    p.y *= 1.0 - amount * 0.78;
                    p.xz += direction * amount * h * height * 0.72;
                }

                float2 windDir = normalize(_GrassWind.xy + float2(0.0001, 0.0001));
                float windStr = _GrassWind.z * _GrassWind.w;
                float t = _GrassWindTime;
                float wave = sin(t * 1.7 + phase + (origin.x + origin.z) * 0.08)
                           + 0.5 * sin(t * 2.9 + phase * 1.7);
                // вдали качание не читается — там его не считаем
                float3 wind = float3(windDir.x, 0, windDir.y) * wave
                            * _Sway * windStr * h * h * height * (1.0 - far01);

                float2 toPlayer = origin.xz - _PlayerPos.xz;
                float d = length(toPlayer);
                float push = saturate(1.0 - d / max(0.001, _PlayerPos.w));
                float3 bend = float3(toPlayer.x, 0, toPlayer.y) /
                              max(0.001, d) * push * h * h * 0.55;

                // МЯГКИЙ КРАЙ ПОЛЯ — и ничего кроме него.
                //
                // Здесь было ДВЕ ошибки подряд, и обе делали даль пустой.
                //
                // 1. sink = (1 − fade·lodFade)·height: кустик топился в землю не
                //    только у края, но и «за невидимость» по прореживанию. При
                //    малой плотности дальней ступени ранг кустика почти всегда
                //    больше плотности → lodFade ≈ 0 → sink ≈ 1.05 высоты.
                //
                // 2. fade считался от РАССТОЯНИЯ ДО КАМЕРЫ. Камера у нас на
                //    высоте ~10 м (обзор от машины / полёт), поэтому distCam в
                //    12 м от игрока — это уже 16 м, а 190 − 16 = 174 при ширине
                //    края 26 даёт fade = 1 только в упор: вся трава, кроме
                //    ближних ~12 м, уходила под землю. На земле оставалась
                //    только низкая текстура поля, и рисунок ложился на неё
                //    тёмными пятнами по границам ячеек.
                //
                // Теперь fade считается по РАССТОЯНИЮ ДО ИГРОКА (по горизонтали)
                // и только у самой границы радиуса травы.
                float distField = lodDistance;              // до игрока, а не до камеры
                // СГЛАЖЕННЫЙ край поля: было линейное saturate, из-за которого
                // на границе кустики «срезались» ровным кольцом. smoothstep
                // гасит их постепенно — кромка поля растворяется в ковре
                // дальней травы (GrassCarpet), а не обрывается.
                float fade = smoothstep(0.0, 1.0, saturate((_GrassEdge.y - distField) / max(0.01, _GrassEdge.z)));
                float sink = (1.0 - fade) * height * 1.05;
                // для сгущения цвета вдали нужно расстояние ДО КАМЕРЫ
                float distCam = distCam0;

                float3 world = origin + p + wind + bend + float3(0, -sink, 0);
                o.pos = UnityWorldToClipPos(world);
                // Цветочные карточки — атлас 4 вариантов; трава использует полную текстуру.
                o.uv = variant >= 4.0 ? float2((v.uv.x + floor(phase * (4.0 / 6.2831853))) * 0.25, v.uv.y) : v.uv;
                o.heightFade = h;
                o.variant = variant;
                o.distCam = distCam;      // для сгущения цвета вдали
                o.ring = ring;
                o.worldPos = world;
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
                clip(tex.a - _Cutoff);

                float h = i.heightFade;
                fixed3 baseCol = lerp(_ColorLow.rgb, _ColorHigh.rgb,
                                      smoothstep(0.0, 1.0, h));
                float dense = saturate(1.0 - i.distCam / 90.0);
                baseCol = lerp(baseCol * 1.12, baseCol, dense);
                baseCol = GrassDull(baseCol, 0.78);      // см. URP-ветку
                fixed3 albedo = tex.rgb * (isFlower ? _Color.rgb : baseCol);

                float3 up = float3(0.35, 0.9, 0.35);
                float ndl = saturate(dot(up, _WorldSpaceLightPos0.xyz)) * 0.65 + 0.35;
                float rim = pow(h, 2.2) * _TipGlow;
                float ao = lerp(0.32, 1.0, smoothstep(0.0, 0.85, h));

                fixed3 rgb = albedo * (_LightColor0.rgb * ndl +
                                       ShadeSH9(float4(0, 1, 0, 1)) * _Ambient) * ao
                           + albedo * _LightColor0.rgb * rim * 0.6;
                // При выключенных фарах вообще не считаем два конуса для каждого пикселя травы.
                if (_GrassLamp0.w > 0.001)
                    rgb += albedo * (GrassHeadlight(i.worldPos, _GrassLamp0) + GrassHeadlight(i.worldPos, _GrassLamp1)) * ao;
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
