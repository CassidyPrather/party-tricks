// A mosaic over part of an avatar, like the pixelation a broadcaster puts
// over a face, with a choice of where it applies: everywhere, only in
// mirrors, only in photos, in either, or only in a mirror seen in a photo.
//
// The mesh is a rounded volume around the head or the whole body. Inside
// its outline on screen, the avatar's own pixels are redrawn in square
// blocks, each taking the colour at its block's centre. The room showing
// past the avatar is left as it is.
//
// "The avatar's own pixels" are the ones whose stencil has the bit _Stencil
// set, which the avatar's materials set as they draw (ToonMaterial.MarkStencil
// in net.wirenook.assets does that for lilToon). The stencil remembers that
// the avatar was drawn at a pixel, not that it is still what shows there:
//
// - Something drawn over the avatar afterwards, nearer than this volume,
//   hides the mosaic, because the volume is depth tested like anything else.
// - Something drawn over the avatar afterwards from inside the volume (a
//   hand reaching in, anything transparent) is pixelated with it.
// - Anything else that sets the same bit counts as the avatar wherever it
//   shows inside the outline, at any distance behind.
// - On an avatar that sets the bit nowhere, nothing is drawn at all. With
//   _Stencil at 0 the test always passes and everything inside the outline
//   is pixelated, the room included, as a censor bar would.
//
// A block's centre can lie off the avatar. Its pixels then take the colour
// of whatever is behind, so the blocks along the avatar's edge look bitten
// into and thin parts mostly disappear.
//
// Blocks are a fixed size in metres at the volume's centre, so they shrink
// with distance like anything else, and the grid is anchored to that centre
// so it travels with the avatar instead of the avatar swimming through it.
// Its rows are level with the ground, not with the screen: a viewer who
// tilts their head to one side sees the blocks stay upright in the world,
// as the avatar does, rather than turn with their head.
//
// It is drawn twice. From outside, by the faces of the volume that are
// towards the viewer, as above. From inside or nearly, where those faces are
// behind the viewer or cut off by the camera's near plane, by the far faces,
// drawn where the scene is nearer than they are: whatever of the avatar is
// inside the volume with the viewer. Someone who walks up to a censored
// avatar until they are touching it, or puts their head in it, goes on
// seeing a mosaic. Where the two overlap they draw the same thing.
//
// _Inside switches the second off. The wearer's own client does that, so
// that their first-person view of their own hands is never pixelated: they
// are always inside their own volume.
//
// This is a look, not a privacy measure: a viewer who blocks this avatar's
// shaders, or its animations, sees the avatar plainly.
Shader "Wirenook/Censor"
{
    Properties
    {
        _Show ("Show", Range(0, 1)) = 0
        _Mode ("When (0 always, 1 mirrors, 2 photos, 3 mirrors or photos, 4 mirrors in photos)", Float) = 0
        _Block ("Block size (m)", Float) = 0.035
        [ToggleUI] _Inside ("Also for a viewer inside the volume", Float) = 1
        [IntRange] _Stencil ("Only where this stencil bit is set (0: everywhere)", Range(0, 255)) = 128
    }

    SubShader
    {
        Tags
        {
            // After everything an avatar is normally made of, so its
            // stencil marks are all in place, and before the screen-space
            // overlays.
            "Queue" = "Overlay-100"
            "RenderType" = "Transparent"
            "IgnoreProjector" = "True"
            "DisableBatching" = "True"
            "VRCFallback" = "Hidden"
        }

        // One copy of the screen per camera, shared by every censor in view.
        GrabPass { "_WirenookCensorGrab" }

        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha

        // Read only: the one bit is compared and nothing is written.
        Stencil
        {
            Ref [_Stencil]
            ReadMask [_Stencil]
            Comp Equal
        }

        CGINCLUDE
            #include "UnityCG.cginc"

            UNITY_DECLARE_SCREENSPACE_TEXTURE(_WirenookCensorGrab);
            float _Show;
            float _Mode;
            float _Block;
            float _Inside;

            // Set by VRChat: non-zero when rendering a mirror, or a handheld
            // camera or screenshot.
            float _VRChatMirrorMode;
            float _VRChatCameraMode;

            struct appdata
            {
                float4 vertex : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float4 grab : TEXCOORD0;
                // The same for every vertex: where the volume's centre is on
                // screen, and the size of one block there.
                float4 grid : TEXCOORD1;
                // Also the same for every vertex: which way on screen is up
                // in the world, in blocks.
                float2 upright : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            // The volume is a ball one unit across, so the eye is inside it
            // when it is nearer than half a unit to its middle. "Nearly" is a
            // quarter as far again: about six centimetres round a head, room
            // for any near plane, and a hand's breadth round a body.
            static const float Near = 0.625;

            v2f censor(appdata v, bool fromInside)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                o.pos = UnityObjectToClipPos(v.vertex);
                o.grab = ComputeGrabScreenPos(o.pos);

                // The grid hangs on the volume's middle, and its blocks are
                // sized there. With the middle beside or behind the eye
                // there is nowhere on screen to hang it, so it hangs on the
                // middle of the view, at the size of blocks an arm's length
                // off: someone that close sees a few large blocks.
                float4 centre = UnityObjectToClipPos(float4(0, 0, 0, 1));
                bool ahead = centre.w > 0.15;
                float depth = max(centre.w, 0.15);
                float4 centreGrab = ComputeGrabScreenPos(ahead ? centre : float4(0, 0, 0, 1));
                float2 halfView = 1.0 / abs(float2(UNITY_MATRIX_P._m00, UNITY_MATRIX_P._m11));
                float2 block = _Block / (2.0 * depth * halfView);
                #if defined(UNITY_SINGLE_PASS_STEREO)
                // Both eyes side by side in one image: each has half its width.
                block.x *= unity_StereoScaleOffset[unity_StereoEyeIndex].x;
                #endif
                o.grid = float4(centreGrab.xy / centreGrab.w, block);

                // The world's up as this view sees it, which is what a head
                // tilted sideways turns. Measured between two points on the
                // grabbed image, so whichever way up that image is kept, and
                // whichever half of it this eye has, is allowed for.
                float3 upInView = mul((float3x3)UNITY_MATRIX_V, float3(0, 1, 0));
                float4 ahead0 = ComputeGrabScreenPos(mul(UNITY_MATRIX_P, float4(0, 0, -1, 1)));
                float4 ahead1 = ComputeGrabScreenPos(mul(UNITY_MATRIX_P, float4(upInView.xy, -1, 1)));
                float4 ahead2 = ComputeGrabScreenPos(mul(UNITY_MATRIX_P, float4(0, 1, -1, 1)));
                float2 worldUp = (ahead1.xy / ahead1.w - ahead0.xy / ahead0.w) / block;
                float2 screenUp = normalize((ahead2.xy / ahead2.w - ahead0.xy / ahead0.w) / block);
                // Looking straight up or down, the world's up has no direction
                // on screen; the screen's own comes back as the view gets there.
                float tilt = length(upInView.xy);
                worldUp = tilt > 1e-4 ? normalize(worldUp) : screenUp;
                float2 upright = lerp(screenUp, worldUp, smoothstep(0.1, 0.35, tilt));
                o.upright = dot(upright, upright) > 1e-6 ? normalize(upright) : screenUp;

                bool mirror = _VRChatMirrorMode > 0.5;
                bool photo = _VRChatCameraMode > 0.5;
                bool applies = _Mode < 0.5 ? true
                    : _Mode < 1.5 ? mirror
                    : _Mode < 2.5 ? photo
                    : _Mode < 3.5 ? (mirror || photo)
                    : (mirror && photo);
                float3 eye = mul(unity_WorldToObject, float4(_WorldSpaceCameraPos, 1)).xyz;
                if (fromInside && (_Inside < 0.5 || length(eye) > Near)) applies = false;
                // Collapsing every vertex to one point draws nothing.
                if (!applies || _Show <= 0.001) o.pos = float4(0, 0, 0, 1);
                return o;
            }

            v2f vertOutside(appdata v) { return censor(v, false); }
            v2f vertInside(appdata v) { return censor(v, true); }

            fixed4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float2 uv = i.grab.xy / i.grab.w;
                float2 centre = i.grid.xy;
                float2 block = max(i.grid.zw, 0.0005);
                // In blocks from the centre, along the grid's own two ways.
                float2 up = normalize(i.upright);
                float2 across = float2(up.y, -up.x);
                float2 from = (uv - centre) / block;
                float2 cell = floor(float2(dot(from, across), dot(from, up))) + 0.5;
                float2 snapped = centre + (across * cell.x + up * cell.y) * block;
                fixed4 colour = UNITY_SAMPLE_SCREENSPACE_TEXTURE(_WirenookCensorGrab, saturate(snapped));
                colour.a = _Show;
                return colour;
            }
        ENDCG

        // From outside: the near faces, hidden by whatever is nearer still.
        Pass
        {
            Cull Back
            ZTest LEqual

            CGPROGRAM
            #pragma vertex vertOutside
            #pragma fragment frag
            #pragma multi_compile_instancing
            ENDCG
        }

        // From inside or nearly: the far faces, wherever the scene is nearer than they are.
        Pass
        {
            Cull Front
            ZTest GEqual

            CGPROGRAM
            #pragma vertex vertInside
            #pragma fragment frag
            #pragma multi_compile_instancing
            ENDCG
        }
    }
}
