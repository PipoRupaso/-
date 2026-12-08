// Ретро-фильтр «как на старом телевизоре»: по краям кадра картинка мылится
// и уходит в тень (виньетка), поверх — мелкое зерно, чуть сдвинутые каналы.
//
// Шейдер используется ДВУМЯ путями:
//   • URP  — RetroPost.cs делает Canvas в режиме Screen Space Overlay и рисует
//            этот шейдер RawImage'ем поверх кадра (OnRenderImage в URP не
//            вызывается вообще, поэтому старый вариант не работал);
//   • Built-in — тот же RetroPost.cs дополнительно реализует OnRenderImage,
//            и шейдер кладётся на камеру через Graphics.Blit.
// Оба пути используют одни и те же свойства, поэтому ползунки общие.
Shader "WindTurbinePark/RetroPost"
{
    Properties
    {
        [PerRendererData] _MainTex ("Кадр", 2D) = "white" {}
        _Vignette ("Виньетка", Range(0,1)) = 0.55
        _Blur ("Мягкое размытие", Range(0,1)) = 0.35
        _Grain ("Зерно", Range(0,1)) = 0.035
        _Aberration ("Сдвиг каналов", Range(0,0.02)) = 0
        _Scanline ("Полосы развёртки", Range(0,1)) = 0
        _Desat ("Выцветание", Range(0,1)) = 0
        // мощный блум: всё светлее порога «пересвечивается» и светится
        _Bloom ("Сила блума", Range(0,8)) = 3.6
        _BloomThreshold ("Порог блума", Range(0,1.5)) = 0.62
        _Tiling ("Растянуть текстуру по экрану (1 — да)", Float) = 1
        // --- «настоящий» PS1: кадр собирается из крупных квадратов ---
        _PixelSize ("Размер пикселя, экранных пикселей", Range(1, 32)) = 4
        _PixelChroma ("Сдвиг каналов по пикселям", Range(0, 1)) = 0.4
        _ColorSteps ("Уровней цвета (2 — грубо, 64 — мягко)", Range(2, 64)) = 28
    }

    SubShader
    {
        Tags { "Queue"="Overlay" "RenderType"="Opaque" }
        Cull Off ZWrite Off ZTest Always
        Blend Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            float _Vignette;
            float _Blur;
            float _Grain;
            float _Aberration;
            float _Scanline;
            float _Desat;
            float _Tiling;
            float _Bloom;
            float _BloomThreshold;
            float4 _MotionBlur;
            float _PixelSize;
            float _PixelChroma;
            float _ColorSteps;
            // Размер кадра в пикселях. Задаётся из C# намеренно: в URP кадр
            // показывается через DrawTexture, и _MainTex_TexelSize там НЕ
            // выставляется (равен 1/1) — именно поэтому «пикселизация» раньше
            // не давала эффекта, а сетка получалась в один пиксель.
            float4 _FrameSize;

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            // дешёвый шум без текстур: две синусоиды разной частоты
            float hash(float2 p)
            {
                return frac(sin(dot(p, float2(12.9898, 78.233))) * 43758.5453);
            }

            // Упорядоченный дизеринг Байера 4x4 — как на PS1: без него
            // квантование цвета даёт ровные «ступени», а с ним — знакомую
            // мелкую клетку.
            float bayer2(float2 a)
            {
                a = floor(a);
                return frac(a.x * 0.5 + a.y * a.y * 0.75);
            }

            // Матрица Байера 4x4 без массивов: так одинаково считается и в
            // D3D, и в GLES/Metal (инициализация массива в шейдере не везде жива).
            float bayer4(float2 a)
            {
                return bayer2(0.5 * a) * 0.25 + bayer2(a);
            }

            fixed4 frag (v2f i) : SV_Target
            {
                // Размер кадра в пикселях — он же задаёт шаг сетки.
                float2 frame = _FrameSize.xy;
                if (frame.x < 2.0 || frame.y < 2.0)
                    frame = float2(1.0 / max(_MainTex_TexelSize.x, 1e-6),
                                   1.0 / max(_MainTex_TexelSize.y, 1e-6));
                // Грубая сетка «пикселей»: 1 шаг = _PixelSize текселя кадра.
                float2 grid = max(float2(1, 1), frame / max(1.0, _PixelSize));
                float2 uv = (floor(i.uv * grid) + 0.5) / grid;
                float2 block = floor(i.uv * grid);          // номер «пикселя»
                float2 c = uv - 0.5;
                float r = length(c) * 1.4142;    // 0 в центре, 1 в углу

                // --- «мыло» по краям: 8 выборок по кругу, радиус растёт к краю.
                // Было 4 выборки: на максимуме картинка по краям не мылилась,
                // а просто двоилась.
                float blurAmt = (0.35 + 0.65 * smoothstep(0.22, 1.0, r)) * _Blur;
                // Радиус размытия — в целых «пикселях» кадра: иначе на грубой
                // сетке 8 выборок попадали внутрь одного квадрата и эффекта не было.
                float2 d = (1.0 / max(frame, 1.0)) * max(1.0, _PixelSize) * (1.0 + 2.0 * blurAmt);
                fixed4 col = tex2D(_MainTex, uv);
                // В самый первый кадр RenderTexture ещё пуст — если показать
                // его как есть, экран моргает чёрным. Пустой кадр фильтром
                // не трогаем.
                if (col.a < 0.001)
                    return fixed4(0, 0, 0, 0);
                // ОПТИМИЗАЦИЯ: было 8 выборок на каждый пиксель кадра, стало 4
                // по диагоналям + центр. На крупной сетке разница не видна
                // (соседние пиксели и так усредняются), а выборок вдвое меньше.
                if (blurAmt > 0.001)
                {
                    fixed4 b = tex2D(_MainTex, uv + float2( d.x,  d.y) * 0.7071) * 0.20
                             + tex2D(_MainTex, uv + float2(-d.x,  d.y) * 0.7071) * 0.20
                             + tex2D(_MainTex, uv + float2( d.x, -d.y) * 0.7071) * 0.20
                             + tex2D(_MainTex, uv + float2(-d.x, -d.y) * 0.7071) * 0.20
                             + col * 0.20;
                    col = lerp(col, b, blurAmt);
                }

                // Однокадровое направленное размытие от перемещения камеры,
                // без истории кадров и без дополнительной полноэкранной текстуры.
                float2 m = _MotionBlur.xy + c * _MotionBlur.z;
                if (dot(m, m) > 0.00000001)
                {
                    fixed4 motion = (tex2D(_MainTex, uv - m) + tex2D(_MainTex, uv + m)) * 0.18
                                  + (tex2D(_MainTex, uv - m * 0.5) + tex2D(_MainTex, uv + m * 0.5)) * 0.22
                                  + col * 0.20;
                    col = motion;
                }

                // --- БЛУМ: два кольца выборок, ярче порога — светится и
                // пересвечивается в белый. Кольца разного радиуса дают мягкий
                // ореол, а не «мыло» из одного пятна.
                if (_Bloom > 0.001)
                {
                    float2 px = (1.0 / max(frame, 1.0)) * max(1.0, _PixelSize);
                    float3 bloom = 0;
                    [unroll]
                    for (int i = 0; i < 4; i++)
                    {
                        float a = (float)i * 1.5707963;          // 90°: вдвое меньше выборок
                        float2 dir = float2(cos(a), sin(a));
                        // три радиуса: плотное ядро + средний ореол + широкий
                        // «дым». Одного радиуса мало — небо почти не светится,
                        // и блум выглядит как локальная кайма.
                        // ОПТИМИЗАЦИЯ: два радиуса вместо трёх (8 выборок на
                        // пиксель вместо 12) — третий, самый широкий, почти не
                        // влиял на вид, зато стоил дороже всех.
                        float3 s1 = tex2D(_MainTex, uv + dir * px *  2.0).rgb;
                        float3 s2 = tex2D(_MainTex, uv + dir * px * 11.0).rgb;
                        // непересвеченное вклада не даёт: светятся только
                        // солнце, блики и светлые вершины травы
                        // МЯГКИЙ порог: saturate(x - thr) отсекал всё, что ниже
                        // порога, резко — при thr 0.55 не светилось даже небо
                        // (0.85 давало вспышку, 0.5 — ничего). Берём плавную
                        // кривую: вклад появляется уже с половины порога.
                        float l1 = dot(s1, float3(0.2126, 0.7152, 0.0722));
                        float l2 = dot(s2, float3(0.2126, 0.7152, 0.0722));
                        // Ореол НЕЙТРАЛЬНО-БЕЛЫЙ: берём только яркость, цвет
                        // сцены не подмешивается — иначе свечение над травой
                        // выглядело зеленоватым.
                        bloom += (smoothstep(_BloomThreshold * 0.55, 1.05, l1) * l1 * 1.00).xxx;
                        bloom += (smoothstep(_BloomThreshold * 0.55, 1.05, l2) * l2 * 0.75).xxx;
                    }
                    // те же веса, четыре направления
                    bloom *= (1.0 / (4.0 * 1.75)) * _Bloom * 1.35;
                    col.rgb += bloom;
                    // Тональная кривая с сохранением пересвета.
                    // Раньше здесь стояло 1 - exp(-x), и блум был незаметен:
                    // добавка (например, 2.5 к небу) сжималась обратно в 0.92
                    // — то есть «пересвет» гасился собственной кривой.
                    // Теперь сжимаются только ТЁМНЫЕ (ничего не теряется), а
                    // всё выше 1 просто остаётся белым: это и есть пересвет.
                    float3 hot = max(col.rgb - 1.0, 0.0);
                    col.rgb = min(col.rgb, 1.0) + hot * 0.22;
                }

                // --- сдвиг каналов (как у старой ЭЛТ).
                // Смещение считается в ЦЕЛЫХ пикселях кадра: красный и синий
                // уезжают на соседние квадраты, а не на доли экранного пикселя
                // (иначе на грубой сетке сдвиг был не виден вообще).
                float2 blockUV = (1.0 / max(frame, 1.0)) * max(1.0, _PixelSize);
                float ab = _Aberration * r * 60.0 + _PixelChroma * (0.5 + r);
                if (ab > 0.001)
                {
                    float2 o = round(c * ab) * blockUV;
                    col.r = lerp(col.r, tex2D(_MainTex, uv + o).r, 0.8);
                    col.b = lerp(col.b, tex2D(_MainTex, uv - o).b, 0.8);
                }

                // --- выцветание: к тёплой палитре
                float lum = dot(col.rgb, float3(0.299, 0.587, 0.114));
                col.rgb = lerp(col.rgb, lum.xxx, _Desat);

                // --- квантование цвета с дизерингом: палитра PS1
                if (_ColorSteps > 2.5)
                {
                    float levels = _ColorSteps;
                    float dith = (bayer4(block) - 0.5) / levels;
                    col.rgb = floor((col.rgb + dith) * levels + 0.5) / levels;
                }

                // --- полосы развёртки и зерно
                float scan = 1.0 - _Scanline * 0.5
                           * (0.5 + 0.5 * sin(uv.y * frame.y * 1.6));
                col.rgb *= scan;
                // Зерно тоже в «пикселях» кадра: на грубой сетке шум должен
                // быть крупным, а не рябью внутри каждого квадрата.
                float n = hash(block + _Time.y * 57.0) - 0.5;
                // +0.25 дизеринга: иначе квантование «съедает» зерно целиком
                col.rgb += n * (_Grain + _PixelChroma * 0.25);

                // --- виньетка
                float vig = 1.0 - _Vignette * smoothstep(0.25, 1.05, r);
                col.rgb *= vig;

                return col;
            }
            ENDCG
        }
    }
    Fallback Off
}
