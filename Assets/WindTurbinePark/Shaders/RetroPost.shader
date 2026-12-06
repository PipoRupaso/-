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
        _Blur ("Размытие по краям", Range(0,1)) = 0.55
        _Grain ("Зерно", Range(0,1)) = 0.09
        _Aberration ("Сдвиг каналов", Range(0,0.01)) = 0.0022
        _Scanline ("Полосы развёртки", Range(0,1)) = 0.10
        _Desat ("Выцветание", Range(0,1)) = 0.14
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

                // --- «мыло» по краям: 4 выборки со сдвигом, вес растёт к краю
                float blurAmt = smoothstep(0.35, 1.0, r) * _Blur;
                float2 d = _MainTex_TexelSize.xy * (1.0 + 2.5 * blurAmt);
                fixed4 col = tex2D(_MainTex, uv);
                if (blurAmt > 0.001)
                {
                    fixed4 b = tex2D(_MainTex, uv + float2( d.x,  d.y)) * 0.25
                             + tex2D(_MainTex, uv + float2(-d.x,  d.y)) * 0.25
                             + tex2D(_MainTex, uv + float2( d.x, -d.y)) * 0.25
                             + tex2D(_MainTex, uv + float2(-d.x, -d.y)) * 0.25;
                    col = lerp(col, b, blurAmt);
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
