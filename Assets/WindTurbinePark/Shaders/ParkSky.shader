// Небо с облаками. Купол-меш + процедурная текстура облаков, которая
// «прокручивается» снаружи (ParkSky.cs передаёт смещение и цвета).
//
// Один файл на URP и Built-in. Никаких Cubemap и Skybox-материалов —
// значит работает «из коробки» в любом пайплайне проекта.
Shader "WindTurbinePark/Sky"
{
    Properties
    {
        _SkyZenith ("Zenith", Color) = (0.20, 0.42, 0.78, 1)
        _SkyHorizon ("Horizon", Color) = (0.68, 0.79, 0.90, 1)
        _CloudLit ("Cloud lit", Color) = (0.97, 0.97, 0.99, 1)
        _CloudShade ("Cloud shade", Color) = (0.62, 0.66, 0.74, 1)
        _CloudCoverage ("Coverage", Range(0,1)) = 0.45
        _CloudScale ("Cloud scale", Range(0.02,0.5)) = 0.075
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
                // высота: 0 у горизонта, 1 в зените
                float3 d = normalize(i.dir);
                float h = saturate(d.y);

                // базовый градиент неба
                half3 sky = lerp(_SkyHorizon.rgb, _SkyZenith.rgb, pow(h, 0.55));

                // облака: проецируем купол на плоскость, чтобы у горизонта
                // они сходились в перспективе (а не «растягивались»)
                float2 cuv = d.xz / max(0.08, d.y + 0.30);
                cuv = cuv * _CloudScale * 6.0 + _CloudOffset.xy;

                // два слоя с разной скоростью — объём
                float c1 = SAMPLE_TEXTURE2D(_CloudTex, sampler_CloudTex, cuv).r;
                float c2 = SAMPLE_TEXTURE2D(_CloudTex, sampler_CloudTex,
                                            cuv * 1.7 + _CloudOffset.xy * 1.35).r;
                float clouds = saturate(c1 * 0.70 + c2 * 0.50);

                // порог по «покрытию»: 0 — редкие клочья, 1 — сплошная пелена
                float thr = lerp(0.62, 0.06, _CloudCoverage);
                float mask = smoothstep(thr, thr + 0.30, clouds);
                // у горизонта облака бледнее (воздушная перспектива)
                mask *= smoothstep(0.0, 0.16, h);

                half3 cloudCol = lerp(_CloudShade.rgb, _CloudLit.rgb, saturate(clouds * 1.4));
                half3 col = lerp(sky, cloudCol, mask * 0.95);

                return half4(col, 1);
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
                fixed3 sky = lerp(_SkyHorizon.rgb, _SkyZenith.rgb, pow(h, 0.55));

                float2 cuv = d.xz / max(0.08, d.y + 0.30);
                cuv = cuv * _CloudScale * 6.0 + _CloudOffset.xy;

                float c1 = tex2D(_CloudTex, cuv).r;
                float c2 = tex2D(_CloudTex, cuv * 1.7 + _CloudOffset.xy * 1.35).r;
                float clouds = saturate(c1 * 0.70 + c2 * 0.50);

                float thr = lerp(0.62, 0.06, _CloudCoverage);
                float mask = smoothstep(thr, thr + 0.30, clouds);
                mask *= smoothstep(0.0, 0.16, h);

                fixed3 cloudCol = lerp(_CloudShade.rgb, _CloudLit.rgb, saturate(clouds * 1.4));
                fixed3 col = lerp(sky, cloudCol, mask * 0.95);
                return fixed4(col, 1);
            }
            ENDCG
        }
    }

    Fallback Off
}
