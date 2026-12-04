// 明亮通透向的卡通（赛璐璐）着色器，面向 URP 17 / Unity 6。
// 设计取向：2 阶明暗 + 冷色阴影 + 硬边高光 + 边缘光 + 屏幕等宽描边。
// 只用主光，不吃点光源——卡通光照下多光源会产生脏的色阶跳变。
Shader "CustomXR/Toon/Genshin Lit"
{
    Properties
    {
        [MainTexture] _BaseMap("基础贴图", 2D) = "white" {}
        [MainColor] _BaseColor("基础色", Color) = (1, 1, 1, 1)
        [Enum(UnityEngine.Rendering.CullMode)] _Cull("剔除模式", Float) = 2

        [Toggle(_NORMALMAP)] _UseNormalMap("启用法线贴图", Float) = 0
        [Normal] _NormalMap("法线贴图", 2D) = "bump" {}
        _NormalScale("法线强度", Range(0, 2)) = 0.4

        [Header(Shadow)]
        _ShadowThreshold("明暗分界", Range(0, 1)) = 0.40
        _ShadowSmooth("分界柔和度", Range(0.001, 0.5)) = 0.04
        _ShadowTint("阴影色调", Color) = (0.66, 0.72, 0.96, 1)
        _ShadowBrightness("阴影亮度", Range(0, 2)) = 1.0
        _AmbientColor("环境色", Color) = (0.52, 0.60, 0.74, 1)
        _LitIntensity("受光强度", Range(0, 3)) = 1.15
        _Saturation("饱和度", Range(0, 2)) = 1.2
        _AlbedoGamma("贴图提亮(gamma)", Range(0.5, 1.5)) = 0.92

        [Header(Specular)]
        _SpecColor("高光色", Color) = (1, 1, 1, 1)
        _SpecPower("高光锐度", Range(1, 128)) = 40
        _SpecCut("高光阈值", Range(0, 1)) = 0.3
        _SpecSmooth("高光柔和度", Range(0.001, 0.5)) = 0.05
        _SpecIntensity("高光强度", Range(0, 3)) = 0.25

        [Header(Rim)]
        _RimColor("边缘光色", Color) = (1, 1, 1, 1)
        _RimPower("边缘光收窄", Range(1, 16)) = 6
        _RimIntensity("边缘光强度", Range(0, 3)) = 0.35

        [Header(Outline)]
        _OutlineColor("描边颜色", Color) = (0.16, 0.14, 0.22, 1)
        _OutlineWidth("描边宽度", Range(0, 0.02)) = 0.0035
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
        }
        LOD 200

        // ---------------- 描边：背面沿法线外扩 ----------------
        // 先画背面(外扩)，再画正常面盖上去，轮廓就剩一圈线。
        // 用视空间偏移而不是世界空间，保证远近粗细一致，也避免双目不一致。
        Pass
        {
            Name "Outline"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull Front
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex OutlineVert
            #pragma fragment OutlineFrag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float _Cull;
                half4 _BaseColor;
                half4 _ShadowTint;
                half4 _AmbientColor;
                half4 _SpecColor;
                half4 _RimColor;
                half4 _OutlineColor;
                half _NormalScale;
                half _ShadowThreshold;
                half _ShadowSmooth;
                half _ShadowBrightness;
                half _LitIntensity;
                half _Saturation;
                half _AlbedoGamma;
                half _SpecPower;
                half _SpecCut;
                half _SpecSmooth;
                half _SpecIntensity;
                half _RimPower;
                half _RimIntensity;
                half _OutlineWidth;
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
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings OutlineVert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);

                float3 positionVS = TransformWorldToView(positionWS);
                float3 normalVS = TransformWorldToViewDir(normalWS, true);

                // 视空间内按距离等比外扩 = 屏幕上恒定像素宽度
                float dist = max(0.001, -positionVS.z);
                positionVS.xy += normalVS.xy * _OutlineWidth * dist;

                output.positionCS = TransformWViewToHClip(positionVS);
                return output;
            }

            half4 OutlineFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                return _OutlineColor;
            }
            ENDHLSL
        }

        // ---------------- 主着色 ----------------
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull [_Cull]
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex ToonVert
            #pragma fragment ToonFrag

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #pragma shader_feature_local _NORMALMAP

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float _Cull;
                half4 _BaseColor;
                half4 _ShadowTint;
                half4 _AmbientColor;
                half4 _SpecColor;
                half4 _RimColor;
                half4 _OutlineColor;
                half _NormalScale;
                half _ShadowThreshold;
                half _ShadowSmooth;
                half _ShadowBrightness;
                half _LitIntensity;
                half _Saturation;
                half _AlbedoGamma;
                half _SpecPower;
                half _SpecCut;
                half _SpecSmooth;
                half _SpecIntensity;
                half _RimPower;
                half _RimIntensity;
                half _OutlineWidth;
            CBUFFER_END

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);
            TEXTURE2D(_NormalMap);
            SAMPLER(sampler_NormalMap);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
            #ifdef _NORMALMAP
                float4 tangentOS : TANGENT;
            #endif
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float3 normalWS : TEXCOORD2;
            #ifdef _NORMALMAP
                float4 tangentWS : TEXCOORD3;
            #endif
                float4 shadowCoord : TEXCOORD4;
                float fogFactor : TEXCOORD5;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings ToonVert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                VertexPositionInputs posInputs = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs normInputs = GetVertexNormalInputs(input.normalOS);

                output.positionCS = posInputs.positionCS;
                output.positionWS = posInputs.positionWS;
                output.normalWS = normInputs.normalWS;
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                output.shadowCoord = GetShadowCoord(posInputs);
                output.fogFactor = ComputeFogFactor(posInputs.positionCS.z);

            #ifdef _NORMALMAP
                output.tangentWS = float4(normInputs.tangentWS, input.tangentOS.w * GetOddNegativeScale());
            #endif
                return output;
            }

            half4 ToonFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                half4 baseSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv);
                half3 albedo = baseSample.rgb * _BaseColor.rgb;

                // 贴图校正：原本的 PBR 贴图偏灰偏闷，提饱和度 + 轻微抬暗部，才有卡通该有的通透
                half lum = dot(albedo, half3(0.2126h, 0.7152h, 0.0722h));
                albedo = clamp(lerp(lum.xxx, albedo, _Saturation), 0.0h, 1.0h);
                albedo = pow(albedo, _AlbedoGamma);

                float3 normalWS = normalize(input.normalWS);
            #ifdef _NORMALMAP
            {
                half3 normalTS = UnpackNormalScale(
                    SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, input.uv), _NormalScale);
                half3 bitangentWS = cross(normalWS, input.tangentWS.xyz) * input.tangentWS.w;
                normalWS = TransformTangentToWorld(normalTS,
                    half3x3(input.tangentWS.xyz, bitangentWS, normalWS));
                normalWS = NormalizeNormalPerPixel(normalWS);
            }
            #endif

                Light mainLight = GetMainLight(input.shadowCoord);

                // 光照明暗 = 朗伯 × 阴影衰减，再压成两阶
                half ndl = saturate(dot(normalWS, mainLight.direction));
                half lightTerm = ndl * mainLight.shadowAttenuation;
                half litMask = smoothstep(_ShadowThreshold - _ShadowSmooth,
                                         _ShadowThreshold + _ShadowSmooth, lightTerm);

                half3 ambient = _AmbientColor.rgb;

                // 受光面贴着原色本身（只提一点环境光）——乘过头会把木梁、石阶洗成惨白一片
                half3 litColor = albedo * (mainLight.color * _LitIntensity + ambient * 0.12);
                // 暗部：冷色 + 提亮，别让深色瓦片/屋脊压成死黑
                half3 shadeColor = albedo * _ShadowTint.rgb
                                   * (ambient * 0.55 + 0.30) * _ShadowBrightness;
                half3 color = lerp(shadeColor, litColor, litMask);

                // 硬边高光：阈值以上整块亮，像画上去的
                float3 viewDirWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                half3 halfDir = normalize(mainLight.direction + viewDirWS);
                half spec = pow(saturate(dot(normalWS, halfDir)), _SpecPower);
                spec = smoothstep(_SpecCut, min(_SpecCut + _SpecSmooth, 0.999), spec);
                color += _SpecColor.rgb * mainLight.color * _SpecIntensity * spec * litMask;

                // 边缘光：轮廓处提亮，制造通透感
                half fresnel = pow(1.0h - saturate(dot(normalWS, viewDirWS)), _RimPower);
                color += _RimColor.rgb * _RimIntensity * fresnel * (ndl * 0.5h + 0.5h);

                color = MixFog(color, input.fogFactor);
                return half4(color, 1.0h);
            }
            ENDHLSL
        }

        // ---------------- 投影 ----------------
        // 没有这个 pass 的话模型完全不投射阴影，地面上不会有那层干净的影子。
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float _Cull;
                half4 _BaseColor;
                half4 _ShadowTint;
                half4 _AmbientColor;
                half4 _SpecColor;
                half4 _RimColor;
                half4 _OutlineColor;
                half _NormalScale;
                half _ShadowThreshold;
                half _ShadowSmooth;
                half _ShadowBrightness;
                half _LitIntensity;
                half _Saturation;
                half _AlbedoGamma;
                half _SpecPower;
                half _SpecCut;
                half _SpecSmooth;
                half _SpecIntensity;
                half _RimPower;
                half _RimIntensity;
                half _OutlineWidth;
            CBUFFER_END

            float3 _LightDirection;
            float3 _LightPosition;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings ShadowVert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);

                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);

            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 lightDirectionWS = normalize(_LightPosition - positionWS);
            #else
                float3 lightDirectionWS = _LightDirection;
            #endif

                float4 positionCS = TransformWorldToHClip(
                    ApplyShadowBias(positionWS, normalWS, lightDirectionWS));

            #if UNITY_REVERSED_Z
                positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #else
                positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #endif

                output.positionCS = positionCS;
                return output;
            }

            half4 ShadowFrag(Varyings input) : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }

        // ---------------- 深度 / 法线预通道 ----------------
        // PC 管开了 Depth Texture 与 SSAO，缺这两个 pass 会没有深度、SSAO 出错。
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float _Cull;
                half4 _BaseColor;
                half4 _ShadowTint;
                half4 _AmbientColor;
                half4 _SpecColor;
                half4 _RimColor;
                half4 _OutlineColor;
                half _NormalScale;
                half _ShadowThreshold;
                half _ShadowSmooth;
                half _ShadowBrightness;
                half _LitIntensity;
                half _Saturation;
                half _AlbedoGamma;
                half _SpecPower;
                half _SpecCut;
                half _SpecSmooth;
                half _SpecIntensity;
                half _RimPower;
                half _RimIntensity;
                half _OutlineWidth;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings DepthVert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                return output;
            }

            half4 DepthFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                return input.positionCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex DnVert
            #pragma fragment DnFrag
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float _Cull;
                half4 _BaseColor;
                half4 _ShadowTint;
                half4 _AmbientColor;
                half4 _SpecColor;
                half4 _RimColor;
                half4 _OutlineColor;
                half _NormalScale;
                half _ShadowThreshold;
                half _ShadowSmooth;
                half _ShadowBrightness;
                half _LitIntensity;
                half _Saturation;
                half _AlbedoGamma;
                half _SpecPower;
                half _SpecCut;
                half _SpecSmooth;
                half _SpecIntensity;
                half _RimPower;
                half _RimIntensity;
                half _OutlineWidth;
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
                float3 normalWS : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings DnVert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                VertexPositionInputs posInputs = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = posInputs.positionCS;
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return output;
            }

            half4 DnFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

            #if defined(_GBUFFER_NORMALS_OCT)
                float3 normalWS = normalize(input.normalWS);
                float2 octNormalWS = PackNormalOctQuadEncode(normalWS);
                float2 remapped = saturate(octNormalWS * 0.5 + 0.5);
                half3 packed = PackFloat2To888(remapped);
                return half4(packed, 0.0);
            #else
                return half4(NormalizeNormalPerPixel(input.normalWS), 0.0);
            #endif
            }
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
