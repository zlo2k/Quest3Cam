Shader "QuestCam/StereoPreview"
{
    Properties
    {
        [PerRendererData] _MainTex ("Texture", 2D) = "white" {}
        _Layout ("Layout (0=none,1=sbs,2=ou)", Float) = 0
        _Stereo ("Stereo per-eye", Float) = 0
        _FlipY ("Flip Y", Float) = 0
        _DecodeSRGB ("Decode sRGB", Float) = 1
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
        }
        Cull Off
        ZWrite Off
        ZTest Always
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float _Layout;
            float _Stereo;
            float _FlipY;
            float _DecodeSRGB;

            struct appdata_t
            {
                float4 vertex : POSITION;
                float2 texcoord : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            v2f vert(appdata_t v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float2 uv = i.uv;
                if (_FlipY > 0.5) uv.y = 1.0 - uv.y;
                #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
                    int eye = unity_StereoEyeIndex;
                #else
                    int eye = 0;
                #endif

                if (_Stereo > 0.5)
                {
                    if (_Layout > 0.5 && _Layout < 1.5)
                    {
                        uv.x = uv.x * 0.5 + eye * 0.5;
                    }
                    else if (_Layout > 1.5)
                    {
                        uv.y = (eye == 0) ? (0.5 + uv.y * 0.5) : (uv.y * 0.5);
                    }
                }

                fixed4 c = tex2D(_MainTex, uv);
            #ifdef UNITY_COLORSPACE_GAMMA
                return c;
            #else
                // Composite/JPEG textures hold display-referred bytes in non-sRGB targets,
                // so they need an explicit decode; a VideoPlayer render texture is already
                // sRGB and must be left alone.
                if (_DecodeSRGB > 0.5) c.rgb = GammaToLinearSpace(c.rgb);
                return c;
            #endif
            }
            ENDCG
        }
    }
}
