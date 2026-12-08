Shader "CustomXR/UI/PaintingDissolve"
{
    Properties
    {
        [PerRendererData] _MainTex ("Iron Ox Painting", 2D) = "white" {}
        _SecondTex ("Xiangzi Bridge Painting", 2D) = "white" {}
        _NoiseTex ("Ink Noise", 2D) = "gray" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _Progress ("Dissolve Progress", Range(0,1)) = 0
        _Softness ("Ink Softness", Range(0.005,0.4)) = 0.13
        _NoiseScale ("Noise Scale", Float) = 2.4
        _EdgeColor ("Ink Edge Color", Color) = (0.14,0.10,0.07,1)
        _EdgeWidth ("Ink Edge Width", Range(0,0.3)) = 0.09
        _EdgeStrength ("Ink Edge Strength", Range(0,1)) = 0.85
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
                // Single-Pass Instanced 必须带这个，否则两只眼都用 eye 0 的矩阵，
                // 画面在左右眼里位置不一致（看起来像重影/错位）。
                UNITY_VERTEX_OUTPUT_STEREO
            };

            sampler2D _MainTex;
            sampler2D _SecondTex;
            sampler2D _NoiseTex;

            fixed4 _Color;
            fixed4 _EdgeColor;
            float _Progress;
            float _Softness;
            float _NoiseScale;
            float _EdgeWidth;
            float _EdgeStrength;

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

                float2 nuv = i.uv * _NoiseScale;
                float nLow = tex2D(_NoiseTex, nuv).r;
                float nHigh = tex2D(_NoiseTex, nuv * 2.7 + float2(0.31, 0.17)).r;
                float noise = nLow * 0.65 + nHigh * 0.35;

                // 宣纸底很亮（R≈0.9），直接拿噪声当阈值时整幅画的 field 都挤在 0.7~1.0，
                // 前 60% 的进度看不出任何变化。这里把噪声拉开，再叠一层径向权重，
                // 让墨迹从中心向四周洇开，进度 0→1 能均匀扫过 0~1。
                float inkNoise = saturate((noise - 0.62) * 2.9);
                float2 centered = i.uv - 0.5;
                float radius = length(centered) * 1.15;
                float field = saturate(inkNoise * 0.72 + radius * 0.55);

                // 让 p 的两端越过 field 的全部范围：
                // 进度 0 时 p=-0.15（field 全在阈值之上 → 全铁牛），
                // 进度 1 时 p=1.15（field 全在阈值之下 → 全湘子桥）。
                float p = _Progress * 1.30 - 0.15;

                // 注意方向：_Progress = 0 必须全是铁牛，= 1 才是湘子桥。
                // field 是噪声阈值，progress 从 0 爬到 1 时逐块越过阈值，
                // 所以要「field 低于 progress 才换成第二张」，取反。
                float mask = 1.0 - smoothstep(p - _Softness, p + _Softness, field);

                fixed4 ironOx = tex2D(_MainTex, i.uv);
                fixed4 bridge = tex2D(_SecondTex, i.uv);

                fixed4 col = lerp(ironOx, bridge, mask);

                float edge = 1.0 - smoothstep(0.0, _EdgeWidth, abs(field - p));
                col.rgb = lerp(col.rgb, _EdgeColor.rgb, edge * _EdgeStrength);
                col.a = lerp(ironOx.a, bridge.a, mask);

                return col * i.color;
            }
            ENDCG
        }
    }

    Fallback "UI/Default"
}
