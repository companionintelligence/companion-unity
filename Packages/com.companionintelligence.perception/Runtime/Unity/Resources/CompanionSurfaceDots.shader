// The surface dots (Companion.Perception.SurfaceDots): how Scan draws a plane the XR runtime found (a wall, the floor, a
// table top) on see-through glasses, where a fill would cover the room. A loose grid of small round dots on the plane,
// each the same few pixels wide at any distance and at any slant, so a wall still reads as a wall and the room stays in view.
// One unlit pass with premultiplied alpha, as Sprites/Default draws the faint fill on the other devices: on an additive
// display (the XREAL Aura) black is clear, so only the dots add light.
//
// The grid is the room's, not the plane's. A runtime moves a plane's centre (and may turn its pose in the plane) as the
// plane grows, and a grid laid from the plane's own origin would slide over the surface at every update. So the dots sit at
// multiples of the spacing along two axes drawn from the world and the plane's normal: on a floor, a table or a ceiling the
// world's x and z axes; on a wall the horizontal along the wall and straight up. Two planes of one surface then share their
// dots, and a plane that grows keeps the dots it had. The plane's mesh is laid in the object's x-z plane (so its normal is
// the object's y axis), as AR Foundation's ARPlaneMeshVisualizer builds it.
//
// A dot is round on the screen: the distance to its centre is measured in pixels, through the grid's screen-space slope, so
// a floor seen from a few metres does not stretch it into a dash.
// It is in a Resources folder so player builds include it; it supports single-pass stereo (instancing and multiview).
Shader "Hidden/Companion/SurfaceDots"
{
    Properties
    {
        _Color ("Dot colour", Color) = (0.56, 0.94, 0.83, 0.85)
        _Spacing ("Distance between dots (metres)", Float) = 0.12
        _Radius ("Dot radius (pixels)", Float) = 1.5
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Name "SurfaceDots"
            Cull Off
            ZWrite Off
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float _Spacing;
                float _Radius;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 cell : TEXCOORD0; // where the point is on the room's grid, in dot spacings
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldDir(float3(0, 1, 0));
                // Along the surface: the world's x axis on a plane that faces mostly up or down, the horizontal on one that
                // stands. Neither depends on the plane's own turn about its normal, which a runtime may change as it grows.
                float3 along = abs(normalWS.y) > 0.7 ? float3(1, 0, 0) - normalWS * normalWS.x : cross(float3(0, 1, 0), normalWS);
                along = normalize(along);
                float3 across = cross(normalWS, along);
                output.cell = float2(dot(positionWS, along), dot(positionWS, across)) / max(_Spacing, 0.001);
                output.positionCS = TransformWorldToHClip(positionWS);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                // How the grid moves across the screen: its coordinates per pixel to the right and per pixel down.
                float2 right = ddx(input.cell);
                float2 down = ddy(input.cell);
                // This pixel's offset from the nearest dot's centre, in dot spacings, and the same offset on the screen, in
                // pixels (the offset through the inverse of the grid's slope), so a dot is round whatever the slant.
                float2 offset = frac(input.cell + 0.5) - 0.5;
                float slope = right.x * down.y - right.y * down.x;
                slope = abs(slope) < 1e-12 ? 1e-12 : slope;
                float2 offsetInPixels = float2(down.y * offset.x - down.x * offset.y, right.x * offset.y - right.y * offset.x) / slope;
                // A round dot of _Radius pixels with a one-pixel soft edge.
                float alpha = saturate(_Radius + 0.5 - length(offsetInPixels));
                // Where the grid is densest on the screen (a floor seen from afar is, along its depth), dots closer than a
                // few pixels would smear into a haze: fade them out, so a far wall or floor shows none.
                float densest = max(max(length(right), length(down)), 1e-5);
                alpha *= saturate((1.0 / densest - 3.0) / 3.0);
                alpha *= _Color.a;
                return half4(_Color.rgb * alpha, alpha);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
