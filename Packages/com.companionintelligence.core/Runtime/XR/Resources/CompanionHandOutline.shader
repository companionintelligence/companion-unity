// The hand outline (Companion.Core.XR.HandOutline): one unlit pass whose render state comes from the material, so three
// materials of it draw a tracked hand's silhouette on top of everything else in three steps:
//   1. mask:    the hand's joints and bones, into stencil bit 64 only (no colour, no depth);
//   2. outline: the same shapes pushed out along their normals by _Inflate, where bits 64 and 128 are clear, setting
//               bit 128 (so overlapping shapes tint each pixel of the rim once);
//   3. fill:    a faint tint where bit 64 is set, clearing it as it goes (once per pixel too).
// ZTest Always: the outline stays visible over panels and pins, as the owner asked ("always visible"). Culling is off:
// the shapes are closed, so either face gives the same silhouette. UI masks use the low stencil bits, never these two.
// It is in a Resources folder so player builds include it; it supports Quest's single-pass stereo (multiview).
Shader "Hidden/Companion/HandOutline"
{
    Properties
    {
        _Color ("Color", Color) = (1, 1, 1, 1)
        _Inflate ("Inflate (metres)", Float) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 0
        [Enum(UnityEngine.Rendering.ColorWriteMask)] _ColorMask ("Color mask", Float) = 15
        [Enum(UnityEngine.Rendering.CompareFunction)] _StencilComp ("Stencil comparison", Float) = 8
        [Enum(UnityEngine.Rendering.StencilOp)] _StencilPass ("Stencil pass", Float) = 0
        _StencilRef ("Stencil reference", Float) = 64
        _StencilReadMask ("Stencil read mask", Float) = 64
        _StencilWriteMask ("Stencil write mask", Float) = 64
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Overlay" "IgnoreProjector" = "True" }
        Pass
        {
            Name "HandOutline"
            Cull [_Cull]
            ZWrite Off
            ZTest Always
            ColorMask [_ColorMask]
            Blend SrcAlpha OneMinusSrcAlpha
            Stencil
            {
                Ref [_StencilRef]
                ReadMask [_StencilReadMask]
                WriteMask [_StencilWriteMask]
                Comp [_StencilComp]
                Pass [_StencilPass]
            }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float _Inflate;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
                positionWS += normalWS * _Inflate;
                output.positionCS = TransformWorldToHClip(positionWS);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                return _Color;
            }
            ENDHLSL
        }
    }
    Fallback Off
}
