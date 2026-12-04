using UnityEngine;

namespace CustomXR.Rendering
{
    /// <summary>
    /// 风格化渲染的统一参数资产。批量转换材质、批量重刷参数都读这里，
    /// 改一次全局生效，不用逐个去点 35 个材质。
    /// </summary>
    [CreateAssetMenu(fileName = "ToonLook", menuName = "CustomXR/Toon Look Settings")]
    public class ToonLookSettings : ScriptableObject
    {
        public const string DefaultAssetPath = "Assets/CustomXR/Materials/Toon/ToonLook.asset";
        public const string ShaderName = "CustomXR/Toon/Genshin Lit";

        [Header("Shader")]
        public Shader shader;

        [Header("明暗")]
        [Range(0f, 1f)] public float shadowThreshold = 0.40f;
        [Range(0.001f, 0.5f)] public float shadowSmooth = 0.04f;
        public Color shadowTint = new Color(0.66f, 0.72f, 0.96f, 1f);
        public Color ambientColor = new Color(0.52f, 0.60f, 0.74f, 1f);
        [Range(0f, 2f)] public float shadowBrightness = 1.35f;
        [Range(0f, 3f)] public float litIntensity = 1.0f;

        [Header("贴图校正")]
        [Range(0f, 2f)] public float saturation = 1.25f;
        [Range(0.5f, 1.5f)] public float albedoGamma = 0.93f;

        [Header("描边")]
        public bool outlineEnabled = true;
        [Range(0f, 0.02f)] public float outlineWidth = 0.0035f;
        public Color outlineColor = new Color(0.16f, 0.14f, 0.22f, 1f);

        [Header("法线 / 高光 / 边缘光")]
        public bool useNormalMap = true;
        [Range(0f, 2f)] public float normalScaleMultiplier = 1f;
        [Range(0f, 3f)] public float specIntensity = 0.25f;
        [Range(0f, 3f)] public float rimIntensity = 0.35f;

        public Shader ResolveShader()
        {
            return shader != null ? shader : Shader.Find(ShaderName);
        }

        /// <summary>把"看相"参数刷到一个材质上（不动贴图、颜色、剔除模式这些逐材质的东西）。</summary>
        public void ApplyLook(Material target)
        {
            if (target == null)
            {
                return;
            }

            target.SetFloat("_ShadowThreshold", shadowThreshold);
            target.SetFloat("_ShadowSmooth", shadowSmooth);
            target.SetColor("_ShadowTint", shadowTint);
            target.SetColor("_AmbientColor", ambientColor);
            target.SetFloat("_ShadowBrightness", shadowBrightness);
            target.SetFloat("_LitIntensity", litIntensity);
            target.SetFloat("_Saturation", saturation);
            target.SetFloat("_AlbedoGamma", albedoGamma);
            target.SetFloat("_OutlineWidth", outlineEnabled ? outlineWidth : 0f);
            target.SetColor("_OutlineColor", outlineColor);
            target.SetFloat("_SpecIntensity", specIntensity);
            target.SetFloat("_RimIntensity", rimIntensity);
        }

        /// <summary>
        /// 从源材质（glTFast Shader Graph 或 URP/Lit）抽贴图、颜色、法线、剔除模式，
        /// 生成一个卡通材质。名字相同则覆盖内容，方便重复转换。
        /// </summary>
        public Material Convert(Material src)
        {
            var toonShader = ResolveShader();
            if (src == null || toonShader == null)
            {
                return null;
            }

            var mat = new Material(toonShader) { name = src.name + "_Toon" };

            Texture baseMap = null;
            Vector4 st = new Vector4(1f, 1f, 0f, 0f);
            Color baseColor = Color.white;

            // glTFast：baseColorTexture / baseColorTexture_ST / baseColorFactor
            if (src.HasProperty("baseColorTexture"))
            {
                baseMap = src.GetTexture("baseColorTexture");
                if (src.HasProperty("baseColorTexture_ST"))
                {
                    st = src.GetVector("baseColorTexture_ST");
                }

                if (src.HasProperty("baseColorFactor"))
                {
                    baseColor = src.GetColor("baseColorFactor");
                }
            }
            else if (src.HasProperty("_BaseMap"))
            {
                baseMap = src.GetTexture("_BaseMap");
                if (src.HasProperty("_BaseMap_ST"))
                {
                    st = src.GetVector("_BaseMap_ST");
                }

                if (src.HasProperty("_BaseColor"))
                {
                    baseColor = src.GetColor("_BaseColor");
                }
            }

            mat.SetTexture("_BaseMap", baseMap);
            mat.SetVector("_BaseMap_ST", st);
            mat.SetColor("_BaseColor", baseColor);

            // 双面 / 单面照抄，否则薄板建筑会漏底
            if (src.HasProperty("_Cull"))
            {
                mat.SetFloat("_Cull", src.GetFloat("_Cull"));
            }

            Texture normalMap = null;
            float normalScale = 1f;
            if (useNormalMap)
            {
                if (src.HasProperty("normalTexture"))
                {
                    normalMap = src.GetTexture("normalTexture");
                    if (src.HasProperty("normalTexture_scale"))
                    {
                        normalScale = Mathf.Clamp(src.GetFloat("normalTexture_scale"), 0f, 2f);
                    }
                }
                else if (src.HasProperty("_BumpMap"))
                {
                    normalMap = src.GetTexture("_BumpMap");
                    if (src.HasProperty("_BumpScale"))
                    {
                        normalScale = Mathf.Clamp(src.GetFloat("_BumpScale"), 0f, 2f);
                    }
                }
            }

            if (normalMap != null)
            {
                mat.SetTexture("_NormalMap", normalMap);
                mat.SetFloat("_NormalScale", normalScale * normalScaleMultiplier);
                mat.EnableKeyword("_NORMALMAP");
            }

            ApplyLook(mat);
            mat.enableInstancing = true;
            return mat;
        }
    }
}
