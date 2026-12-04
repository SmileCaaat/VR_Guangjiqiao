using System.Collections.Generic;
using CustomXR.Rendering;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace CustomXR.EditorTools
{
    /// <summary>
    /// 把场景/预制体里的 PBR 材质批量换成卡通材质，并保留一份对照表以便随时回滚。
    /// 生成的是独立 .mat 资产，不是运行时临时材质，所以预制体、后续新实例都能直接用。
    ///
    /// 菜单：Tools/CustomXR/Toon/
    ///   1. 场景材质批量转 Toon
    ///   2. 回滚为原始 PBR
    ///   3. 重刷外观参数到已有 Toon 材质（改完 ToonLook.asset 后点这个）
    /// </summary>
    public static class ToonMaterialConverter
    {
        private const string ToonDir = "Assets/CustomXR/Materials/Toon";
        private const string PrefabRoot = "Assets/CustomXR";

        /// <summary>这些关键字命中的材质不转换（水面、玻璃、手柄模型等）。</summary>
        private static readonly string[] SkipKeywords = { "Water", "Glass", "Controller", "Hand" };

        [MenuItem("Tools/CustomXR/Toon/1. 场景材质批量转 Toon", false, 1)]
        public static void ConvertScene()
        {
            if (!EditorUtility.DisplayDialog("转换为卡通材质",
                    "会为每个原始材质生成一个独立 .mat 到\n" + ToonDir +
                    "\n并把场景/预制体里的引用替换掉。\n原始材质资产不会被修改，可随时回滚。", "开始", "取消"))
            {
                return;
            }

            ConvertSceneCore();
        }

        /// <summary>不带确认框的版本，给脚本/自动化调用。</summary>
        public static void ConvertSceneNoDialog()
        {
            ConvertSceneCore();
        }

        private static void ConvertSceneCore()
        {
            var settings = LoadOrCreateSettings();
            var mapping = LoadOrCreateMapping();

            EnsureFolder(ToonDir);
            int converted = 0, assigned = 0, prefabChanged = 0;

            // ---------- 预制体先做 ----------
            // 先改预制体，场景里的实例会自动跟随，不会在场景里留下一堆材质覆盖
            var guids = AssetDatabase.FindAssets("t:Prefab", new[] { PrefabRoot });
            for (int i = 0; i < guids.Length; i++)
            {
                var path = AssetDatabase.GUIDToAssetPath(guids[i]);
                prefabChanged += ConvertPrefab(path, settings, mapping, ref converted);
            }

            // ---------- 场景 ----------
            // 再扫一遍场景，兜住"没走预制体、直接摆的裸物体"
            var scene = EditorSceneManager.GetActiveScene();
            var renderers = new List<Renderer>();
            foreach (var root in scene.GetRootGameObjects())
            {
                renderers.AddRange(root.GetComponentsInChildren<Renderer>(true));
            }

            for (int i = 0; i < renderers.Count; i++)
            {
                var renderer = renderers[i];
                if (!IsSupported(renderer))
                {
                    continue;
                }

                var mats = renderer.sharedMaterials;
                bool changed = false;
                for (int m = 0; m < mats.Length; m++)
                {
                    var src = mats[m];
                    if (!CanConvert(src, settings))
                    {
                        continue;
                    }

                    var toon = ResolveOrCreate(src, settings, mapping, ref converted);
                    if (toon == null)
                    {
                        continue;
                    }

                    mats[m] = toon;
                    changed = true;
                }

                if (changed)
                {
                    Undo.RecordObject(renderer, "Convert To Toon");
                    renderer.sharedMaterials = mats;
                    assigned++;
                }
            }

            EditorUtility.SetDirty(mapping);
            AssetDatabase.SaveAssets();
            SyncNormalKeywords();
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);

            Debug.Log($"[Toon] 转换完成：新建材质 {converted} 个，场景替换 {assigned} 个渲染器，预制体改动 {prefabChanged} 个。");
        }

        [MenuItem("Tools/CustomXR/Toon/2. 回滚为原始 PBR", false, 2)]
        public static void RevertScene()
        {
            var mapping = AssetDatabase.LoadAssetAtPath<ToonMaterialMapping>(ToonMaterialMapping.DefaultAssetPath);
            if (mapping == null)
            {
                EditorUtility.DisplayDialog("回滚", "找不到对照表，无法回滚。", "好");
                return;
            }

            int sceneCount = 0, prefabCount = 0;
            var scene = EditorSceneManager.GetActiveScene();
            foreach (var root in scene.GetRootGameObjects())
            {
                foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                {
                    if (RevertRenderer(renderer, mapping))
                    {
                        sceneCount++;
                    }
                }
            }

            var guids = AssetDatabase.FindAssets("t:Prefab", new[] { PrefabRoot });
            for (int i = 0; i < guids.Length; i++)
            {
                var path = AssetDatabase.GUIDToAssetPath(guids[i]);
                prefabCount += RevertPrefab(path, mapping);
            }

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Debug.Log($"[Toon] 已回滚：场景 {sceneCount} 个渲染器，预制体 {prefabCount} 个。");
        }

        [MenuItem("Tools/CustomXR/Toon/3. 重刷外观参数到已有 Toon 材质", false, 3)]
        public static void ReapplyLook()
        {
            var settings = LoadOrCreateSettings();
            var mapping = AssetDatabase.LoadAssetAtPath<ToonMaterialMapping>(ToonMaterialMapping.DefaultAssetPath);
            if (mapping == null)
            {
                return;
            }

            int count = 0;
            for (int i = 0; i < mapping.entries.Count; i++)
            {
                var toon = mapping.entries[i].toon;
                if (toon == null)
                {
                    continue;
                }

                settings.ApplyLook(toon);
                EditorUtility.SetDirty(toon);
                count++;
            }

            AssetDatabase.SaveAssets();
            Debug.Log($"[Toon] 已把外观参数刷到 {count} 个卡通材质。");
        }

        /// <summary>
        /// 同步法线贴图开关。新建材质资产时 Material.EnableKeyword 设的 shader_feature_local
        /// 关键字有时不会被写进资产，转换完统一补一次。
        /// </summary>
        public static void SyncNormalKeywords()
        {
            var guids = AssetDatabase.FindAssets("t:Material", new[] { ToonDir });
            int count = 0;
            for (int i = 0; i < guids.Length; i++)
            {
                var mat = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guids[i]));
                if (mat == null || mat.shader == null || mat.shader.name != ToonLookSettings.ShaderName)
                {
                    continue;
                }

                bool shouldEnable = mat.GetTexture("_NormalMap") != null;
                if (mat.IsKeywordEnabled("_NORMALMAP") == shouldEnable)
                {
                    continue;
                }

                if (shouldEnable)
                {
                    mat.EnableKeyword("_NORMALMAP");
                }
                else
                {
                    mat.DisableKeyword("_NORMALMAP");
                }

                EditorUtility.SetDirty(mat);
                count++;
            }

            AssetDatabase.SaveAssets();
            Debug.Log($"[Toon] 法线开关同步 {count} 个材质。");
        }

        // ---------------- 转换 ----------------
        private static int ConvertPrefab(string path, ToonLookSettings settings, ToonMaterialMapping mapping, ref int converted)
        {
            var root = PrefabUtility.LoadPrefabContents(path);
            bool changed = false;
            try
            {
                foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                {
                    if (!IsSupported(renderer))
                    {
                        continue;
                    }

                    var mats = renderer.sharedMaterials;
                    bool localChanged = false;
                    for (int m = 0; m < mats.Length; m++)
                    {
                        var src = mats[m];
                        if (!CanConvert(src, settings))
                        {
                            continue;
                        }

                        var toon = ResolveOrCreate(src, settings, mapping, ref converted);
                        if (toon == null)
                        {
                            continue;
                        }

                        mats[m] = toon;
                        localChanged = true;
                    }

                    if (localChanged)
                    {
                        renderer.sharedMaterials = mats;
                        changed = true;
                    }
                }

                if (changed)
                {
                    PrefabUtility.SaveAsPrefabAsset(root, path);
                }
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[Toon] 预制体 {path} 转换失败：{e.Message}");
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }

            return changed ? 1 : 0;
        }

        private static Material ResolveOrCreate(Material src, ToonLookSettings settings, ToonMaterialMapping mapping, ref int converted)
        {
            var toon = mapping.ToToon(src);
            if (toon != null)
            {
                return toon;
            }

            toon = CreateOrUpdateToonAsset(src, settings, mapping);
            if (toon != null)
            {
                converted++;
            }

            return toon;
        }

        private static Material CreateOrUpdateToonAsset(Material src, ToonLookSettings settings, ToonMaterialMapping mapping)
        {
            var fresh = settings.Convert(src);
            if (fresh == null)
            {
                return null;
            }

            var path = BuildAssetPath(src);
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);

            // 同名文件可能已被别的源材质占用（glTF 里很多材质没有名字），换个带序号的路径
            int suffix = 2;
            while (existing != null && mapping.ToPbr(existing) != null && mapping.ToPbr(existing) != src)
            {
                path = BuildAssetPath(src, suffix);
                existing = AssetDatabase.LoadAssetAtPath<Material>(path);
                suffix++;
            }

            if (existing != null)
            {
                // 覆盖内容而不是删了重建，避免打断已有引用
                EditorUtility.CopySerialized(fresh, existing);
                Object.DestroyImmediate(fresh, true);
                EditorUtility.SetDirty(existing);
                mapping.Set(src, existing);
                return existing;
            }

            AssetDatabase.CreateAsset(fresh, path);
            mapping.Set(src, fresh);
            return fresh;
        }

        /// <summary>
        /// 材质资产路径。glTF 生成的材质常常没有名字（name 为空），
        /// 这时用所在模型的文件名兜底，否则多个模型会挤到同一个 .mat 上。
        /// </summary>
        private static string BuildAssetPath(Material src, int suffix = 0)
        {
            var baseName = src.name;
            if (string.IsNullOrEmpty(baseName))
            {
                var modelPath = AssetDatabase.GetAssetPath(src);
                baseName = string.IsNullOrEmpty(modelPath)
                    ? "Material"
                    : System.IO.Path.GetFileNameWithoutExtension(modelPath) + "_Mat";
            }

            baseName = Sanitize(baseName);
            if (suffix > 1)
            {
                baseName += "_" + suffix;
            }

            return $"{ToonDir}/{baseName}_Toon.mat";
        }

        // ---------------- 回滚 ----------------

        private static int RevertPrefab(string path, ToonMaterialMapping mapping)
        {
            var root = PrefabUtility.LoadPrefabContents(path);
            bool changed = false;
            try
            {
                foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                {
                    if (RevertRenderer(renderer, mapping))
                    {
                        changed = true;
                    }
                }

                if (changed)
                {
                    PrefabUtility.SaveAsPrefabAsset(root, path);
                }
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[Toon] 预制体 {path} 回滚失败：{e.Message}");
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }

            return changed ? 1 : 0;
        }

        private static bool RevertRenderer(Renderer renderer, ToonMaterialMapping mapping)
        {
            var mats = renderer.sharedMaterials;
            bool changed = false;
            for (int m = 0; m < mats.Length; m++)
            {
                var pbr = ResolvePbr(mats[m], renderer, mapping);
                if (pbr != null)
                {
                    mats[m] = pbr;
                    changed = true;
                }
            }

            if (changed)
            {
                Undo.RecordObject(renderer, "Revert To PBR");
                renderer.sharedMaterials = mats;
            }

            return changed;
        }

        /// <summary>
        /// 找回某个卡通材质对应的原始 PBR。一个卡通材质可能对应多个源（同名材质被合并过），
        /// 这时优先选"和这个渲染器来自同一个模型文件"的那个，其次比贴图。
        /// </summary>
        private static Material ResolvePbr(Material toon, Renderer renderer, ToonMaterialMapping mapping)
        {
            if (toon == null)
            {
                return null;
            }

            Material first = null;
            int count = 0;
            string modelPath = GetModelPath(renderer);
            System.Collections.Generic.List<Material> candidates = null;

            for (int i = 0; i < mapping.entries.Count; i++)
            {
                var entry = mapping.entries[i];
                if (entry.toon != toon)
                {
                    continue;
                }

                count++;
                first ??= entry.pbr;
                candidates ??= new List<Material>();
                candidates.Add(entry.pbr);
            }

            if (count == 0)
            {
                return null;
            }

            if (count == 1)
            {
                return first;
            }

            if (!string.IsNullOrEmpty(modelPath))
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (AssetDatabase.GetAssetPath(candidates[i]) == modelPath)
                    {
                        return candidates[i];
                    }
                }
            }

            var texture = toon.HasProperty("_BaseMap") ? toon.GetTexture("_BaseMap") : null;
            if (texture != null)
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (GetBaseTexture(candidates[i]) == texture)
                    {
                        return candidates[i];
                    }
                }
            }

            return first;
        }

        private static string GetModelPath(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer skinned && skinned.sharedMesh != null)
            {
                return AssetDatabase.GetAssetPath(skinned.sharedMesh);
            }

            var filter = renderer.GetComponent<MeshFilter>();
            return filter != null && filter.sharedMesh != null
                ? AssetDatabase.GetAssetPath(filter.sharedMesh)
                : string.Empty;
        }

        private static Texture GetBaseTexture(Material mat)
        {
            if (mat.HasProperty("baseColorTexture"))
            {
                return mat.GetTexture("baseColorTexture");
            }

            return mat.HasProperty("_BaseMap") ? mat.GetTexture("_BaseMap") : null;
        }

        // ---------------- 公共 ----------------

        private static bool IsSupported(Renderer renderer)
        {
            return renderer is MeshRenderer || renderer is SkinnedMeshRenderer;
        }

        private static bool CanConvert(Material mat, ToonLookSettings settings)
        {
            if (mat == null || mat.shader == null)
            {
                return false;
            }

            var toonShader = settings.ResolveShader();
            if (toonShader == null || mat.shader == toonShader || mat.shader.name == ToonLookSettings.ShaderName)
            {
                return false;
            }

            // 半透明（水面、玻璃）没有实体轮廓，转过去只会破坏
            if (mat.renderQueue > 2500)
            {
                return false;
            }

            for (int i = 0; i < SkipKeywords.Length; i++)
            {
                if (mat.name.IndexOf(SkipKeywords[i], System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return false;
                }
            }

            return true;
        }

        private static string Sanitize(string name)
        {
            foreach (var c in System.IO.Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }

            return string.IsNullOrEmpty(name) ? "Material" : name;
        }

        private static ToonLookSettings LoadOrCreateSettings()
        {
            EnsureFolder(ToonDir);
            var settings = AssetDatabase.LoadAssetAtPath<ToonLookSettings>(ToonLookSettings.DefaultAssetPath);
            if (settings != null)
            {
                return settings;
            }

            settings = ScriptableObject.CreateInstance<ToonLookSettings>();
            settings.shader = Shader.Find(ToonLookSettings.ShaderName);
            AssetDatabase.CreateAsset(settings, ToonLookSettings.DefaultAssetPath);
            AssetDatabase.SaveAssets();
            return settings;
        }

        private static ToonMaterialMapping LoadOrCreateMapping()
        {
            EnsureFolder(ToonDir);
            var mapping = AssetDatabase.LoadAssetAtPath<ToonMaterialMapping>(ToonMaterialMapping.DefaultAssetPath);
            if (mapping != null)
            {
                return mapping;
            }

            mapping = ScriptableObject.CreateInstance<ToonMaterialMapping>();
            AssetDatabase.CreateAsset(mapping, ToonMaterialMapping.DefaultAssetPath);
            AssetDatabase.SaveAssets();
            return mapping;
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path))
            {
                return;
            }

            var parts = path.Split('/');
            var current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                var next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                {
                    AssetDatabase.CreateFolder(current, parts[i]);
                }

                current = next;
            }
        }
    }
}
