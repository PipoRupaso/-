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
        _Blur ("Размытие по краям", Range(0,1)) = 1.0
        _Grain ("Зерно", Range(0,1)) = 0.55
        _Aberration ("Сдвиг каналов", Range(0,0.02)) = 0.0028
        _Scanline ("Полосы развёртки", Range(0,1)) = 0.12
        _Desat ("Выцветание", Range(0,1)) = 0.14
        // мощный блум: всё светлее порога «пересвечивается» и светится
        _Bloom ("Сила блума", Range(0,6)) = 2.4
        _BloomThreshold ("Порог блума", Range(0,1.5)) = 0.62
        _Tiling ("Растянуть текстуру по экрану (1 — да)", Float) = 1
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

            fixed4 frag (v2f i) : SV_Target
            {
                float2 uv = i.uv;
                float2 c = uv - 0.5;
                float r = length(c) * 1.4142;    // 0 в центре, 1 в углу

                // --- «мыло» по краям: 8 выборок по кругу, радиус растёт к краю.
                // Было 4 выборки: на максимуме картинка по краям не мылилась,
                // а просто двоилась.
                float blurAmt = smoothstep(0.22, 1.0, r) * _Blur;
                float2 d = _MainTex_TexelSize.xy * (1.0 + 7.0 * blurAmt);
                fixed4 col = tex2D(_MainTex, uv);
                if (blurAmt > 0.001)
                {
                    fixed4 b = tex2D(_MainTex, uv + float2( d.x,  0.0)) * 0.125
                             + tex2D(_MainTex, uv + float2(-d.x,  0.0)) * 0.125
                             + tex2D(_MainTex, uv + float2( 0.0,  d.y)) * 0.125
                             + tex2D(_MainTex, uv + float2( 0.0, -d.y)) * 0.125
                             + tex2D(_MainTex, uv + float2( d.x,  d.y) * 0.7071) * 0.125
                             + tex2D(_MainTex, uv + float2(-d.x,  d.y) * 0.7071) * 0.125
                             + tex2D(_MainTex, uv + float2( d.x, -d.y) * 0.7071) * 0.125
                             + tex2D(_MainTex, uv + float2(-d.x, -d.y) * 0.7071) * 0.125;
                    col = lerp(col, b, blurAmt);
                }

                // --- БЛУМ: два кольца выборок, ярче порога — светится и
                // пересвечивается в белый. Кольца разного радиуса дают мягкий
                // ореол, а не «мыло» из одного пятна.
                if (_Bloom > 0.001)
                {
                    float2 px = _MainTex_TexelSize.xy;
                    float3 bloom = 0;
                    [unroll]
                    for (int i = 0; i < 8; i++)
                    {
                        float a = (float)i * 0.7853982;          // 45°
                        float2 dir = float2(cos(a), sin(a));
                        float3 s1 = tex2D(_MainTex, uv + dir * px *  5.0).rgb;
                        float3 s2 = tex2D(_MainTex, uv + dir * px * 18.0).rgb;
                        // непересвеченное почти не даёт вклада — светятся
                        // только солнце, блики и светлые вершины травы
                        bloom += saturate(s1 - _BloomThreshold) * 0.75;
                        bloom += saturate(s2 - _BloomThreshold) * 0.55;
                    }
                    bloom *= (1.0 / 8.0) * _Bloom;
                    col.rgb += bloom;
                    // мягкое «выбивание в белый»: то, что уже ярко, уходит
                    // за единицу и остаётся белым вместо серого
                    col.rgb = 1.0 - exp(-col.rgb * (1.0 + 0.5 * saturate(_Bloom)));
                }

                // --- сдвиг каналов (как у старой ЭЛТ)
                float ab = _Aberration * r;
                col.r = lerp(col.r, tex2D(_MainTex, uv + c * ab).r, 0.75);
                col.b = lerp(col.b, tex2D(_MainTex, uv - c * ab).b, 0.75);

                // --- выцветание: к тёплой палитре
                float lum = dot(col.rgb, float3(0.299, 0.587, 0.114));
                col.rgb = lerp(col.rgb, lum * float3(1.05, 1.0, 0.92), _Desat);

                // --- полосы развёртки и зерно
                float scan = 1.0 - _Scanline * 0.5
                           * (0.5 + 0.5 * sin(uv.y * _ScreenParams.y * 1.6));
                col.rgb *= scan;
                float n = hash(uv * _ScreenParams.xy + _Time.y * 57.0) - 0.5;
                col.rgb += n * _Grain;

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
