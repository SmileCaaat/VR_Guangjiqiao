Shader "CustomXR/UI/PaperOverlay"
{
    Properties
    {
        _PaperTex ("Paper Grain", 2D) = "gray" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _Tiling ("Tiling", Vector) = (1,1,0,0)
        _PaperTint ("Paper Tint", Color) = (1,0.94,0.82,1)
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
        Lighting Off
        ZWrite Off
        ZTest Always
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                float4 color  : COLOR;
                float2 uv     : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos   : SV_POSITION;
                fixed4 color : COLOR;
                float2 uv    : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            sampler2D _PaperTex;
            fixed4 _Color;
            fixed4 _PaperTint;
            float4 _Tiling;

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color * _Color;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                float2 uv = i.uv * _Tiling.xy;
                fixed4 paper = tex2D(_PaperTex, uv);

                fixed3 grain = lerp(fixed3(1,1,1), paper.rgb * _PaperTint.rgb, 0.85);
                float fiber = saturate((paper.r - 0.45) * 2.2);

                fixed3 col = grain * (0.94 + fiber * 0.12);
                // 透明度只由 _Color.a 决定，方便按「5% 纸感」精确调参；
                // 纤维只影响颜色浓淡，不再额外乘 0.75 把浓度压暗。
                float a = i.color.a;

                return fixed4(col, a * paper.a);
            }
            ENDCG
        }
    }

    Fallback "UI/Default"
}
