// Небо: купол-меш + процедурная текстура облаков + аналитическое рассеяние.
//
// Один файл на URP и Built-in (правило проекта: правки дублируются в оба
// SubShader). Что здесь считается по-настоящему, а не «на глазок»:
//
//   • градиент неба строится по углу к солнцу (Рэлей + Ми), поэтому днём
//     около солнца небо светлее и белее, а в противостоянии — глубже и
//     синее. Это главное, что отличает «настоящее» небо от двух цветов,
//     залитых линейно.
//   • Mie-ореол (две экспоненты по углу) даёт яркое пятно вокруг солнца и
//     тёплую дымку у горизонта в сторону солнца.
//   • солнечный диск считается с потемнением к краю (limb darkening) —
//     без него диск выглядит наклейкой.
//   • облака: три выборки (две крупные + мелкая деталь), порог «поедает»
//     деталь — край получается рваным, а не гладкой маской. Освещение
//     считается по толщине и направлению на солнце: плотная часть тёмная,
//     тонкая кайма у солнца — серебристая.
//   • ночью: звёздное поле из кубической проекции (без полярных сгустков и
//     швов в виде решётки), три слоя яркости, мерцание, цветовые оттенки
//     звёзд, Млечный Путь из шума облачной текстуры, луна с кратерами и
//     падающая звезда.
//   • дизеринг в конце: без него на ночном небе видны полосы квантования.
//
// Почему кубическая проекция для звёзд: сферические координаты (atan2/asin)
// дают сгущение у полюсов и шов на меридиане — на скриншотах это читалось
// сеткой из точек. Куб даёт равномерную плотность.
Shader "WindTurbinePark/Sky"
{
    Properties
    {
        _SkyZenith ("Zenith", Color) = (0.20, 0.42, 0.78, 1)
        _SkyHorizon ("Horizon", Color) = (0.68, 0.79, 0.90, 1)
        _CloudLit ("Cloud lit", Color) = (0.97, 0.97, 0.99, 1)
        _CloudShade ("Cloud shade", Color) = (0.62, 0.66, 0.74, 1)
        _Night ("Night", Range(0,1)) = 0
        _CloudCoverage ("Coverage", Range(0,1)) = 0.45
        _CloudScale ("Cloud scale", Range(0.02,0.5)) = 0.075
        _SkyHaze ("Дымка у горизонта", Range(0,2)) = 1
        _SunStrength ("Сила солнца", Range(0,3)) = 1
        _StarBrightness ("Яркость звёзд", Range(0,3)) = 1
        _StarDensity ("Плотность звёзд", Range(0,1)) = 0.55
        _MilkyWay ("Млечный Путь", Range(0,2)) = 1
    }

    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background"
               "PreviewType"="Skybox" "IgnoreProjector"="True" }
        Cull Front
        ZWrite Off
        ZTest Always          // купол всегда за геометрией, не режет её

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            float4 _SkyZenith;
            float4 _SkyHorizon;
            float4 _CloudLit;
            float4 _CloudShade;
            float4 _CloudOffset;
            float _CloudCoverage;
            float _CloudScale;
            float _Night;
            float4 _SunDir;
            float _SkyHaze;
            float _SunStrength;
            float _StarBrightness;
            float _StarDensity;
            float _MilkyWay;

            TEXTURE2D(_CloudTex);
            SAMPLER(sampler_CloudTex);

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 dir : TEXCOORD1;
            };

            // ----------------------------------------------------------- хэши
            float SkyHash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float SkyHash11(float x)
            {
                return frac(sin(x * 127.1 + 3.17) * 43758.5453);
            }

            // ------------------------------------------------------- звёзды
            // Кубическая проекция: выбираем грань по наибольшей компоненте.
            // Звёзды — точки, поэтому швы граней не читаются.
            // Один слой звёзд. Слой задаётся числами, а не массивом: локальные
            // массивы с индексом из цикла в Built-in CG ненадёжны.
            //   scale — сколько ячеек на грань куба; keep — доля звёзд;
            //   radius — размер в единицах грани; amp — вклад слоя.
            float3 SkyStarLayer(float2 uv, float face, float night,
                                float scale, float keep, float radius, float amp)
            {
                float2 g = (uv * 0.5 + 0.5) * scale + face * 37.31;
                float2 cell = floor(g);
                float h = SkyHash21(cell);
                if (h <= keep) return 0;
                // положение звезды внутри ячейки
                float2 jitter = float2(SkyHash21(cell + 1.7), SkyHash21(cell + 5.3));
                float2 local = frac(g) - jitter;
                float r = length(local);
                // яркость по степенному закону: ярких мало, слабых много
                float mag = pow(SkyHash21(cell + 9.1), 2.6);
                float rad = radius * (0.55 + 0.85 * mag);
                float core = 1.0 - smoothstep(rad * 0.35, rad, r);
                // мягкое свечение вокруг ярких звёзд
                float glow = exp(-r * r / max(1e-5, rad * rad * 3.2)) * 0.35 * mag;
                // мерцание: у слабых звёзд сильнее (как в атмосфере)
                float tw = 0.72 + 0.28 * sin(_Time.y * (1.7 + 4.3 * SkyHash11(cell.x * 3.1 + cell.y)) + h * 6.2831);
                tw = lerp(1.0, tw, 1.0 - mag * 0.6);
                // цветовая температура: голубые, белые, жёлтые
                float temp = SkyHash21(cell + 21.3);
                float3 tint = temp < 0.5
                    ? lerp(float3(0.72, 0.82, 1.0), float3(1.0, 1.0, 1.0), temp * 2.0)
                    : lerp(float3(1.0, 1.0, 1.0), float3(1.0, 0.86, 0.68), (temp - 0.5) * 2.0);
                return tint * (core + glow) * amp * (0.30 + 0.70 * mag) * tw;
            }

            float3 SkyStars(float3 d, float night)
            {
                if (night < 0.01) return 0;

                float3 a = abs(d);
                float2 uv;
                float face;
                if (a.y >= a.x && a.y >= a.z)      { uv = d.xz / max(a.y, 1e-3); face = d.y > 0 ? 0.0 : 1.0; }
                else if (a.x >= a.z)               { uv = d.zy / max(a.x, 1e-3); face = d.x > 0 ? 2.0 : 3.0; }
                else                               { uv = d.xy / max(a.z, 1e-3); face = d.z > 0 ? 4.0 : 5.0; }

                // три слоя: яркие редкие, средние, мелкая пыль.
                // keep растёт с плотностью, но у пыли доля ниже — иначе небо «шумит».
                float dens = 0.35 + 1.30 * _StarDensity;
                float3 col = 0;
                col += SkyStarLayer(uv, face, night, 24.0, 0.030 * dens, 0.075, 1.00);
                col += SkyStarLayer(uv, face, night, 52.0, 0.055 * dens, 0.045, 0.55);
                col += SkyStarLayer(uv, face, night, 110.0, 0.090 * dens, 0.024, 0.26);
                return col * night * _StarBrightness;
            }

            // Млечный Путь: полоса по большому кругу + шум из облачной текстуры.
            // Отдельная функция, чтобы не тратить выборки текстуры без нужды.
            float3 SkyMilkyWay(float3 d, float night, float3 noiseUV)
            {
                if (night < 0.01) return 0;
                float3 axis = normalize(float3(0.31, 0.52, -0.79));
                float band = exp(-pow(dot(d, axis) / 0.30, 2.0));
                float n = SAMPLE_TEXTURE2D(_CloudTex, sampler_CloudTex, noiseUV.xz * 0.42 + 0.31).r;
                float n2 = SAMPLE_TEXTURE2D(_CloudTex, sampler_CloudTex, noiseUV.xy * 1.13 + 0.67).r;
                float milky = band * saturate(n * 1.15 + n2 * 0.35 - 0.42);
                return float3(0.62, 0.68, 0.86) * milky * 0.30 * night * _MilkyWay;
            }

            // --------------------------------------------------------- солнце
            // Диск с потемнением к краю + две Mie-экспоненты.
            // Всё умножается на (1 - night): ночью солнца нет.
            float3 SkySun(float3 d, float3 sun, float night, half3 haloCol)
            {
                float mu = saturate(dot(d, sun));
                float day = saturate(1.0 - night);
                if (day < 0.001) return 0;

                float ang = acos(clamp(mu, -1.0, 1.0));   // угол между лучом и солнцем, рад
                // диск: радиус 0.0052 рад ≈ 0.30° (видимый радиус Солнца 0.27°)
                float disk = 1.0 - smoothstep(0.0044, 0.0056, ang);
                float limb = 1.0 - 0.42 * pow(mu, 2.0);    // потемнение к краю
                // ореол: широкая дымка + узкое ядро
                float glowWide = exp(-ang * 6.5) * 0.28;
                float glowNear = exp(-ang * 46.0) * 0.55;
                float3 sunCol = float3(1.0, 0.96, 0.88);
                float3 col = sunCol * (disk * limb * 5.5 + glowWide + glowNear) * day * _SunStrength;
                // тёплая Mie-дымка в стороне солнца — цвет берём у горизонта
                col += haloCol * pow(mu, 3.0) * 0.30 * day;
                return col;
            }

            // ---------------------------------------------------------- луна
            float3 SkyMoon(float3 d, float night)
            {
                if (night < 0.01) return 0;
                // луна всегда напротив солнца: ночью солнце под горизонтом,
                // значит луна над ним. Не хардкод направления, а связь со светилом.
                float3 moonDir = normalize(-_SunDir.xyz + float3(0.0, 0.0001, 0.0));
                float ang = acos(clamp(dot(d, moonDir), -1.0, 1.0));
                float r = 0.0135;                      // чуть крупнее настоящей — так виднее
                float disk = 1.0 - smoothstep(r * 0.92, r, ang);
                if (disk <= 0.0 && ang > 0.35) return 0;
                // кратеры: шум облачной текстуры в локальных координатах диска
                float2 muv = normalize(d - moonDir * dot(d, moonDir)).xz * 26.0;
                float craters = SAMPLE_TEXTURE2D(_CloudTex, sampler_CloudTex, muv + 0.17).r;
                float3 moonCol = lerp(float3(0.86, 0.88, 0.92), float3(0.62, 0.64, 0.70), craters * 0.55);
                float glow = exp(-ang * 34.0) * 0.16 + exp(-ang * 9.0) * 0.05;
                return (moonCol * disk * 1.15 + float3(0.55, 0.62, 0.85) * glow) * night;
            }

            // ------------------------------------------------- облака
            // out-параметр в HLSL: возвращаем цвет, наружу — маску.
            half3 SkyClouds(float3 d, float h, float3 sun, float3 skyCol, out half mask)
            {
                mask = 0;
                // проецируем купол на плоскость: у горизонта облака сходятся в
                // перспективе, а не растягиваются в полосы
                float2 cuv = d.xz / max(0.10, d.y + 0.28);
                cuv = cuv * _CloudScale * 6.0 + _CloudOffset.xy;

                float c1 = SAMPLE_TEXTURE2D(_CloudTex, sampler_CloudTex, cuv).r;
                float c2 = SAMPLE_TEXTURE2D(_CloudTex, sampler_CloudTex, cuv * 1.7 + _CloudOffset.xy * 1.35).r;
                // мелкая деталь: ею «разъедаем» порог, чтобы край был рваным
                float c3 = SAMPLE_TEXTURE2D(_CloudTex, sampler_CloudTex, cuv * 4.3 - _CloudOffset.xy * 0.62).r;

                float base = saturate(c1 * 0.64 + c2 * 0.44);
                float cover = saturate(_CloudCoverage);
                float thr = lerp(0.66, 0.03, cover);
                // эрозия края деталью: при большом покрытии край и так сплошной
                float eroded = base + (c3 - 0.5) * 0.22 * (1.0 - cover * 0.6);
                mask = smoothstep(thr, thr + 0.24, eroded);
                mask *= smoothstep(0.0, 0.13, h);            // у горизонта облаков нет
                if (mask <= 0.001) return 0;

                // толщина: сколько «запаса» над порогом — от неё зависит тень
                float thick = saturate((eroded - thr) / max(0.16, 1.0 - thr));
                // косинус между взглядом и солнцем: облако со стороны солнца светлее
                float mu = saturate(dot(d, sun));
                float sunH = saturate(sun.y);

                half3 lit = _CloudLit.rgb;
                half3 shade = lerp(_CloudShade.rgb, _CloudLit.rgb * 0.30, thick * 0.55);
                // плотное тело почти не пропускает свет, тонкие края светятся
                float litF = saturate((1.0 - thick * 0.75) * (0.55 + 0.45 * sunH) + mu * 0.30);
                half3 col = lerp(shade, lit, litF);
                // серебристая кайма: тонкий край против солнца
                float silver = pow(mu, 8.0) * (1.0 - thick) * (0.45 + 0.55 * (1.0 - sunH));
                col += lit * silver * 0.55;
                // воздушная перспектива: дальние облака уходят в цвет горизонта
                float far = pow(1.0 - h, 3.0);
                col = lerp(col, skyCol * 1.06 + lit * 0.10, far * 0.55 * _SkyHaze);
                return col;
            }

            // -------------------------------------------------- дизеринг
            float SkyDither(float2 p)
            {
                float2 q = floor(p);
                return frac(52.9829189 * frac(dot(q, float2(0.06711056, 0.00583715))));
            }

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = TransformObjectToHClip(v.vertex.xyz);
                o.uv = v.uv;
                o.dir = v.vertex.xyz;
                return o;
            }

            half4 frag (v2f i) : SV_Target
            {
                float3 d = normalize(i.dir);
                float h = saturate(d.y);
                float3 sun = normalize(_SunDir.xyz + float3(0.0001, 0.0001, 0.0001));
                float night = saturate(_Night);
                float day = 1.0 - night;
                float mu = saturate(dot(d, sun));

                // ------------------------------------------- градиент неба
                // два цвета + угол к солнцу: у солнца светлее, в противостоянии глубже
                float grad = pow(h, 0.42);
                half3 sky = lerp(_SkyHorizon.rgb, _SkyZenith.rgb, grad);
                // «утолщение» воздуха у горизонта: к горизонту небо бледнее
                float haze = pow(1.0 - h, 5.0) * _SkyHaze;
                sky = lerp(sky, _SkyHorizon.rgb * 1.04, saturate(haze * 0.55));
                // рассеяние вокруг солнца (Рэлей): добавляет тепла и объёма
                half3 haloCol = lerp(_SkyHorizon.rgb, half3(1.0, 0.97, 0.92), 0.55);
                sky += haloCol * pow(mu, 2.2) * 0.16 * day * _SkyHaze;
                // ночь: небо остаётся тёмным, но не «пластиковым» — лёгкий градиент
                sky = lerp(sky, sky * 0.55, night * 0.5);

                // ------------------------- звёзды и Млечный Путь (за облаками)
                half3 space = 0;
                space += SkyStars(d, night);
                space += SkyMilkyWay(d, night, d);
                space += SkyMoon(d, night);

                half3 full = sky + space;

                // -------------------------------------------- облака поверх
                half cmask;
                half3 cloudCol = SkyClouds(d, h, sun, sky, cmask);
                full = lerp(full, cloudCol, cmask * 0.96);

                // солнце поверх облаков, но облако его прикрывает
                full += SkySun(d, sun, night, haloCol) * (1.0 - cmask * 0.88);

                // падающая звезда: раз в 37 с, живёт около секунды
                if (night > 0.5)
                {
                    float phase = fmod(_Time.y, 37.0);
                    float2 suv = float2(atan2(d.z, d.x) * 0.15915494 + 0.5,
                                        asin(clamp(d.y, -1.0, 1.0)) * 0.31830989 + 0.5);
                    float2 meteor = suv - float2(0.31 + phase * 0.12, 0.77 - phase * 0.07);
                    float trail = exp(-abs(meteor.y + meteor.x * 0.6) * 1500.0)
                                * smoothstep(-0.10, 0.0, meteor.x)
                                * (1.0 - smoothstep(0.0, 0.012, meteor.x))
                                * (1.0 - smoothstep(0.65, 1.1, phase));
                    full += trail * 0.8 * night;
                }

                // ---------------------------------------- финал: дизеринг
                // на ночном небе без него видны полосы квантования
                float dith = (SkyDither(i.pos.xy) - 0.5) * (1.6 / 255.0);
                full = max(full + dith, 0.0);
                return half4(full, 1);
            }
            ENDHLSL
        }
    }

    // ---------------- Built-in RP ----------------
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background"
               "PreviewType"="Skybox" "IgnoreProjector"="True" }
        Cull Front
        ZWrite Off
        ZTest Always

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            fixed4 _SkyZenith;
            fixed4 _SkyHorizon;
            fixed4 _CloudLit;
            fixed4 _CloudShade;
            float4 _CloudOffset;
            float _CloudCoverage;
            float _CloudScale;
            float _Night;
            float4 _SunDir;
            float _SkyHaze;
            float _SunStrength;
            float _StarBrightness;
            float _StarDensity;
            float _MilkyWay;
            sampler2D _CloudTex;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 dir : TEXCOORD1;
            };

            float SkyHash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float SkyHash11(float x)
            {
                return frac(sin(x * 127.1 + 3.17) * 43758.5453);
            }

            float3 SkyStarLayer(float2 uv, float face, float night,
                                float scale, float keep, float radius, float amp)
            {
                float2 g = (uv * 0.5 + 0.5) * scale + face * 37.31;
                float2 cell = floor(g);
                float h = SkyHash21(cell);
                if (h <= keep) return 0;
                float2 jitter = float2(SkyHash21(cell + 1.7), SkyHash21(cell + 5.3));
                float2 local = frac(g) - jitter;
                float r = length(local);
                float mag = pow(SkyHash21(cell + 9.1), 2.6);
                float rad = radius * (0.55 + 0.85 * mag);
                float core = 1.0 - smoothstep(rad * 0.35, rad, r);
                float glow = exp(-r * r / max(1e-5, rad * rad * 3.2)) * 0.35 * mag;
                float tw = 0.72 + 0.28 * sin(_Time.y * (1.7 + 4.3 * SkyHash11(cell.x * 3.1 + cell.y)) + h * 6.2831);
                tw = lerp(1.0, tw, 1.0 - mag * 0.6);
                float temp = SkyHash21(cell + 21.3);
                float3 tint = temp < 0.5
                    ? lerp(float3(0.72, 0.82, 1.0), float3(1.0, 1.0, 1.0), temp * 2.0)
                    : lerp(float3(1.0, 1.0, 1.0), float3(1.0, 0.86, 0.68), (temp - 0.5) * 2.0);
                return tint * (core + glow) * amp * (0.30 + 0.70 * mag) * tw;
            }

            float3 SkyStars(float3 d, float night)
            {
                if (night < 0.01) return 0;

                float3 a = abs(d);
                float2 uv;
                float face;
                if (a.y >= a.x && a.y >= a.z)      { uv = d.xz / max(a.y, 1e-3); face = d.y > 0 ? 0.0 : 1.0; }
                else if (a.x >= a.z)               { uv = d.zy / max(a.x, 1e-3); face = d.x > 0 ? 2.0 : 3.0; }
                else                               { uv = d.xy / max(a.z, 1e-3); face = d.z > 0 ? 4.0 : 5.0; }

                float dens = 0.35 + 1.30 * _StarDensity;
                float3 col = 0;
                col += SkyStarLayer(uv, face, night, 24.0, 0.030 * dens, 0.075, 1.00);
                col += SkyStarLayer(uv, face, night, 52.0, 0.055 * dens, 0.045, 0.55);
                col += SkyStarLayer(uv, face, night, 110.0, 0.090 * dens, 0.024, 0.26);
                return col * night * _StarBrightness;
            }

            float3 SkyMilkyWay(float3 d, float night, float3 noiseUV)
            {
                if (night < 0.01) return 0;
                float3 axis = normalize(float3(0.31, 0.52, -0.79));
                float band = exp(-pow(dot(d, axis) / 0.30, 2.0));
                float n = tex2D(_CloudTex, noiseUV.xz * 0.42 + 0.31).r;
                float n2 = tex2D(_CloudTex, noiseUV.xy * 1.13 + 0.67).r;
                float milky = band * saturate(n * 1.15 + n2 * 0.35 - 0.42);
                return float3(0.62, 0.68, 0.86) * milky * 0.30 * night * _MilkyWay;
            }

            float3 SkySun(float3 d, float3 sun, float night, fixed3 haloCol)
            {
                float mu = saturate(dot(d, sun));
                float day = saturate(1.0 - night);
                if (day < 0.001) return 0;

                float ang = acos(clamp(mu, -1.0, 1.0));
                float disk = 1.0 - smoothstep(0.0044, 0.0056, ang);
                float limb = 1.0 - 0.42 * pow(mu, 2.0);
                float glowWide = exp(-ang * 6.5) * 0.28;
                float glowNear = exp(-ang * 46.0) * 0.55;
                float3 sunCol = float3(1.0, 0.96, 0.88);
                float3 col = sunCol * (disk * limb * 5.5 + glowWide + glowNear) * day * _SunStrength;
                col += haloCol * pow(mu, 3.0) * 0.30 * day;
                return col;
            }

            float3 SkyMoon(float3 d, float night)
            {
                if (night < 0.01) return 0;
                // луна всегда напротив солнца: ночью солнце под горизонтом,
                // значит луна над ним. Не хардкод направления, а связь со светилом.
                float3 moonDir = normalize(-_SunDir.xyz + float3(0.0, 0.0001, 0.0));
                float ang = acos(clamp(dot(d, moonDir), -1.0, 1.0));
                float r = 0.0135;
                float disk = 1.0 - smoothstep(r * 0.92, r, ang);
                if (disk <= 0.0 && ang > 0.35) return 0;
                float2 muv = normalize(d - moonDir * dot(d, moonDir)).xz * 26.0;
                float craters = tex2D(_CloudTex, muv + 0.17).r;
                float3 moonCol = lerp(float3(0.86, 0.88, 0.92), float3(0.62, 0.64, 0.70), craters * 0.55);
                float glow = exp(-ang * 34.0) * 0.16 + exp(-ang * 9.0) * 0.05;
                return (moonCol * disk * 1.15 + float3(0.55, 0.62, 0.85) * glow) * night;
            }

            fixed3 SkyClouds(float3 d, float h, float3 sun, fixed3 skyCol, out fixed mask)
            {
                mask = 0;
                float2 cuv = d.xz / max(0.10, d.y + 0.28);
                cuv = cuv * _CloudScale * 6.0 + _CloudOffset.xy;

                float c1 = tex2D(_CloudTex, cuv).r;
                float c2 = tex2D(_CloudTex, cuv * 1.7 + _CloudOffset.xy * 1.35).r;
                float c3 = tex2D(_CloudTex, cuv * 4.3 - _CloudOffset.xy * 0.62).r;

                float base = saturate(c1 * 0.64 + c2 * 0.44);
                float cover = saturate(_CloudCoverage);
                float thr = lerp(0.66, 0.03, cover);
                float eroded = base + (c3 - 0.5) * 0.22 * (1.0 - cover * 0.6);
                mask = smoothstep(thr, thr + 0.24, eroded);
                mask *= smoothstep(0.0, 0.13, h);
                if (mask <= 0.001) return 0;

                float thick = saturate((eroded - thr) / max(0.16, 1.0 - thr));
                float mu = saturate(dot(d, sun));
                float sunH = saturate(sun.y);

                fixed3 lit = _CloudLit.rgb;
                fixed3 shade = lerp(_CloudShade.rgb, _CloudLit.rgb * 0.30, thick * 0.55);
                float litF = saturate((1.0 - thick * 0.75) * (0.55 + 0.45 * sunH) + mu * 0.30);
                fixed3 col = lerp(shade, lit, litF);
                float silver = pow(mu, 8.0) * (1.0 - thick) * (0.45 + 0.55 * (1.0 - sunH));
                col += lit * silver * 0.55;
                float far = pow(1.0 - h, 3.0);
                col = lerp(col, skyCol * 1.06 + lit * 0.10, far * 0.55 * _SkyHaze);
                return col;
            }

            float SkyDither(float2 p)
            {
                float2 q = floor(p);
                return frac(52.9829189 * frac(dot(q, float2(0.06711056, 0.00583715))));
            }

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.dir = v.vertex.xyz;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float3 d = normalize(i.dir);
                float h = saturate(d.y);
                float3 sun = normalize(_SunDir.xyz + float3(0.0001, 0.0001, 0.0001));
                float night = saturate(_Night);
                float day = 1.0 - night;
                float mu = saturate(dot(d, sun));

                float grad = pow(h, 0.42);
                fixed3 sky = lerp(_SkyHorizon.rgb, _SkyZenith.rgb, grad);
                float haze = pow(1.0 - h, 5.0) * _SkyHaze;
                sky = lerp(sky, _SkyHorizon.rgb * 1.04, saturate(haze * 0.55));
                fixed3 haloCol = lerp(_SkyHorizon.rgb, fixed3(1.0, 0.97, 0.92), 0.55);
                sky += haloCol * pow(mu, 2.2) * 0.16 * day * _SkyHaze;
                sky = lerp(sky, sky * 0.55, night * 0.5);

                fixed3 space = 0;
                space += SkyStars(d, night);
                space += SkyMilkyWay(d, night, d);
                space += SkyMoon(d, night);

                fixed3 full = sky + space;

                fixed cmask;
                fixed3 cloudCol = SkyClouds(d, h, sun, sky, cmask);
                full = lerp(full, cloudCol, cmask * 0.96);

                full += SkySun(d, sun, night, haloCol) * (1.0 - cmask * 0.88);

                if (night > 0.5)
                {
                    float phase = fmod(_Time.y, 37.0);
                    float2 suv = float2(atan2(d.z, d.x) * 0.15915494 + 0.5,
                                        asin(clamp(d.y, -1.0, 1.0)) * 0.31830989 + 0.5);
                    float2 meteor = suv - float2(0.31 + phase * 0.12, 0.77 - phase * 0.07);
                    float trail = exp(-abs(meteor.y + meteor.x * 0.6) * 1500.0)
                                * smoothstep(-0.10, 0.0, meteor.x)
                                * (1.0 - smoothstep(0.0, 0.012, meteor.x))
                                * (1.0 - smoothstep(0.65, 1.1, phase));
                    full += trail * 0.8 * night;
                }

                float dith = (SkyDither(i.pos.xy) - 0.5) * (1.6 / 255.0);
                full = max(full + dith, 0.0);
                return fixed4(full, 1);
            }
            ENDCG
        }
    }

    Fallback Off
}
