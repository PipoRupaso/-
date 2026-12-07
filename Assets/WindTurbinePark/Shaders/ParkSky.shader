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
        _Night ("Night", Range(0,1)) = 0
        _CloudCoverage ("Coverage", Range(0,1)) = 0.45
        _CloudScale ("Cloud scale", Range(0.02,0.5)) = 0.075
        _Astigmatism ("Sun astigmatism", Range(0,1)) = 0.65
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
            float _Astigmatism;
            float4 _SunDir;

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

            float starHash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
            float3 sunRays(float3 d)
            {
                float3 sun = normalize(_SunDir.xyz + float3(0.0001, 0.0001, 0.0001));
                float3 right = normalize(cross(float3(0, 1, 0), sun) + float3(0.0001, 0, 0));
                float3 up = cross(sun, right);
                float x = dot(d, right), y = dot(d, up);
                float front = smoothstep(0.94, 0.995, dot(d, sun));
                float spokes = exp(-abs(x) * 210.0) * exp(-abs(y) * 18.0)
                             + exp(-abs(y) * 240.0) * exp(-abs(x) * 20.0)
                             + exp(-abs(x + y) * 260.0) * exp(-length(float2(x, y)) * 20.0);
                float disk = 1.0 - smoothstep(0.004, 0.007, distance(d, sun));
                // Астигматизм: длинная тонкая горизонтальная вспышка и
                // слабые вертикальные/диагональные шпицы, без «звёздочки».
                float streakH = exp(-abs(y) * 520.0) * exp(-abs(x) * 5.5);
                float streakV = exp(-abs(x) * 680.0) * exp(-abs(y) * 12.0);
                float streakD = exp(-abs(x + y) * 760.0) * exp(-length(float2(x, y)) * 11.0);
                float astig = (streakH + streakV * 0.32 + streakD * 0.20) * _Astigmatism;
                return (disk * 0.85 + spokes * 0.12 * front + astig * 0.42)
                     * saturate(1.0 - _Night) * float3(1.0, 0.93, 0.80);
            }
            float3 nightSky(float3 d)
            {
                float2 uv = float2(atan2(d.z, d.x) * 0.15915494 + 0.5, asin(clamp(d.y, -1.0, 1.0)) * 0.31830989 + 0.5);
                float2 grid = uv * float2(240.0, 120.0);
                float2 cell = floor(grid);
                float seed = starHash(cell);
                float2 local = frac(grid) - float2(starHash(cell + 3.17), starHash(cell + 8.73));
                float star = step(0.988, seed) * (1.0 - smoothstep(0.018, 0.12, length(local))) * (0.5 + 0.5 * starHash(cell + 71.0));
                float3 moonDir = normalize(float3(-_SunDir.x, max(0.25, abs(_SunDir.y)), -_SunDir.z));
                float moonAngle = distance(d, moonDir);
                float moon = (1.0 - smoothstep(0.012, 0.016, moonAngle));
                float glow = exp(-moonAngle * 28.0) * 0.12;
                // Падающая звезда раз в 37 секунд, видима около одной секунды.
                float phase = fmod(_Time.y, 37.0);
                float epoch = floor(_Time.y / 37.0);
                float mx = 0.22 + starHash(float2(epoch, 4.1)) * 0.56f;
                float my = 0.68 + starHash(float2(epoch, 9.7)) * 0.20f;
                float2 meteor = uv - float2(mx + phase * 0.12, my - phase * 0.07);
                float trail = exp(-abs(meteor.y + meteor.x * 0.6) * 1500.0)
                            * smoothstep(-0.10, 0.0, meteor.x) * (1.0 - smoothstep(0.0, 0.012, meteor.x))
                            * (1.0 - smoothstep(0.65, 1.1, phase));
                return (star + moon * 0.85 + glow + trail * 0.8).xxx * saturate(_Night) * smoothstep(0.0, 0.08, d.y);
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
                // высота: 0 у горизонта, 1 в зените
                float3 d = normalize(i.dir);
                float h = saturate(d.y);

                // базовый градиент неба
                half3 sky = lerp(_SkyHorizon.rgb, _SkyZenith.rgb, pow(h, 0.55));
                // Настоящая ночь: даже случайно светлые цвета инспектора
                // не оставляют синий или серый «день» на куполе.
                sky *= 1.0 - saturate(_Night);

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
                cloudCol *= 1.0 - saturate(_Night);
                half3 col = lerp(sky, cloudCol, mask * 0.95);

                col += nightSky(d) + sunRays(d);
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
            float _Night;
            float _Astigmatism;
            float4 _SunDir;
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

            float starHash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
            float3 sunRays(float3 d)
            {
                float3 sun = normalize(_SunDir.xyz + float3(0.0001, 0.0001, 0.0001));
                float3 right = normalize(cross(float3(0, 1, 0), sun) + float3(0.0001, 0, 0));
                float3 up = cross(sun, right);
                float x = dot(d, right), y = dot(d, up);
                float front = smoothstep(0.94, 0.995, dot(d, sun));
                float spokes = exp(-abs(x) * 210.0) * exp(-abs(y) * 18.0)
                             + exp(-abs(y) * 240.0) * exp(-abs(x) * 20.0)
                             + exp(-abs(x + y) * 260.0) * exp(-length(float2(x, y)) * 20.0);
                float disk = 1.0 - smoothstep(0.004, 0.007, distance(d, sun));
                // Астигматизм: длинная тонкая горизонтальная вспышка и
                // слабые вертикальные/диагональные шпицы, без «звёздочки».
                float streakH = exp(-abs(y) * 520.0) * exp(-abs(x) * 5.5);
                float streakV = exp(-abs(x) * 680.0) * exp(-abs(y) * 12.0);
                float streakD = exp(-abs(x + y) * 760.0) * exp(-length(float2(x, y)) * 11.0);
                float astig = (streakH + streakV * 0.32 + streakD * 0.20) * _Astigmatism;
                return (disk * 0.85 + spokes * 0.12 * front + astig * 0.42)
                     * saturate(1.0 - _Night) * float3(1.0, 0.93, 0.80);
            }
            float3 nightSky(float3 d)
            {
                float2 uv = float2(atan2(d.z, d.x) * 0.15915494 + 0.5, asin(clamp(d.y, -1.0, 1.0)) * 0.31830989 + 0.5);
                float2 grid = uv * float2(240.0, 120.0);
                float2 cell = floor(grid);
                float seed = starHash(cell);
                float2 local = frac(grid) - float2(starHash(cell + 3.17), starHash(cell + 8.73));
                float star = step(0.988, seed) * (1.0 - smoothstep(0.018, 0.12, length(local))) * (0.5 + 0.5 * starHash(cell + 71.0));
                float3 moonDir = normalize(float3(-_SunDir.x, max(0.25, abs(_SunDir.y)), -_SunDir.z));
                float moonAngle = distance(d, moonDir);
                float moon = (1.0 - smoothstep(0.012, 0.016, moonAngle));
                float glow = exp(-moonAngle * 28.0) * 0.12;
                // Падающая звезда раз в 37 секунд, видима около одной секунды.
                float phase = fmod(_Time.y, 37.0);
                float epoch = floor(_Time.y / 37.0);
                float mx = 0.22 + starHash(float2(epoch, 4.1)) * 0.56f;
                float my = 0.68 + starHash(float2(epoch, 9.7)) * 0.20f;
                float2 meteor = uv - float2(mx + phase * 0.12, my - phase * 0.07);
                float trail = exp(-abs(meteor.y + meteor.x * 0.6) * 1500.0)
                            * smoothstep(-0.10, 0.0, meteor.x) * (1.0 - smoothstep(0.0, 0.012, meteor.x))
                            * (1.0 - smoothstep(0.65, 1.1, phase));
                return (star + moon * 0.85 + glow + trail * 0.8).xxx * saturate(_Night) * smoothstep(0.0, 0.08, d.y);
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
                fixed3 sky = lerp(_SkyHorizon.rgb, _SkyZenith.rgb, pow(h, 0.55));
                sky *= 1.0 - saturate(_Night);

                float2 cuv = d.xz / max(0.08, d.y + 0.30);
                cuv = cuv * _CloudScale * 6.0 + _CloudOffset.xy;

                float c1 = tex2D(_CloudTex, cuv).r;
                float c2 = tex2D(_CloudTex, cuv * 1.7 + _CloudOffset.xy * 1.35).r;
                float clouds = saturate(c1 * 0.70 + c2 * 0.50);

                float thr = lerp(0.62, 0.06, _CloudCoverage);
                float mask = smoothstep(thr, thr + 0.30, clouds);
                mask *= smoothstep(0.0, 0.16, h);

                fixed3 cloudCol = lerp(_CloudShade.rgb, _CloudLit.rgb, saturate(clouds * 1.4));
                cloudCol *= 1.0 - saturate(_Night);
                fixed3 col = lerp(sky, cloudCol, mask * 0.95);
                col += nightSky(d) + sunRays(d);
                return fixed4(col, 1);
            }
            ENDCG
        }
    }

    Fallback Off
}
