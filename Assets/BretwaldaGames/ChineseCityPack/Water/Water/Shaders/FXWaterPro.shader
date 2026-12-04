// Upgrade NOTE: replaced 'mul(UNITY_MATRIX_MVP,*)' with 'UnityObjectToClipPos(*)'

// Upgrade NOTE: replaced '_Object2World' with 'unity_ObjectToWorld'

Shader "FX/Water" {
Properties {
	_WaveScale ("Wave scale", Range (0.02,0.15)) = 0.063
	_ReflDistort ("Reflection distort", Range (0,1.5)) = 0.44
	_RefrDistort ("Refraction distort", Range (0,1.5)) = 0.40
	_RefrColor ("Refraction color", COLOR)  = ( .34, .85, .92, 1)
	[NoScaleOffset] _Fresnel ("Fresnel (A) ", 2D) = "gray" {}
	[NoScaleOffset] _BumpMap ("Normalmap ", 2D) = "bump" {}
	WaveSpeed ("Wave speed (map1 x,y; map2 x,y)", Vector) = (19,9,-16,-7)
	[NoScaleOffset] 	_ReflectiveColor ("Reflective color (RGB) fresnel (A) ", 2D) = "" {}
	_HorizonColor ("Simple water horizon color", COLOR)  = ( .172, .463, .435, 1)
	[HideInInspector] _ReflectionTex ("Internal Reflection", 2D) = "" {}
	[HideInInspector] _RefractionTex ("Internal Refraction", 2D) = "" {}

	// --- 环境反射（固定 cubemap，不随视角漂移）---
	_EnvCube ("Environment reflection (Cube)", Cube) = "gray" {}
	_EnvIntensity ("Env reflection intensity", Range(0, 3)) = 1.0
	_EnvBlur ("Env reflection blur (mip, 0=sharp)", Range(0, 8)) = 1.5
	_EnvDistort ("Env reflection distort", Range(0, 1)) = 0.35

	// --- 水体本色与菲涅尔 ---
	_UsePlanarReflection ("Use planar reflection (0=static env, 1=realtime planar)", Range(0,1)) = 0
	_DeepColor ("Deep water color", COLOR) = (0.045, 0.10, 0.12, 1)
	_FresnelPower ("Fresnel power", Range(0.5, 12)) = 4.0
	_FresnelStrength ("Fresnel strength", Range(0, 2)) = 1.15
	_ReflMinDistance ("Reflection fade start (m)", Float) = 0.0
	_ReflMaxDistance ("Reflection fade end (m)", Float) = 400.0
}


// -----------------------------------------------------------
// Fragment program cards


Subshader {
	Tags { "WaterMode"="Refractive" "RenderType"="Opaque" }
	Pass {
CGPROGRAM
#pragma vertex vert
#pragma fragment frag
#pragma multi_compile_fog
#pragma multi_compile WATER_REFRACTIVE WATER_REFLECTIVE WATER_SIMPLE

#if defined (WATER_REFLECTIVE) || defined (WATER_REFRACTIVE)
#define HAS_REFLECTION 1
#endif
#if defined (WATER_REFRACTIVE)
#define HAS_REFRACTION 1
#endif


#include "UnityCG.cginc"

uniform float4 _WaveScale4;
uniform float4 _WaveOffset;

#if HAS_REFLECTION
uniform float _ReflDistort;
#endif
#if HAS_REFRACTION
uniform float _RefrDistort;
#endif

struct appdata {
	float4 vertex : POSITION;
	float3 normal : NORMAL;
	UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct v2f {
	float4 pos : SV_POSITION;
	#if defined(HAS_REFLECTION) || defined(HAS_REFRACTION)
		float4 ref : TEXCOORD0;
		float2 bumpuv0 : TEXCOORD1;
		float2 bumpuv1 : TEXCOORD2;
		float3 viewDir : TEXCOORD3;
	#else
		float2 bumpuv0 : TEXCOORD0;
		float2 bumpuv1 : TEXCOORD1;
		float3 viewDir : TEXCOORD2;
	#endif
	float3 normalWS : TEXCOORD5;
	float3 viewDirWS : TEXCOORD6;
	float3 posWS : TEXCOORD7;
	UNITY_FOG_COORDS(4)
	UNITY_VERTEX_OUTPUT_STEREO
};

v2f vert(appdata v)
{
	v2f o;
	UNITY_SETUP_INSTANCE_ID(v);
	UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
	o.pos = UnityObjectToClipPos (v.vertex);
	

	// scroll bump waves
	float4 temp;
	float4 wpos = mul (unity_ObjectToWorld, v.vertex);
	temp.xyzw = wpos.xzxz * _WaveScale4 + _WaveOffset;
	o.bumpuv0 = temp.xy;
	o.bumpuv1 = temp.wz;
	
	// object space view direction (will normalize per pixel)
	o.viewDir.xzy = WorldSpaceViewDir(v.vertex);

	o.normalWS = UnityObjectToWorldNormal(v.normal);
	o.viewDirWS = WorldSpaceViewDir(v.vertex);
	o.posWS = mul(unity_ObjectToWorld, v.vertex).xyz;
	
	#if defined(HAS_REFLECTION) || defined(HAS_REFRACTION)
	o.ref = ComputeScreenPos(o.pos);
	#endif

	UNITY_TRANSFER_FOG(o,o.pos);
	return o;
}

#if defined (WATER_REFLECTIVE) || defined (WATER_REFRACTIVE)
sampler2D _ReflectionTex;
UNITY_DECLARE_TEXCUBE(_EnvCube);
uniform float _EnvIntensity;
uniform float _EnvBlur;
uniform float _EnvDistort;
uniform float _UsePlanarReflection;
#endif
#if defined (WATER_REFLECTIVE)
uniform float4 _DeepColor;
uniform float _FresnelPower;
uniform float _FresnelStrength;
uniform float _ReflMinDistance;
uniform float _ReflMaxDistance;
#endif
#if defined (WATER_REFLECTIVE) || defined (WATER_SIMPLE)
sampler2D _ReflectiveColor;
#endif
#if defined (WATER_REFRACTIVE)
sampler2D _Fresnel;
sampler2D _RefractionTex;
uniform float4 _RefrColor;
#endif
#if defined (WATER_SIMPLE)
uniform float4 _HorizonColor;
#endif
sampler2D _BumpMap;

half4 frag( v2f i ) : SV_Target
{
	UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
	i.viewDir = normalize(i.viewDir);
	
	// combine two scrolling bumpmaps into one
	half3 bump1 = UnpackNormal(tex2D( _BumpMap, i.bumpuv0 )).rgb;
	half3 bump2 = UnpackNormal(tex2D( _BumpMap, i.bumpuv1 )).rgb;
	half3 bump = (bump1 + bump2) * 0.5;
	
	// fresnel factor
	half fresnelFac = dot( i.viewDir, bump );
	
	// perturb reflection/refraction UVs by bumpmap, and lookup colors
	
	// 世界空间法线 / 视线方向（二者都只与水面主法线有关，不受相机位置影响）
	float3 nWS = normalize(i.normalWS);
	float3 vWS = normalize(i.viewDirWS);

	#if HAS_REFLECTION
	// 两种反射来源：
	//   0 = 固定环境 cubemap（静态，不随视角漂移，但只能给出环境带）
	//   1 = 实时平面反射（水面之上的桥、房屋、岸线都会被真正镜像到水里）
	half4 refl;
	if (_UsePlanarReflection > 0.5)
	{
		float4 uv1 = i.ref;
		// 波纹扰动：乘 w 让偏移在屏幕空间保持恒定，不会随距离衰减
		uv1.xy += float2(bump.x, bump.y) * _ReflDistort * uv1.w;
		refl = tex2Dproj(_ReflectionTex, UNITY_PROJ_COORD(uv1));
	}
	else
	{
		// 反射方向只由「水面法线 + 视线朝向」决定，与相机位移无关，
		// 所以走动/平移时倒影钉在环境上不会整体滑动；双目也天然一致。
		// 水面是水平的，用世界 XZ 分量近似切线空间，把波纹法线揉进主法线。
		float3 nPert = normalize(nWS + float3(bump.x, 0.0, bump.y) * _EnvDistort);
		float3 reflDir = reflect(-vWS, nPert);
		reflDir.y = max(reflDir.y, 0.0);           // 水面以下没有环境，钳到上半球
		refl = UNITY_SAMPLE_TEXCUBE_LOD(_EnvCube, reflDir, _EnvBlur) * _EnvIntensity;
	}
	#endif
	#if HAS_REFRACTION
	float4 uv2 = i.ref; uv2.xy -= bump * _RefrDistort;
	half4 refr = tex2Dproj( _RefractionTex, UNITY_PROJ_COORD(uv2) ) * _RefrColor;
	#endif
	
	// final color is between refracted and reflected based on fresnel
	half4 color;
	
	#if defined(WATER_REFRACTIVE)
	half fresnel = UNITY_SAMPLE_1CHANNEL( _Fresnel, float2(fresnelFac,fresnelFac) );
	color = lerp( refr, refl, fresnel );
	#endif
	
	#if defined(WATER_REFLECTIVE)
	// 真正的 Schlick 菲涅尔：平视时几乎全反射（看得到桥/房屋倒影），
	// 俯视时趋于水体本色。旧实现用 _ReflectiveColor 的 alpha 当权重，
	// 在这个模型上恒接近 0，导致倒影从来没显示出来。
	half NdotV = saturate(dot(nWS, vWS));
	half fres  = pow(saturate(1.0 - NdotV), max(_FresnelPower, 0.5));
	half kRefl = saturate(fres * _FresnelStrength);

	// 远处（接近地平线）轻微收敛，避免出现一条生硬的镜像带
	float camDist = distance(i.posWS, _WorldSpaceCameraPos);
	half farFade = saturate((camDist - _ReflMinDistance) / max(_ReflMaxDistance - _ReflMinDistance, 1.0));
	kRefl *= (1.0 - farFade * 0.45);

	color.rgb = lerp(_DeepColor.rgb, refl.rgb, kRefl);
	color.a = 1.0;
	#endif
	
	#if defined(WATER_SIMPLE)
	half4 water = tex2D( _ReflectiveColor, float2(fresnelFac,fresnelFac) );
	color.rgb = lerp( water.rgb, _HorizonColor.rgb, water.a );
	color.a = _HorizonColor.a;
	#endif

	UNITY_APPLY_FOG(i.fogCoord, color);
	return color;
}
ENDCG

	}
}

}
