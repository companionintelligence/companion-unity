Shader "Companion/Computer Museum"
{
    Properties
    {
        _MainTex ("Printed surface", 2D) = "white" {}
        _VertexColor ("Vertex paint", Float) = 0
        _Enamel ("Lambert", Float) = 0
        _ZWrite ("Write depth", Int) = 1
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" }
        Pass
        {
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite [_ZWrite]
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct Input
            {
                float4 position : POSITION;
                float3 normal : NORMAL;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Output
            {
                float4 position : SV_POSITION;
                float4 paint : COLOR;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            CBUFFER_START(UnityPerMaterial)
                float _VertexColor, _Enamel;
            CBUFFER_END
            Output Vert(Input v)
            {
                Output o;
                UNITY_SETUP_INSTANCE_ID(v);
                o = (Output)0;
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.position = TransformObjectToHClip(v.position.xyz);
                float3 n = TransformObjectToWorldNormal(v.normal);
                float incident = .55 + .63 * saturate(dot(n,normalize(float3(-.31,.87,.42)))) + .24 * saturate(dot(n,float3(.8,.2,.4)));
                o.paint = lerp(1,v.color,_VertexColor);
                o.paint.rgb *= lerp(1,incident,_Enamel);
                o.uv = v.uv;
                return o;
            }
            half4 Frag(Output i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                return SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv) * i.paint;
            }
            ENDHLSL
        }
    }
}
