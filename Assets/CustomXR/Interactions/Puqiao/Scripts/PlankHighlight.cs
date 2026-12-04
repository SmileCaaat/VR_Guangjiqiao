using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 可抓取桥板的高亮：给该桥板组的反向外壳描边渲染器做呼吸变色。
    /// 抓着的时候变淡，铺到位后彻底关掉。
    /// </summary>
    [DisallowMultipleComponent]
    public class PlankHighlight : MonoBehaviour
    {
        [Tooltip("落位逻辑，用来判断是否已铺好；留空则一直亮着")]
        [SerializeField] PlankPlacement placement;
        [Tooltip("描边渲染器（Outline_xxx），留空自动收集子物体里名字带 Outline_ 的 Renderer")]
        [SerializeField] Renderer[] outlines;

        [Header("外观")]
        [SerializeField] Color tint = new Color(0.45f, 0.85f, 1f, 1f);
        [Range(0f, 1f)][SerializeField] float alphaIdle = 0.62f;
        [Range(0f, 1f)][SerializeField] float alphaHeld = 0.22f;
        [Range(0f, 1f)][SerializeField] float pulseAmount = 0.3f;
        [SerializeField] float pulseSpeed = 0.85f;
        [SerializeField] float fadeSpeed = 6f;

        static readonly int ColorId = Shader.PropertyToID("_Color");

        MaterialPropertyBlock mpb;
        float currentAlpha;

        void Awake()
        {
            if (outlines == null || outlines.Length == 0) Collect();
            mpb = new MaterialPropertyBlock();
        }

        void Collect()
        {
            var all = GetComponentsInChildren<Renderer>(true);
            var list = new System.Collections.Generic.List<Renderer>();
            for (int i = 0; i < all.Length; i++)
                if (all[i] != null && all[i].name.StartsWith("Outline_")) list.Add(all[i]);
            outlines = list.ToArray();
        }

        bool IsHeld()
        {
            foreach (var g in GetComponentsInChildren<UnityEngine.XR.Interaction.Toolkit.Interactables.XRGrabInteractable>(true))
                if (g != null && g.isSelected) return true;
            return false;
        }

        void LateUpdate()
        {
            if (outlines == null || outlines.Length == 0) return;
            if (mpb == null) mpb = new MaterialPropertyBlock();

            bool done = placement != null && placement.IsPlaced;
            bool held = !done && IsHeld();

            float target = done ? 0f : (held ? alphaHeld : alphaIdle);
            currentAlpha = Mathf.MoveTowards(currentAlpha, target, Mathf.Max(fadeSpeed, 0.01f) * Time.deltaTime);

            float a = currentAlpha;
            if (a > 0.01f && pulseAmount > 0.001f)
            {
                float p = 0.5f + 0.5f * Mathf.Sin(Time.time * pulseSpeed * Mathf.PI * 2f);
                a *= Mathf.Lerp(1f - pulseAmount, 1f, p);
            }

            var c = tint;
            c.a *= a;

            for (int i = 0; i < outlines.Length; i++)
            {
                var r = outlines[i];
                if (r == null) continue;
                r.enabled = a > 0.004f;
                if (!r.enabled) continue;
                r.GetPropertyBlock(mpb);
                mpb.SetColor(ColorId, c);
                r.SetPropertyBlock(mpb);
            }
        }
    }
}
