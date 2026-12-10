// ДАЛЬНИЙ ЛУГ — «ковёр» травы вместо миллионов кустиков.
//
// Зачем. Инстанс-трава (GrassTuft) — отдельные кустики из двух квадов. До
// ~160 м это красиво, но дальше каждый кустик занимает 1–2 пикселя, а стоит
// столько же, сколько ближний: вершины, выборка текстуры, альфа-отсечка.
// Поле за радиусом кустиков оставалось низкой текстурой земли с жёсткой
// границей — отсюда «трава обрывается, дальше лысо».
//
// Что здесь. ПЛИТКА-КОВЁР, которая едет за игроком, а рисуется ОДНИМ вызовом:
// DrawMeshInstancedIndirect с 8192 инстансами, каждый — квад. Вершинный
// шейдер сам раскладывает инстансы по сетке и берёт высоту земли из
// R8-текстуры рельефа. Плитка уложена в ДВЕ полосы:
//   • ближняя  — стороны 256 м, клетка 4 м: аккуратно повторяет рельеф;
//   • дальняя  — стороны 3072 м, клетка 48 м: до горизонта, где детали всё
//     равно не видно.
// В полосе перекрытия (100…128 м) они плавно перетекают друг в друга, поэтому
// стыка между ними нет.
//
// Мягкий переход. Прозрачность считается ТОЛЬКО от расстояния до игрока (без
// высоты: камера висит на 10 м выше, и по 3D-дистанции ковёр снова гас бы в
// упор — эта ошибка уже была у кустиков в v14i). У земли вплотную к игроку
// ковёр прозрачен, с 35…70 м уплотняется, на краю дальней полосы тает в
// тумане. Смешивание — обычное альфа-смешивание, поэтому переход плавный, а
// не «ступенькой» альфа-отсечки.
//
// Почему высоту берём из текстуры, а не из меша земли: у меша рельефа шаг
// 20 м, ковёр на нём повторил бы рельеф грубее, чем он есть, и повис бы над
// буграми. Одна R8-текстура 321×321 (~100 КБ, читается только в вершинном
// шейдере) даёт ту же билинейную высоту, что TerrainField.HeightAt.
//
// Цена. 8192 квада = 4 вершины, то есть 32 768 вершин на кадр вместо
// 85 000 кустиков × 8 вершин = 680 000 плюс 85 000 альфа-отсечек. Это и есть
// «оптимизация дальнего плана»: дальше 160 м геометрия почти не растёт.
Shader "WindTurbinePark/GrassCarpet"
{
    Properties
    {
        _MainTex ("Запечённая плитка луга (8 м)", 2D) = "white" {}
        _Color ("Тон", Color) = (1, 1, 1, 1)
        _Ambient ("Подсветка небом", Range(0, 2)) = 0.55
        _TipGlow ("Просвет на кончиках", Range(0, 2)) = 0.35
        _Bump ("Кочки, м", Range(0, 2)) = 0.22
    }

    // ================= URP =================
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Geometry+20"
               "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        LOD 90
        Cull Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha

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

            TEXTURE2D(_MainTex);       SAMPLER(sampler_MainTex);
            TEXTURE2D(_GrassHeight);   SAMPLER(sampler_GrassHeight);
            half4 _Color;
            float _Ambient;
            float _TipGlow;
            float _Bump;

            // x — центр плитки X, y — центр плитки Z, z — сторона, w — клетка
            float4 _CarpetNear;      // ближняя полоса: 256 м, клетка 4 м
            float4 _CarpetFar;       // дальняя полоса: 3072 м, клетка 48 м
            // x — ближний край появления, y — уплотнение, z — начало таяния,
            // w — конец таяния (всё в метрах от игрока, по горизонтали)
            float4 _CarpetView;
            // рельеф: x — размер карты (м), y — шаг сетки высот, z — сторона
            float4 _CarpetTerrain;

            struct appdata
            {
                float4 vertex : POSITION;   // xz в −0.5…0.5, y = 0
                uint   iid    : SV_InstanceID;
            };

            struct v2f
            {
                float4 pos      : SV_POSITION;
                float2 tileUv   : TEXCOORD0;   // мировые координаты / 8 м
                float  alpha    : TEXCOORD1;
                float  fogCoord : TEXCOORD2;
            };

            float CarpetHash(float2 p)
            {
                return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453);
            }

            // Высота земли: билинейно по R8-текстуре, ровно как HeightAt.
            float CarpetGround(float x, float z)
            {
                float size = max(1.0, _CarpetTerrain.x);
                float step_ = max(0.01, _CarpetTerrain.y);
                float n = size / step_ + 1.0;
                float2 uv = ((float2(x, z) + size * 0.5) / step_ + 0.5) / n;
                return SAMPLE_TEXTURE2D_LOD(_GrassHeight, sampler_GrassHeight, uv, 0).r;
            }

            v2f vert (appdata v)
            {
                v2f o = (v2f)0;
                float idx = (float)v.iid;
                // первая половина инстансов — ближняя полоса, вторая — дальняя
                float nearCount = _CarpetNear.z / _CarpetNear.w;
                nearCount = floor(nearCount + 0.5) * floor(nearCount + 0.5);
                bool nearBand = idx < nearCount;
                float4 band = nearBand ? _CarpetNear : _CarpetFar;
                float local = nearBand ? idx : (idx - nearCount);

                float side = max(1.0, band.z);
                float cell = max(0.5, band.w);
                float perRow = floor(side / cell + 0.5);

                float cx = fmod(local, perRow);
                float cz = floor(local / perRow);

                // угол квада: −0.5…0.5 → 0…1, мир = центр полосы + смещение
                float2 corner01 = v.vertex.xz + 0.5;
                float2 world = float2(band.x - side * 0.5, band.y - side * 0.5)
                             + (float2(cx, cz) + corner01) * cell;

                // Высоту берём В УГЛУ, а не в центре: у квада 4 вершины, и
                // высота в центре дала бы плоскую плитку, висящую над бугром.
                float h = CarpetGround(world.x, world.y);
                // «кочка» считается по ЦЕНТРУ клетки и одна на все 4 угла —
                // иначе квад перекашивается и его углы разъезжаются с соседями
                float2 cellCenter = float2(band.x - side * 0.5, band.y - side * 0.5)
                                  + (float2(cx, cz) + 0.5) * cell;
                float bump = (CarpetHash(floor(cellCenter / cell)) - 0.5) * _Bump;
                // КОВЁР НЕ ВИСИТ НА БУГРАХ: если вершина выше земли в центре
                // клетки, это кочка — гасим высоту почти до земли (её закроет
                // геометрия поля). Поднимать квад нельзя: на выпуклых местах
                // он отрывался бы от рельефа и просвечивал сбоку.
                float hCenter = CarpetGround(cellCenter.x, cellCenter.y);
                float spill = max(0.0, h - hCenter);

                float3 p = float3(world.x, h + bump - spill * 0.85, world.y);
                o.pos = TransformWorldToHClip(p);
                o.tileUv = world * 0.125;                 // плитка 8 м
                o.fogCoord = ComputeFogFactor(o.pos.z);

                // ---- прозрачность по расстоянию до игрока (по горизонтали).
                // Считается в ВЕРШИНЕ: альфа меняется на десятки метров, значит
                // четырёх углов клетки (4–48 м) достаточно, а интерполяция даёт
                // плавность бесплатно.
                float d = length(world - _PlayerPos.xz);
                float a;
                if (nearBand)
                {
                    float rNear = 0.5 * side;
                    // ПЕРЕКРЫТИЕ ПО ПРОЗРАЧНОСТИ, а не по площади (найдено проверкой):
                    // если ближняя полоса гаснет на 128 м, а дальняя набирает силу только к
                    // 1100, то на 100–128 м обе почти прозрачны — «лысая» полоса в поле.
                    // Поэтому дальняя набирает силу уже с 70 м и держит её до края.
                    a = smoothstep(_CarpetView.x, _CarpetView.y, d)
                      * (1.0 - smoothstep(rNear * 0.80, rNear, d));
                }
                else
                {
                    a = smoothstep(_CarpetView.y, _CarpetView.y * 2.2, d)
                      * (1.0 - smoothstep(_CarpetView.z, _CarpetView.w, d));
                }
                o.alpha = a;
                return o;
            }

            half4 frag (v2f i) : SV_Target
            {
                half4 tex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.tileUv) * _Color;

                // свет как у кустиков (наклонная нормаль вверх), иначе ковёр и
                // трава рядом окажутся разного тона
                Light mainLight = GetMainLight();
                float ndl = saturate(dot(float3(0.35, 0.9, 0.35), mainLight.direction)) * 0.65 + 0.35;
                float3 amb = SampleSH(float3(0, 1, 0)) * _Ambient;
                float3 rgb = tex.rgb * (mainLight.color * ndl + amb);
                rgb += tex.rgb * mainLight.color * _TipGlow * 0.25;
                rgb = rgb / (1.0 + rgb * 0.18);
                rgb = MixFog(rgb, i.fogCoord);
                return half4(rgb, i.alpha);
            }
            ENDHLSL
        }
    }

    // ================= Built-in RP =================
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Geometry+20" "IgnoreProjector"="True" }
        LOD 90
        Cull Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            Cull Off
            ZWrite Off

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #pragma multi_compile_fog
            #include "UnityCG.cginc"
            #include "Lighting.cginc"

            sampler2D _MainTex;
            sampler2D _GrassHeight;
            fixed4 _Color;
            float _Ambient;
            float _TipGlow;
            float _Bump;

            float4 _CarpetNear;
            float4 _CarpetFar;
            float4 _CarpetView;
            float4 _CarpetTerrain;

            struct appdata
            {
                float4 vertex : POSITION;
                uint   iid    : SV_InstanceID;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 tileUv : TEXCOORD0;
                float alpha : TEXCOORD1;
                UNITY_FOG_COORDS(2)
            };

            float CarpetHash(float2 p)
            {
                return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453);
            }

            float CarpetGround(float x, float z)
            {
                float size = max(1.0, _CarpetTerrain.x);
                float step_ = max(0.01, _CarpetTerrain.y);
                float n = size / step_ + 1.0;
                float2 uv = ((float2(x, z) + size * 0.5) / step_ + 0.5) / n;
                return tex2Dlod(_GrassHeight, float4(uv, 0, 0)).r;
            }

            v2f vert (appdata v)
            {
                v2f o = (v2f)0;
                float idx = (float)v.iid;
                float nearCount = _CarpetNear.z / _CarpetNear.w;
                nearCount = floor(nearCount + 0.5) * floor(nearCount + 0.5);
                bool nearBand = idx < nearCount;
                float4 band = nearBand ? _CarpetNear : _CarpetFar;
                float local = nearBand ? idx : (idx - nearCount);

                float side = max(1.0, band.z);
                float cell = max(0.5, band.w);
                float perRow = floor(side / cell + 0.5);

                float cx = fmod(local, perRow);
                float cz = floor(local / perRow);

                float2 corner01 = v.vertex.xz + 0.5;
                float2 world = float2(band.x - side * 0.5, band.y - side * 0.5)
                             + (float2(cx, cz) + corner01) * cell;

                // Высоту берём В УГЛУ, а не в центре: у квада 4 вершины, и
                // высота в центре дала бы плоскую плитку, висящую над бугром.
                float h = CarpetGround(world.x, world.y);
                float bump = (CarpetHash(floor(world / cell)) - 0.5) * _Bump;

                float3 p = float3(world.x, h + bump, world.y);
                o.pos = UnityWorldToClipPos(p);
                o.tileUv = world * 0.125;

                float d = length(world - _PlayerPos.xz);
                float a;
                if (nearBand)
                {
                    float rNear = 0.5 * side;
                    // ПЕРЕКРЫТИЕ ПО ПРОЗРАЧНОСТИ, а не по площади (найдено проверкой):
                    // если ближняя полоса гаснет на 128 м, а дальняя набирает силу только к
                    // 1100, то на 100–128 м обе почти прозрачны — «лысая» полоса в поле.
                    // Поэтому дальняя набирает силу уже с 70 м и держит её до края.
                    a = smoothstep(_CarpetView.x, _CarpetView.y, d)
                      * (1.0 - smoothstep(rNear * 0.80, rNear, d));
                }
                else
                {
                    a = smoothstep(_CarpetView.y, _CarpetView.y * 2.2, d)
                      * (1.0 - smoothstep(_CarpetView.z, _CarpetView.w, d));
                }
                o.alpha = a;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 tex = tex2D(_MainTex, i.tileUv) * _Color;

                float ndl = saturate(dot(float3(0.35, 0.9, 0.35), _WorldSpaceLightPos0.xyz)) * 0.65 + 0.35;
                fixed3 rgb = tex.rgb * (_LightColor0.rgb * ndl + ShadeSH9(float4(0, 1, 0, 1)) * _Ambient);
                rgb += tex.rgb * _LightColor0.rgb * _TipGlow * 0.25;
                rgb = rgb / (1.0 + rgb * 0.18);

                fixed4 result = fixed4(rgb, i.alpha);
                UNITY_APPLY_FOG(i.fogCoord, result);
                return result;
            }
            ENDCG
        }
    }

    Fallback Off
}
