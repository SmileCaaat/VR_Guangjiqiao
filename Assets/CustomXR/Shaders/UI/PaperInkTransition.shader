Shader "CustomXR/UI/PaperInkTransition"
{
    Properties
    {
        _PaperTex ("Paper Grain", 2D) = "gray" {}
        _Color ("Ink Color", Color) = (0.04,0.035,0.03,1)
        _WarmColor ("Ink Rim Color", Color) = (0.42,0.30,0.16,1)
        _Progress ("Progress", Range(0,1)) = 0
        _Softness ("Ink Softness", Range(0.01,0.6)) = 0.24
        _NoiseScale ("Noise Scale", Float) = 2.1
        _Tiling ("Tiling", Float) = 1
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
            fixed4 _WarmColor;
            float _Progress;
            float _Softness;
            float _NoiseScale;
            float _Tiling;

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                float2 uv = i.uv * _Tiling;

                float n1 = tex2D(_PaperTex, uv * _NoiseScale).r;
                float n2 = tex2D(_PaperTex, uv * _NoiseScale * 2.3 + float2(0.37, 0.11)).r;
                float n3 = tex2D(_PaperTex, uv * _NoiseScale * 4.9 + float2(0.72, 0.43)).r;
                float noise = n1 * 0.58 + n2 * 0.29 + n3 * 0.13;

                // 宣纸本身很亮（R≈0.9），原样当阈值会让墨色几乎不显影。
                // 这里把 0.55 以下压成 0、0.94 以上拉成 1，暗处（纤维、褶皱、边缘）先吃墨。
                float inkNoise = saturate((noise - 0.55) * 2.4);

                float2 centered = i.uv - 0.5;
                float radius = length(centered) * 1.35;

                float field = inkNoise * 0.70 + radius * 0.55;
                float p = _Progress * 1.40 - 0.12;

                float mask = smoothstep(field - _Softness, field + _Softness, p);

                float rim = mask * (1.0 - mask) * 3.4;
                fixed3 col = lerp(_WarmColor.rgb, _Color.rgb, saturate(mask * 1.6));
                col = lerp(col, _Color.rgb, mask * mask);

                return fixed4(col, saturate(mask) * i.color.a);
            }
            ENDCG
        }
    }

    Fallback "UI/Default"
}
