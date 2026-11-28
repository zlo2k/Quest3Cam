Shader "QuestCam/Composite"
{
    Properties
    {
        _LeftTex ("Left eye", 2D) = "black" {}
        _RightTex ("Right eye", 2D) = "black" {}
        _Layout ("Layout (0=mono,1=sbs,2=ou)", Float) = 1
        _MonoEye ("Mono eye (0=left,1=right)", Float) = 0
        _FlipY ("Flip Y", Float) = 0
        _FlipX ("Flip X", Float) = 0
        _SwapEyes ("Swap eyes", Float) = 0
    }

    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Overlay" }
        Cull Off
        ZWrite Off
        ZTest Always

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _LeftTex;
            sampler2D _RightTex;
            float _Layout;
            float _MonoEye;
            float _FlipY;
            float _FlipX;
            float _SwapEyes;

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            v2f vert(appdata_img v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord;
                return o;
            }

            float2 FixUV(float2 uv)
            {
                if (_FlipY > 0.5) uv.y = 1.0 - uv.y;
                if (_FlipX > 0.5) uv.x = 1.0 - uv.x;
                return uv;
            }

            // The project runs in Linear color space and the PCA texture is sRGB, so sampling
            // returns linear values. Encode to sRGB here: the composite RT is a plain
            // (non-sRGB) target holding display-referred bytes, which is exactly what the
            // H.264/HEVC encoder and the JPEG writer expect.
            float3 ToDisplayRGB(float3 c)
            {
            #ifdef UNITY_COLORSPACE_GAMMA
                return c;
            #else
                c = max(c, 0.0);
                float3 low = c * 12.92;
                float3 high = 1.055 * pow(c, 1.0 / 2.4) - 0.055;
                return lerp(high, low, step(c, 0.0031308));
            #endif
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float2 uv = i.uv;

                if (_Layout < 0.5)
                {
                    float2 e = FixUV(uv);
                    fixed4 c = _MonoEye < 0.5 ? tex2D(_LeftTex, e) : tex2D(_RightTex, e);
                    return fixed4(ToDisplayRGB(c.rgb), 1.0);
                }

                bool leftHalf = (_Layout < 1.5) ? (uv.x < 0.5) : (uv.y > 0.5);
                float2 eyeUV = uv;

                if (_Layout < 1.5)
                {
                    eyeUV.x = leftHalf ? uv.x * 2.0 : (uv.x - 0.5) * 2.0;
                }
                else
                {
                    eyeUV.y = leftHalf ? (uv.y - 0.5) * 2.0 : uv.y * 2.0;
                }

                eyeUV = FixUV(eyeUV);

                bool useLeft = leftHalf;
                if (_SwapEyes > 0.5) useLeft = !useLeft;

                fixed4 c = useLeft ? tex2D(_LeftTex, eyeUV) : tex2D(_RightTex, eyeUV);
                return fixed4(ToDisplayRGB(c.rgb), 1.0);
            }
            ENDCG
        }
    }
    Fallback Off
}
