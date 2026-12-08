// След юза (лента TrailRenderer). Тёмный, полупрозрачный, мягкие края по ширине ленты.
//
// ПОЧЕМУ СВОЙ ШЕЙДЕР, А НЕ ГОТОВЫЙ ИЗ ПРОЕКТА:
// раньше след рисовался материалом WindTurbinePark/RetroPS1. У него _MainTex по
// умолчанию белая, а текстуру ленте никто не назначал, плюс он писал в глубину.
// В итоге под машиной появлялся ярко-розовый прямоугольник вместо тёмного следа.
// Плюс RetroPS1 — шейдер модели (свет, тени, ZWrite), а следу нужен простой
// прозрачный unlit: цвет из вершин, альфа по краям, без записи в глубину.
// Лежит в Resources — значит Shader.Find в собранной игре его не «съест» стриппинг.
Shader "WindTurbinePark/SkidMark"
{
    Properties
    {
        _Color ("Цвет следа", Color) = (0.04, 0.04, 0.04, 0.75)
        _Edge ("Мягкость краёв", Range(0.01, 0.5)) = 0.22
    }

    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent-100" "IgnoreProjector"="True" "RenderPipeline"="UniversalPipeline" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        ZTest LEqual
        Cull Off

        Pass
        {
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            float4 _Color;
            float _Edge;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = TransformObjectToHClip(v.vertex.xyz);
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                // u — поперёк ленты: гасим к обоим краям, чтобы не было «пилы»
                float u = saturate(i.uv.x);
                float edge = smoothstep(0.0, _Edge, u) * smoothstep(1.0, 1.0 - _Edge, u);
                half4 c = _Color * i.color;
                c.a *= edge;
                if (c.a < 0.004) discard;
                return c;
            }
            ENDHLSL
        }
    }

    // ---------------- Built-in RP ----------------
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent-100" "IgnoreProjector"="True" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        ZTest LEqual
        Cull Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            fixed4 _Color;
            float _Edge;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float u = saturate(i.uv.x);
                float edge = smoothstep(0.0, _Edge, u) * smoothstep(1.0, 1.0 - _Edge, u);
                fixed4 c = _Color * i.color;
                c.a *= edge;
                if (c.a < 0.004) discard;
                return c;
            }
            ENDCG
        }
    }

    Fallback Off
}
