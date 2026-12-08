using UnityEngine;
using UnityEngine.Rendering;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 让一个人物整体淡入 / 淡出。
    ///
    /// 做法：准备一份「透明版」材质（RealToon 打开 <c>N_F_TRANS_ON</c>、renderQueue 3000、_Opacity 可控），
    /// 需要淡的时候把渲染器换成它的实例，逐帧改 <c>_Opacity</c>；淡到 1 就换回原本的不透明材质，
    /// 避免整段都走透明排序（人物自遮挡会出穿插）。透明期间顺手关掉投影，不然会先出现一个实体影子。
    ///
    /// 为什么不用 <c>SetActive</c>：淡入是渐变，物体必须在场；只在开始前用 Awake 藏住即可。
    /// </summary>
    [DisallowMultipleComponent]
    public class CharacterFader : MonoBehaviour
    {
        [Tooltip("透明版材质源资产（RealToon，TRANSMODE 打开、renderQueue=3000）。留空则只做 0/1 硬切")]
        [SerializeField] Material transparentSource;
        [Tooltip("激活那一刻的透明度。演出角色建成 0，避免出场第一帧闪一下实体")]
        [Range(0f, 1f)]
        [SerializeField] float startAlpha = 1f;

        Renderer[] renderers;
        Material[][] originalMats;
        Material[][] fadeMats;
        ShadowCastingMode[] shadowModes;

        public float Alpha { get; private set; } = 1f;
        public bool IsTransparent { get; private set; }

        void Awake()
        {
            Cache();
            SetAlpha(startAlpha);
        }

        void Cache()
        {
            if (renderers != null) return;

            renderers = GetComponentsInChildren<Renderer>(true);
            originalMats = new Material[renderers.Length][];
            fadeMats = new Material[renderers.Length][];
            shadowModes = new ShadowCastingMode[renderers.Length];

            for (int i = 0; i < renderers.Length; i++)
            {
                originalMats[i] = renderers[i].sharedMaterials;
                shadowModes[i] = renderers[i].shadowCastingMode;
            }
        }

        /// <summary>0 = 完全透明，1 = 完全不透明。到 1 会自动换回原材质。</summary>
        public void SetAlpha(float a)
        {
            Cache();
            a = Mathf.Clamp01(a);
            Alpha = a;

            if (a >= 0.999f && !IsTransparent)
            {
                // 已经是不透明状态，什么都不用做（避免每帧写材质）
                return;
            }

            if (transparentSource == null)
            {
                // 没有透明材质就退化成硬切，至少别出现半透明失败
                bool show = a > 0.5f;
                for (int i = 0; i < renderers.Length; i++)
                {
                    if (renderers[i] == null) continue;
                    renderers[i].enabled = show;
                    renderers[i].shadowCastingMode = show ? shadowModes[i] : ShadowCastingMode.Off;
                }
                IsTransparent = false;
                return;
            }

            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null) continue;

                if (a >= 0.999f)
                {
                    // 淡完了：还原
                    r.sharedMaterials = originalMats[i];
                    r.shadowCastingMode = shadowModes[i];
                    if (fadeMats[i] != null)
                    {
                        for (int k = 0; k < fadeMats[i].Length; k++)
                            if (fadeMats[i][k] != null) Destroy(fadeMats[i][k]);
                        fadeMats[i] = null;
                    }
                }
                else
                {
                    EnsureFadeMats(i);
                    if (fadeMats[i] != null)
                    {
                        for (int k = 0; k < fadeMats[i].Length; k++)
                            if (fadeMats[i][k] != null) fadeMats[i][k].SetFloat(OpacityId, a);
                        r.sharedMaterials = fadeMats[i];
                    }
                    r.shadowCastingMode = ShadowCastingMode.Off;
                }
            }

            IsTransparent = a < 0.999f;
        }

        /// <summary>立刻彻底隐藏（不改 active，避免 OnEnable 反复触发待机动作）。</summary>
        public void HideImmediate() => SetAlpha(0f);

        void EnsureFadeMats(int i)
        {
            if (fadeMats[i] != null) return;
            if (transparentSource == null) return;

            var src = originalMats[i];
            var made = new Material[src.Length];
            for (int k = 0; k < src.Length; k++)
            {
                made[k] = new Material(transparentSource);
                if (src[k] != null && src[k].HasProperty(MainTexId) && made[k].HasProperty(MainTexId))
                    made[k].SetTexture(MainTexId, src[k].GetTexture(MainTexId));
                made[k].renderQueue = 3000;
            }
            fadeMats[i] = made;
        }

        static readonly int OpacityId = Shader.PropertyToID("_Opacity");
        static readonly int MainTexId = Shader.PropertyToID("_MainTex");
    }
}
