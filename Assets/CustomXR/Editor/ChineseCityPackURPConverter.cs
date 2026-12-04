// 把 BretwaldaGames/ChineseCityPack 这类 Built-in 管线资源包的材质批量转成 URP。
// 每次重新导入 .unitypackage 后材质会被覆盖回 Standard，跑一次本工具即可。
// 菜单：Tools/Chinese City Pack/Convert Materials to URP
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class ChineseCityPackURPConverter
{
    const string PACK_ROOT = "Assets/BretwaldaGames/ChineseCityPack";

    [MenuItem("Tools/Chinese City Pack/Convert Materials to URP")]
    public static void Convert()
    {
        var urpLit = Shader.Find("Universal Render Pipeline/Lit");
        var urpTerrain = Shader.Find("Universal Render Pipeline/Terrain/Lit");
        if (urpLit == null || urpTerrain == null)
        {
            Debug.LogError("[URP Converter] 找不到 URP 着色器，请确认工程使用 URP。");
            return;
        }

        var log = new StringBuilder();
        int converted = 0;

        foreach (var guid in AssetDatabase.FindAssets("t:Material", new[] { PACK_ROOT }))
        {
            var path = AssetDatabase.GUIDToAssetPath(guid);
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null || mat.shader == null) continue;

            var shaderName = mat.shader.name;
            if (shaderName.StartsWith("Universal Render Pipeline") ||
                shaderName == "FX/Water" ||          // 水面用脚本生成的 RT，保持原样
                shaderName == "Skybox/6 Sided")      // 天空盒在 URP 下正常
                continue;

            ConvertOne(mat, shaderName, urpLit, urpTerrain, log);
            converted++;
        }

        AssetDatabase.SaveAssets();
        Debug.Log($"[URP Converter] 转换 {converted} 个材质\n{log}");
    }

    static void ConvertOne(Material m, string shaderName, Shader urpLit, Shader urpTerrain, StringBuilder log)
    {
        Texture mainTex = null;
        Color color = Color.white;
        Texture bump = null;
        float bumpScale = 1f, metallic = 0f, smoothness = 0.5f, cutoff = 0.5f;
        int mode = 0;
        int queue = m.renderQueue;

        if (m.HasProperty("_MainTex")) mainTex = m.GetTexture("_MainTex");
        if (m.HasProperty("_Color")) color = m.GetColor("_Color");
        if (m.HasProperty("_BumpMap")) bump = m.GetTexture("_BumpMap");
        if (m.HasProperty("_BumpScale")) bumpScale = m.GetFloat("_BumpScale");
        if (m.HasProperty("_Metallic")) metallic = m.GetFloat("_Metallic");
        if (m.HasProperty("_Glossiness")) smoothness = m.GetFloat("_Glossiness");
        else if (m.HasProperty("_Shininess")) smoothness = m.GetFloat("_Shininess");
        if (m.HasProperty("_Cutoff")) cutoff = m.GetFloat("_Cutoff");
        if (m.HasProperty("_Mode")) mode = (int)m.GetFloat("_Mode");

        Texture emissionTex = m.HasProperty("_EmissionMap") ? m.GetTexture("_EmissionMap") : null;
        Color emissionColor = m.HasProperty("_EmissionColor") ? m.GetColor("_EmissionColor") : Color.black;

        bool isTerrain = shaderName.StartsWith("Nature/Terrain");
        bool isLeaf = shaderName.StartsWith("Nature/Tree");

        m.shader = isTerrain ? urpTerrain : urpLit;

        if (!isTerrain)
        {
            m.SetTexture("_BaseMap", mainTex);
            m.SetColor("_BaseColor", color);

            if (bump != null)
            {
                m.SetTexture("_BumpMap", bump);
                m.SetFloat("_BumpScale", bumpScale);
                m.EnableKeyword("_NORMALMAP");
            }

            m.SetFloat("_Metallic", metallic);
            m.SetFloat("_Smoothness", smoothness);

            // 关键：这批材质的 _EMISSION 关键字是残留，发光色其实是黑的。
            // 只有真的挂了发光贴图才开启，否则会把整个场景烧成白色。
            if (emissionTex != null)
            {
                m.SetTexture("_EmissionMap", emissionTex);
                m.SetColor("_EmissionColor", emissionColor.maxColorComponent > 0.001f ? emissionColor : Color.white);
                m.EnableKeyword("_EMISSION");
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            }
            else
            {
                m.SetColor("_EmissionColor", Color.black);
                m.DisableKeyword("_EMISSION");
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
            }

            bool transparent = mode >= 2 || queue >= 3000;
            bool cutout = isLeaf || mode == 1;
            if (isLeaf) transparent = false;

            if (transparent)
            {
                m.SetFloat("_Surface", 1f);
                m.SetFloat("_Blend", mode == 2 ? 1f : 0f);
                m.SetFloat("_SrcBlend", mode == 3 ? (float)UnityEngine.Rendering.BlendMode.One : (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                m.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                m.SetFloat("_ZWrite", 0f);
                m.SetFloat("_AlphaClip", 0f);
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                if (mode == 3) m.EnableKeyword("_ALPHAPREMULTIPLY_ON");
                m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            }
            else if (cutout)
            {
                m.SetFloat("_AlphaClip", 1f);
                m.SetFloat("_Cutoff", cutoff > 0f ? cutoff : 0.5f);
                m.EnableKeyword("_ALPHATEST_ON");
                m.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.SetFloat("_ZWrite", 1f);
                m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
            }
            else
            {
                m.SetFloat("_AlphaClip", 0f);
                m.SetFloat("_ZWrite", 1f);
                m.DisableKeyword("_ALPHATEST_ON");
                m.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Geometry;
            }

            // 树叶需要双面，否则树冠会变成实心方块
            if (isLeaf) m.SetFloat("_Cull", 0f);
        }

        EditorUtility.SetDirty(m);
        log.AppendLine($"  {m.name}: {shaderName} -> {m.shader.name} (queue {m.renderQueue})");
    }
}
