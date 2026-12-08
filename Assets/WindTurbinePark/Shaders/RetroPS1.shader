// Ретро-шейдер в духе PS1: вершинный «джиттер» (снап в экранную сетку),
// попиксельная выборка (фильтрация задаётся импортом — Point), ламбертова
// подсветка от основного направленного света + ambient + туман.
//
// Один файл на два рендер-пайплайна:
//   * Built-in RP  — проход «ForwardBase», тени и туман из Lighting.cginc;
//   * URP          — проход «UniversalForward», тени и туман через URP-макросы.
// Какой скомпилируется, тот и используется: переключение пайплайна не требует
// правки материалов.
Shader "WindTurbinePark/RetroPS1"
{
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        [HDR] _EmissionColor ("Emission", Color) = (0,0,0,0)
        _Snap ("Vertex Snap Resolution (640 = off)", Range(20, 640)) = 180
        [Toggle] _VertexJitter ("PS1 Vertex Jitter", Float) = 0
        _Ambient ("Ambient Boost", Range(0, 1)) = 0.20
        _SpecPower ("Spec Power", Range(1, 64)) = 8
        _SpecIntensity ("Spec Intensity", Range(0, 1)) = 0.15
        _MetalBloom ("Sun glint", Range(0, 1)) = 0
        _DistantMeadow ("Distant meadow", Range(0, 1)) = 0
    }

    // ---------------- URP ----------------
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" "RenderPipeline"="UniversalPipeline" }
        LOD 150

        // ================= URP: основной проход =================
        Pass
        {
            Name "UniversalForward"
            Tags { "LightMode"="UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _SHADOWS_SOFT
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            float4 _MainTex_ST;
            half4 _Color;
            half4 _EmissionColor;
            float _Snap;
            float _VertexJitter;
            float _Ambient;
            float _SpecPower;
            float _SpecIntensity;
            float _MetalBloom;
            float _DistantMeadow;

            // Мягкий узор без дополнительной геометрии или генерации чанков.
            float meadowHash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
            float meadowNoise(float2 p)
            {
                float2 cell = floor(p), f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(meadowHash(cell), meadowHash(cell + float2(1, 0)), f.x),
                            lerp(meadowHash(cell + float2(0, 1)), meadowHash(cell + 1.0), f.x), f.y);
            }
            float3 distantMeadow(float3 color, float3 pos)
            {
                float distanceToEye = distance(_WorldSpaceCameraPos.xyz, pos);
                float fade = smoothstep(70.0, 150.0, distanceToEye) * _DistantMeadow;
                if (fade <= 0.001) return color;
                float patch = smoothstep(0.40, 0.68, meadowNoise(pos.xz * 0.021));
                float grass = meadowNoise(pos.xz * 0.48);
                float flecks = smoothstep(0.61, 0.78, meadowNoise(pos.xz * 0.7)) * patch;
                // ДАЛЬНИЙ ЛУГ: раньше здесь стояло color * 0.72…1.35 — это
                // умножение всех каналов сразу, но трава на текстуре уже
                // зелёная, поэтому дальний план превращался в сплошную
                // зелёную стену. Теперь только лёгкая вариация ЯРКОСТИ
                // (без усиления зелёного) и редкие соломенные пятнышки.
                float3 green = color * lerp(0.86, 1.12, grass);
                return lerp(color, lerp(green, float3(0.52, 0.50, 0.34), flecks * 0.22),
                            fade * 0.55);
            }

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 nrm : TEXCOORD1;
                float3 worldPos : TEXCOORD2;
                float fogCoord : TEXCOORD3;
            };

            v2f vert (appdata v)
            {
                v2f o;
                float4 clip = TransformObjectToHClip(v.vertex.xyz);
                // снап в «низкое» разрешение по экрану — дрожащий край PS1.
                // _Snap ≥ 639 (правый край ползунка) выключает снап: машина с ним «плыла», а накладки на ней рябили
                if (_VertexJitter > 0.5 && _Snap < 639.0)
                {
                    float2 grid = float2(_Snap, _Snap * 0.75);
                    clip.xy = floor(clip.xy / clip.w * grid) / grid * clip.w;
                }
                o.pos = clip;
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.nrm = TransformObjectToWorldNormal(v.normal);
                o.worldPos = TransformObjectToWorld(v.vertex.xyz);
                o.fogCoord = ComputeFogFactor(clip.z);
                return o;
            }

            half4 frag (v2f i) : SV_Target
            {
                half4 tex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv) * _Color;
                float3 n = normalize(i.nrm);

                float4 shadowCoord = TransformWorldToShadowCoord(i.worldPos);
                Light mainLight = GetMainLight(shadowCoord);
                float ndl = saturate(dot(n, mainLight.direction)) * mainLight.shadowAttenuation;
                // ambient: SH + постоянная добавка, иначе небо с одной
                // направленной лампой даёт почти чёрные бока башни
                float3 amb = SampleSH(n) * _Ambient + unity_AmbientSky.rgb * 0.25;
                amb = max(amb, unity_AmbientEquator.rgb * 0.18);

                tex.rgb = distantMeadow(tex.rgb, i.worldPos);
                float3 diffuse = tex.rgb * (ndl * mainLight.color + amb + _Ambient * 0.35);
                #if defined(_ADDITIONAL_LIGHTS)
                uint lightCount = GetAdditionalLightsCount();
                for (uint li = 0u; li < lightCount; ++li)
                {
                    Light extra = GetAdditionalLight(li, i.worldPos, half4(1, 1, 1, 1));
                    diffuse += tex.rgb * extra.color * extra.distanceAttenuation
                             * extra.shadowAttenuation * saturate(dot(n, extra.direction));
                }
                #endif
                diffuse += _EmissionColor.rgb;

                float3 viewDir = normalize(_WorldSpaceCameraPos.xyz - i.worldPos);
                float3 h = normalize(mainLight.direction + viewDir);
                float ndh = saturate(dot(n, h));
                float spec = pow(ndh, _SpecPower) * _SpecIntensity;
                // Блики НЕЙТРАЛЬНО-БЕЛЫЕ: раньше они умножались на цвет солнца
                // (на закате — оранжевый), из-за этого свечение выглядело
                // цветным. Теперь цвет блика белый, цвет сцены не меняется.
                // Сила солнечного блика металла вдвое меньше (было 2.5).
                // блик тоже подбеливаем: на закате цвет солнца оранжевый,
                // а блик по просьбе должен читаться белым
                float3 specTint = lerp(mainLight.color, float3(1.0, 1.0, 1.0), 0.65);
                float glint = pow(ndh, 48.0) * _MetalBloom * 1.25 * ndl;
                diffuse += spec * specTint + glint.xxx;

                half4 o = half4(diffuse, tex.a);
                o.rgb = MixFog(o.rgb, i.fogCoord);
                return o;
            }
            ENDHLSL
        }

        // ================= URP: проход теней =================
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma vertex vertShadow
            #pragma fragment fragShadow
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;

            struct appdataS { float4 vertex : POSITION; float3 normal : NORMAL; };
            struct v2fS { float4 pos : SV_POSITION; };

            v2fS vertShadow (appdataS v)
            {
                v2fS o;
                float3 wpos = TransformObjectToWorld(v.vertex.xyz);
                float3 wnormal = TransformObjectToWorldNormal(v.normal);
                float4 clip = TransformWorldToHClip(
                    ApplyShadowBias(wpos, wnormal, _LightDirection));
                o.pos = clip;
                return o;
            }

            half4 fragShadow (v2fS i) : SV_Target { return 0; }
            ENDHLSL
        }
    }

    // ---------------- Built-in RP ----------------
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        LOD 150

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            Cull Back
            ZWrite On

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #pragma multi_compile_fwdbase
            #include "UnityCG.cginc"
            #include "Lighting.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            fixed4 _Color;
            half4 _EmissionColor;
            float _Snap;
            float _VertexJitter;
            float _Ambient;
            float _SpecPower;
            float _SpecIntensity;
            float _MetalBloom;
            float _DistantMeadow;

            // Мягкий узор без дополнительной геометрии или генерации чанков.
            float meadowHash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
            float meadowNoise(float2 p)
            {
                float2 cell = floor(p), f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(meadowHash(cell), meadowHash(cell + float2(1, 0)), f.x),
                            lerp(meadowHash(cell + float2(0, 1)), meadowHash(cell + 1.0), f.x), f.y);
            }
            float3 distantMeadow(float3 color, float3 pos)
            {
                float distanceToEye = distance(_WorldSpaceCameraPos.xyz, pos);
                float fade = smoothstep(70.0, 150.0, distanceToEye) * _DistantMeadow;
                if (fade <= 0.001) return color;
                float patch = smoothstep(0.40, 0.68, meadowNoise(pos.xz * 0.021));
                float grass = meadowNoise(pos.xz * 0.48);
                float flecks = smoothstep(0.61, 0.78, meadowNoise(pos.xz * 0.7)) * patch;
                // ДАЛЬНИЙ ЛУГ: раньше здесь стояло color * 0.72…1.35 — это
                // умножение всех каналов сразу, но трава на текстуре уже
                // зелёная, поэтому дальний план превращался в сплошную
                // зелёную стену. Теперь только лёгкая вариация ЯРКОСТИ
                // (без усиления зелёного) и редкие соломенные пятнышки.
                float3 green = color * lerp(0.86, 1.12, grass);
                return lerp(color, lerp(green, float3(0.52, 0.50, 0.34), flecks * 0.22),
                            fade * 0.55);
            }

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 nrm : TEXCOORD1;
                float3 worldPos : TEXCOORD2;
                UNITY_FOG_COORDS(3)
            };

            v2f vert (appdata v)
            {
                v2f o;
                float4 clip = UnityObjectToClipPos(v.vertex);
                // снап в «низкое» разрешение по экрану — дрожащий край PS1 (_Snap ≥ 639 — выключен, см. URP-ветку)
                if (_VertexJitter > 0.5 && _Snap < 639.0)
                {
                    float2 grid = float2(_Snap, _Snap * 0.75);
                    clip.xy = floor(clip.xy / clip.w * grid) / grid * clip.w;
                }
                o.pos = clip;
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.nrm = UnityObjectToWorldNormal(v.normal);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            half4 frag (v2f i) : SV_Target
            {
                fixed4 tex = tex2D(_MainTex, i.uv) * _Color;
                float3 n = normalize(i.nrm);
                float3 l = normalize(_WorldSpaceLightPos0.xyz);
                float ndl = saturate(dot(n, l));
                float3 amb = ShadeSH9(float4(n, 1.0)) * _Ambient;
                tex.rgb = distantMeadow(tex.rgb, i.worldPos);
                float3 diffuse = tex.rgb * (ndl * _LightColor0.rgb + amb + _Ambient * 0.35) + _EmissionColor.rgb;

                float3 viewDir = normalize(_WorldSpaceCameraPos.xyz - i.worldPos);
                float3 h = normalize(l + viewDir);
                float ndh = saturate(dot(n, h));
                float spec = pow(ndh, _SpecPower) * _SpecIntensity;
                // белый блик и вдвое слабее металл — как в URP-проходе
                float3 specTint = lerp(_LightColor0.rgb, float3(1.0, 1.0, 1.0), 0.65);
                float glint = pow(ndh, 48.0) * _MetalBloom * 1.25 * ndl;
                diffuse += spec * specTint + glint.xxx;

                half4 o = half4(diffuse, tex.a);
                UNITY_APPLY_FOG(i.fogCoord, o);
                return o;
            }
            ENDCG
        }
    }

    Fallback "Diffuse"
}
