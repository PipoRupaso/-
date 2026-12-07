// Стекло буханки: полупрозрачное, без вершинного «снапа» и без бликов (стёкла «без бликов» — просьба пользователя).
//
// Почему отдельный шейдер. Салон виден сквозь стёкла и открытую дверь, поэтому стекло не может быть непрозрачным
// (RetroPS1 пишет в глубину и рисует всё сплошным). Здесь — обычное смешивание SrcAlpha / OneMinusSrcAlpha, глубину
// стекло не пишет (ZWrite Off), а рисуется после непрозрачных (Queue = Transparent): салон за ним виден.
// Cull Back: стекло смотрит наружу, поэтому ИЗНУТРИ его не видно — из кабины мир без помех.
//
// Один файл на два рендер-пайплайна, как RetroPS1: URP («UniversalForward») и Built-in RP («ForwardBase»).
// Тени стекло не отбрасывает (прохода ShadowCaster нет, Fallback Off).
Shader "WindTurbinePark/RetroGlass"
{
    Properties
    {
        _MainTex ("Glass", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _Alpha ("Opacity", Range(0, 1)) = 0.42
        _Ambient ("Ambient Boost", Range(0, 1)) = 0.35
    }

    // ---------------- URP ----------------
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        LOD 150

        Pass
        {
            Name "UniversalForward"
            Tags { "LightMode"="UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            float4 _MainTex_ST;
            half4 _Color;
            float _Alpha;
            float _Ambient;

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
                float fogCoord : TEXCOORD2;
            };

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = TransformObjectToHClip(v.vertex.xyz);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.nrm = TransformObjectToWorldNormal(v.normal);
                o.fogCoord = ComputeFogFactor(o.pos.z);
                return o;
            }

            half4 frag (v2f i) : SV_Target
            {
                half4 tex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv) * _Color;
                float3 n = normalize(i.nrm);
                Light mainLight = GetMainLight();
                float ndl = saturate(dot(n, mainLight.direction));
                float3 amb = SampleSH(n) * _Ambient + unity_AmbientSky.rgb * 0.25;
                float3 rgb = tex.rgb * (ndl * mainLight.color * 0.55 + amb + _Ambient * 0.35);
                half4 o = half4(rgb, saturate(_Alpha * tex.a));
                o.rgb = MixFog(o.rgb, i.fogCoord);
                return o;
            }
            ENDHLSL
        }
    }

    // ---------------- Built-in RP ----------------
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "IgnoreProjector"="True" }
        LOD 150

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Back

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
            float _Alpha;
            float _Ambient;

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
                UNITY_FOG_COORDS(2)
            };

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.nrm = UnityObjectToWorldNormal(v.normal);
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 tex = tex2D(_MainTex, i.uv) * _Color;
                float3 n = normalize(i.nrm);
                float3 l = normalize(_WorldSpaceLightPos0.xyz);
                float ndl = saturate(dot(n, l));
                float3 amb = ShadeSH9(float4(n, 1.0)) * _Ambient;
                float3 rgb = tex.rgb * (ndl * _LightColor0.rgb * 0.55 + amb + _Ambient * 0.35);
                fixed4 o = fixed4(rgb, saturate(_Alpha * tex.a));
                UNITY_APPLY_FOG(i.fogCoord, o);
                return o;
            }
            ENDCG
        }
    }

    Fallback Off
}
