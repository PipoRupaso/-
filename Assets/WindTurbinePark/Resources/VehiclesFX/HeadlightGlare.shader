// Мягкий ориентированный на камеру ореол и расходящиеся лучи каждой фары.
// Небольшой локальный quad вместо дорогого полноэкранного фильтра. ZTest скрывает блик за геометрией.
Shader "WindTurbinePark/HeadlightGlare"
{
    Properties { _Strength ("Сила блика", Range(0, 2)) = 0.55 }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Tags { "LightMode"="UniversalForward" }
            Blend One One
            ZWrite Off ZTest LEqual Cull Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            float _Strength;
            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            v2f vert(appdata v) { v2f o; o.pos = TransformObjectToHClip(v.vertex.xyz); o.uv = v.uv; return o; }
            half4 frag(v2f i) : SV_Target
            {
                float2 p = (i.uv - 0.5) * 2.0;
                float r = length(p);
                float halo = exp(-r * 5.0) * 0.75 + exp(-r * r * 32.0) * 0.9;
                float2 q = float2(p.x * 0.866 + p.y * 0.5, -p.x * 0.5 + p.y * 0.866);
                float rays = exp(-abs(p.x) * 42.0 - abs(p.y) * 1.25) * 0.9
                           + exp(-abs(p.y) * 55.0 - abs(p.x) * 1.65) * 0.55
                           + exp(-abs(q.x) * 60.0 - abs(q.y) * 1.8) * 0.45
                           + exp(-abs(q.y) * 65.0 - abs(q.x) * 2.0) * 0.35;
                float edge = saturate((1.0 - r) * 5.0);
                return half4((halo + rays) * _Strength * edge * half3(1.0, 1.0, 1.0), 0);
            }
            ENDHLSL
        }
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" }
        Pass
        {
            Blend One One
            ZWrite Off ZTest LEqual Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            float _Strength;
            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            v2f vert(appdata v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = v.uv; return o; }
            half4 frag(v2f i) : SV_Target
            {
                float2 p = (i.uv - 0.5) * 2.0;
                float r = length(p);
                float halo = exp(-r * 5.0) * 0.75 + exp(-r * r * 32.0) * 0.9;
                float2 q = float2(p.x * 0.866 + p.y * 0.5, -p.x * 0.5 + p.y * 0.866);
                float rays = exp(-abs(p.x) * 42.0 - abs(p.y) * 1.25) * 0.9
                           + exp(-abs(p.y) * 55.0 - abs(p.x) * 1.65) * 0.55
                           + exp(-abs(q.x) * 60.0 - abs(q.y) * 1.8) * 0.45
                           + exp(-abs(q.y) * 65.0 - abs(q.x) * 2.0) * 0.35;
                float edge = saturate((1.0 - r) * 5.0);
                return half4((halo + rays) * _Strength * edge * half3(1.0, 1.0, 1.0), 0);
            }
            ENDCG
        }
    }
    Fallback Off
}
