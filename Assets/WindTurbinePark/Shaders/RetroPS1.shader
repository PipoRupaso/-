// Ретро-шейдер в духе PS1: вершинный «джиттер» (снап в экранную сетку),
// попиксельная выборка текстуры (фильтрация задаётся импортом — Point),
// ламбертова подсветка от основного направленного света + ambient SH + туман.
Shader "WindTurbinePark/RetroPS1"
{
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _Snap ("Vertex Snap Resolution", Range(20, 640)) = 180
        _Ambient ("Ambient Boost", Range(0, 1)) = 0.35
        _SpecPower ("Spec Power", Range(1, 64)) = 8
        _SpecIntensity ("Spec Intensity", Range(0, 1)) = 0.15
    }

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
            float _Snap;
            float _Ambient;
            float _SpecPower;
            float _SpecIntensity;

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
                // снап в «низкое» разрешение по экрану — характерный дрожащий край PS1
                float2 grid = float2(_Snap, _Snap * 0.75);
                clip.xy = floor(clip.xy / clip.w * grid) / grid * clip.w;
                o.pos = clip;
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.nrm = UnityObjectToWorldNormal(v.normal);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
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
                float3 diffuse = tex.rgb * (ndl * _LightColor0.rgb + amb + _Ambient * 0.35);

                // слабый блик, чтобы металл не был «мертвым»
                float3 viewDir = normalize(_WorldSpaceCameraPos.xyz - i.worldPos);
                float3 h = normalize(l + viewDir);
                float spec = pow(saturate(dot(n, h)), _SpecPower) * _SpecIntensity;
                diffuse += spec * _LightColor0.rgb;

                fixed4 o = fixed4(diffuse, tex.a);
                UNITY_APPLY_FOG(i.fogCoord, o);
                return o;
            }
            ENDCG
        }
    }
    Fallback "Diffuse"
}
