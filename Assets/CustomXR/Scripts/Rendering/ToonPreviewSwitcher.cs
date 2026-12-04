using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace CustomXR.Rendering
{
    /// <summary>
    /// 运行时「风格化预览」开关：把场景里现有的 PBR 材质临时换成 <c>CustomXR/Toon/Genshin Lit</c>。
    ///
    /// 设计原则是**不改资产**——只替换 <see cref="Renderer.sharedMaterials"/> 上的运行时材质实例，
    /// 原始材质一个字节都没动，随时可以 Revert 回到 PBR，也能直接拿去真机里 A/B。
    ///
    /// 用法：
    /// - 挂在场景任意一个常驻物体上（本项目挂在 XR Origin 下），勾选 <c>applyOnStart</c> 即进 Play 就是卡通渲染
    /// - 真机里按手柄 **B / Y** 键，或编辑器里按 <c>toggleKey</c>（默认 T），即可 PBR ↔ Toon 来回切
    /// - 想永久切换再看 <see cref="Apply"/> / <see cref="Revert"/>
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("CustomXR/Rendering/Toon Preview Switcher")]
    public class ToonPreviewSwitcher : MonoBehaviour
    {
        [Header("Source")]
        [Tooltip("目标着色器。留空则运行时 Shader.Find 查找。")]
        [SerializeField] private Shader toonShader;

        [Tooltip("进入 Play 就自动套用卡通材质。")]
        [SerializeField] private bool applyOnStart = true;

        [Header("Filter")]
        [Tooltip("跳过半透明材质（渲染队列 > 2500）。")]
        [SerializeField] private bool skipTransparent = true;

        [Tooltip("名字里含这些关键字的材质不转换（水面、玻璃、手柄模型等）。")]
        [SerializeField] private string[] skipKeywords = { "Water", "Glass", "Controller", "Hand" };

        [Tooltip("这些 Layer 上的物体不转换。")]
        [SerializeField] private LayerMask excludeLayers;

        [Header("Outline")]
        [SerializeField] private bool outlineEnabled = true;
        [Tooltip("屏幕空间描边宽度（不是世界单位，远近粗细一致）。")]
        [SerializeField] private float outlineWidth = 0.0035f;
        [SerializeField] private Color outlineColor = new Color(0.16f, 0.14f, 0.22f, 1f);

        [Header("Shadow")]
        [Range(0f, 1f)] [SerializeField] private float shadowThreshold = 0.40f;
        [Range(0.001f, 0.5f)] [SerializeField] private float shadowSmooth = 0.04f;
        [SerializeField] private Color shadowTint = new Color(0.66f, 0.72f, 0.96f, 1f);
        [SerializeField] private Color ambientColor = new Color(0.52f, 0.60f, 0.74f, 1f);
        [Range(0f, 2f)] [SerializeField] private float shadowBrightness = 1.35f;
        [Range(0f, 3f)] [SerializeField] private float litIntensity = 1.0f;
        [Tooltip("贴图饱和度。PBR 贴图普遍偏灰，卡通化需要提一点。")]
        [Range(0f, 2f)] [SerializeField] private float saturation = 1.25f;
        [Tooltip("贴图 gamma（<1 提亮暗部，1 为不处理）。")]
        [Range(0.5f, 1.5f)] [SerializeField] private float albedoGamma = 0.93f;

        [Header("Normal Map")]
        [Tooltip("是否沿用模型自带的法线贴图（强度按 glTF 的 scale 走）。")]
        [SerializeField] private bool useNormalMap = true;
        [Range(0f, 2f)] [SerializeField] private float normalScaleMultiplier = 1f;

        [Header("Toggle")]
        [SerializeField] private bool enableToggle = true;
        [SerializeField] private KeyCode toggleKey = KeyCode.T;
        [Tooltip("手柄 B / Y 键切换（左、右手柄都监听）。")]
        [SerializeField] private bool xrToggleWithSecondaryButton = true;

        private const string ToonShaderName = "CustomXR/Toon/Genshin Lit";

        private readonly Dictionary<Material, Material> _toonBySource = new Dictionary<Material, Material>();
        private readonly List<Renderer> _renderers = new List<Renderer>();
        private readonly List<Material[]> _originalMaterials = new List<Material[]>();
        private readonly List<Material[]> _toonMaterials = new List<Material[]>();

        private bool _built;
        private bool _isToon;
        private bool _secondaryButtonHeld;

        public bool IsToon => _isToon;

        private void Awake()
        {
            if (toonShader == null)
            {
                toonShader = Shader.Find(ToonShaderName);
            }

            if (toonShader == null || !toonShader.isSupported)
            {
                Debug.LogWarning($"[ToonPreview] 找不到可用着色器 {ToonShaderName}，跳过。");
                enabled = false;
                return;
            }

            if (applyOnStart)
            {
                Apply();
            }
        }

        private void Update()
        {
            if (!enableToggle || !_built)
            {
                return;
            }

#if ENABLE_LEGACY_INPUT_MANAGER
            if (Input.GetKeyDown(toggleKey))
            {
                Toggle();
            }
#endif
#if ENABLE_INPUT_SYSTEM
            // 本工程只启用了新 Input System，没有 ENABLE_LEGACY_INPUT_MANAGER
            if (Keyboard.current != null && TryMapKey(toggleKey, out var key) &&
                Keyboard.current[key].wasPressedThisFrame)
            {
                Toggle();
            }
#endif
            if (xrToggleWithSecondaryButton && PollSecondaryButtonDown())
            {
                Toggle();
            }
        }

        /// <summary>把 KeyCode 映射到新 Input System 的 Key（枚举名基本一一对应）。</summary>
#if ENABLE_INPUT_SYSTEM
        private static bool TryMapKey(KeyCode keyCode, out UnityEngine.InputSystem.Key key)
        {
            return System.Enum.TryParse(keyCode.ToString(), out key);
        }
#endif

        private bool PollSecondaryButtonDown()        {
            bool down = XRButtonDown(XRNode.LeftHand) || XRButtonDown(XRNode.RightHand);
            // 只在"按下瞬间"触发一次，避免长按反复翻转
            bool pressed = down;
            bool trigger = pressed && !_secondaryButtonHeld;
            _secondaryButtonHeld = pressed;
            return trigger;
        }

        private static bool XRButtonDown(XRNode node)
        {
            var device = InputDevices.GetDeviceAtXRNode(node);
            if (!device.isValid)
            {
                return false;
            }

            return device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.secondaryButton, out bool pressed) && pressed;
        }

        public void Toggle()
        {
            if (!_built)
            {
                return;
            }

            if (_isToon)
            {
                Revert();
            }
            else
            {
                ApplyToRenderers();
            }

            Debug.Log($"[ToonPreview] 风格化渲染 = {(_isToon ? "ON" : "OFF")}");
        }

        /// <summary>套用卡通材质（可重复调用）。</summary>
        public void Apply()
        {
            if (_built)
            {
                if (!_isToon)
                {
                    ApplyToRenderers();
                }

                return;
            }

            CollectRenderers();
            if (_renderers.Count == 0)
            {
                return;
            }

            _built = true;
            ApplyToRenderers();
        }

        /// <summary>恢复成场景原本的 PBR 材质。</summary>
        public void Revert()
        {
            if (!_built || !_isToon)
            {
                return;
            }

            for (int i = 0; i < _renderers.Count; i++)
            {
                var renderer = _renderers[i];
                if (renderer != null)
                {
                    renderer.sharedMaterials = _originalMaterials[i];
                }
            }

            _isToon = false;
        }

        private void CollectRenderers()
        {
            _renderers.Clear();
            _originalMaterials.Clear();
            _toonMaterials.Clear();
            _toonBySource.Clear();

            var scene = gameObject.scene;
            var roots = scene.IsValid() ? scene.GetRootGameObjects() : null;
            var candidates = new List<Renderer>();
            if (roots != null)
            {
                for (int i = 0; i < roots.Length; i++)
                {
                    AppendCandidateRenderers(roots[i], candidates);
                }
            }
            else
            {
                AppendCandidateRenderers(gameObject, candidates);
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                var renderer = candidates[i];
                if (renderer == null || !renderer.enabled || renderer.sharedMaterials.Length == 0)
                {
                    continue;
                }

                if (excludeLayers.value != 0 && (excludeLayers.value & (1 << renderer.gameObject.layer)) != 0)
                {
                    continue;
                }

                var source = renderer.sharedMaterials;
                var converted = new Material[source.Length];
                var changed = false;

                for (int m = 0; m < source.Length; m++)
                {
                    var mat = source[m];
                    if (mat == null || ShouldSkip(mat))
                    {
                        converted[m] = mat;
                        continue;
                    }

                    if (!_toonBySource.TryGetValue(mat, out var toonMaterial))
                    {
                        toonMaterial = BuildToonMaterial(mat);
                        _toonBySource.Add(mat, toonMaterial);
                    }

                    converted[m] = toonMaterial;
                    changed = true;
                }

                if (!changed)
                {
                    continue;
                }

                _renderers.Add(renderer);
                _originalMaterials.Add(source);
                _toonMaterials.Add(converted);
            }
        }

        /// <summary>
        /// 收集网格渲染器。必须用基类 Renderer 才能同时拿到 SkinnedMeshRenderer——
        /// 场景里的老板就是蒙皮网格，只收 MeshRenderer 会把他漏在 PBR 里。
        /// 粒子/拖尾/线/精灵不是实体网格，跳过。
        /// </summary>
        private static void AppendCandidateRenderers(GameObject root, List<Renderer> output)
        {
            var all = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < all.Length; i++)
            {
                var renderer = all[i];
                if (renderer is MeshRenderer || renderer is SkinnedMeshRenderer)
                {
                    output.Add(renderer);
                }
            }
        }

        private void ApplyToRenderers()        {
            for (int i = 0; i < _renderers.Count; i++)
            {
                var renderer = _renderers[i];
                if (renderer != null)
                {
                    renderer.sharedMaterials = _toonMaterials[i];
                }
            }

            _isToon = true;
        }

        private bool ShouldSkip(Material mat)
        {
            if (mat.shader == null)
            {
                return true;
            }

            // 已经是卡通材质就别重复包一层
            if (mat.shader == toonShader || mat.shader.name == ToonShaderName)
            {
                return true;
            }

            if (skipTransparent && mat.renderQueue > 2500)
            {
                return true;
            }

            var name = mat.name ?? string.Empty;
            for (int i = 0; i < skipKeywords.Length; i++)
            {
                var keyword = skipKeywords[i];
                if (!string.IsNullOrEmpty(keyword) &&
                    name.IndexOf(keyword, System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 从源材质（glTFast 的 Shader Graph 或 URP/Lit）抽取基础贴图、颜色、法线、剔除模式，
        /// 生成一个使用卡通着色器的材质实例。
        /// </summary>
        private Material BuildToonMaterial(Material src)
        {
            var mat = new Material(toonShader) { name = src.name + " (Toon)" };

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
            // URP/Lit：_BaseMap / _BaseColor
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

            // 剔除模式：场景里 22/35 个材质是双面，照抄否则薄片建筑会漏底
            if (src.HasProperty("_Cull"))
            {
                mat.SetFloat("_Cull", src.GetFloat("_Cull"));
            }

            // 法线贴图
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

            bool hasNormal = normalMap != null;
            if (hasNormal)
            {
                mat.SetTexture("_NormalMap", normalMap);
                mat.SetFloat("_NormalScale", normalScale * normalScaleMultiplier);
                mat.EnableKeyword("_NORMALMAP");
            }
            else
            {
                mat.DisableKeyword("_NORMALMAP");
            }

            // 描边
            mat.SetFloat("_OutlineWidth", outlineEnabled ? outlineWidth : 0f);
            mat.SetColor("_OutlineColor", outlineColor);

            // 明暗
            mat.SetFloat("_ShadowThreshold", shadowThreshold);
            mat.SetFloat("_ShadowSmooth", shadowSmooth);
            mat.SetColor("_ShadowTint", shadowTint);
            mat.SetColor("_AmbientColor", ambientColor);
            mat.SetFloat("_ShadowBrightness", shadowBrightness);
            mat.SetFloat("_LitIntensity", litIntensity);
            mat.SetFloat("_Saturation", saturation);
            mat.SetFloat("_AlbedoGamma", albedoGamma);

            mat.enableInstancing = true;
            return mat;
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            // 运行时改了参数就热更一把，方便边看边调
            if (!Application.isPlaying || !_isToon)
            {
                return;
            }

            foreach (var kv in _toonBySource)
            {
                var mat = kv.Value;
                if (mat == null)
                {
                    continue;
                }

                mat.SetFloat("_ShadowThreshold", shadowThreshold);
                mat.SetFloat("_ShadowSmooth", shadowSmooth);
                mat.SetColor("_ShadowTint", shadowTint);
                mat.SetColor("_AmbientColor", ambientColor);
                mat.SetFloat("_ShadowBrightness", shadowBrightness);
                mat.SetFloat("_LitIntensity", litIntensity);
                mat.SetFloat("_Saturation", saturation);
                mat.SetFloat("_AlbedoGamma", albedoGamma);
                mat.SetFloat("_OutlineWidth", outlineEnabled ? outlineWidth : 0f);
                mat.SetColor("_OutlineColor", outlineColor);
            }
        }
#endif
    }
}
