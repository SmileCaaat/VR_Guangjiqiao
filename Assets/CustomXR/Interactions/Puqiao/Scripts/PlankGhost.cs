using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 桥板组的落位提示（半蓝色半透明幽灵板）。
    /// 以 QIAOBAN_n 整组为单位：一块提示体覆盖该组两块桥板的目标位置。
    /// 玩家用手柄 grab 起该组时显示，松手或铺到位后隐藏。
    /// </summary>
    [DisallowMultipleComponent]
    public class PlankGhost : MonoBehaviour
    {
        [Header("绑定")]
        [Tooltip("单位名，例如 QIAOBAN_1")]
        [SerializeField] string unitName;
        [Tooltip("对应的桥板组，抓取时按这个判断是否被拿起 / 是否已铺到位")]
        [SerializeField] Transform unit;
        [Tooltip("用于染色的幽灵板渲染器（一般填自己的子物体）")]
        [SerializeField] Renderer[] bodyRenderers;

        [Header("落位判定")]
        [Tooltip("铺到位的位置阈值（米，世界空间）")]
        [SerializeField] float snapDistance = 0.15f;
        [Tooltip("铺到位的朝向阈值（度）")]
        [SerializeField] float snapAngle = 5f;

        [Header("外观")]
        [SerializeField] Color ghostColor = new Color(0.32f, 0.62f, 1f, 0.35f);
        [Tooltip("抓取中显示的透明度")]
        [Range(0f, 1f)][SerializeField] float grabbedAlpha = 1f;
        [Tooltip("没抓但缺板时的常显透明度（0 = 不显示，只在抓取时出现）")]
        [Range(0f, 1f)][SerializeField] float idleAlpha = 0f;
        [Tooltip("提示出现/消失的淡入淡出时长（秒）")]
        [SerializeField] float fadeTime = 0.15f;
        [Tooltip("呼吸脉冲幅度（0 = 不闪）")]
        [Range(0f, 1f)][SerializeField] float pulseAmount = 0.12f;
        [SerializeField] float pulseSpeed = 1.9f;

        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int ColorId = Shader.PropertyToID("_Color");

        MaterialPropertyBlock mpb;
        float currentAlpha;
        float targetAlpha;
        bool placed;

        public string UnitName => string.IsNullOrEmpty(unitName) ? (unit == null ? name : unit.name) : unitName;
        public Transform Unit => unit;
        public bool IsPlaced => placed;
        public bool IsVisible => currentAlpha > 0.01f;

        void Awake()
        {
            mpb = new MaterialPropertyBlock();
            if (bodyRenderers == null || bodyRenderers.Length == 0)
                bodyRenderers = GetComponentsInChildren<Renderer>(true);
            currentAlpha = 0f;
            targetAlpha = 0f;
            ApplyAlpha(0f);
        }

        void OnEnable()
        {
            if (mpb == null) mpb = new MaterialPropertyBlock();
            ApplyAlpha(currentAlpha);
        }

        /// <summary>强制显示（例如任务引导时提示玩家该把板搬过来）</summary>
        public void Show() { targetAlpha = grabbedAlpha; }

        /// <summary>强制隐藏</summary>
        public void Hide() { targetAlpha = 0f; }

        /// <summary>刷新落位状态（也可外部调用强制判定）</summary>
        public bool EvaluatePlaced()
        {
            if (unit == null) { placed = false; return false; }
            float d = Vector3.Distance(unit.position, transform.position);
            float a = Quaternion.Angle(unit.rotation, transform.rotation);
            placed = d <= snapDistance && a <= snapAngle;
            return placed;
        }

        void Update()
        {
            EvaluatePlaced();

            if (placed)
            {
                targetAlpha = 0f;
            }
            else
            {
                bool grabbed = IsUnitGrabbed();
                if (grabbed) targetAlpha = grabbedAlpha;
                // 手上拿着别的板时，其他缺口一律熄灭，只留手上这组对应的缺口发光
                else if (PlankPlacement.AnyHeld) targetAlpha = 0f;
                else targetAlpha = idleAlpha;
            }

            float speed = fadeTime > 0.001f ? Time.deltaTime / fadeTime : 1f;
            currentAlpha = Mathf.MoveTowards(currentAlpha, targetAlpha, Mathf.Max(speed, 0.001f));

            float a = currentAlpha;
            if (pulseAmount > 0.001f && a > 0.01f)
            {
                float p = 0.5f + 0.5f * Mathf.Sin(Time.time * pulseSpeed * Mathf.PI * 2f);
                a *= Mathf.Lerp(1f - pulseAmount, 1f, p);
            }
            ApplyAlpha(a);
        }

        bool IsUnitGrabbed()
        {
            if (unit == null) return false;

            // 优先用落位逻辑的状态：吸附动画期间也算“在手上”，避免松手瞬间提示闪回
            var placement = unit.GetComponent<PlankPlacement>();
            if (placement != null) return placement.IsHeld;

            var grab = unit.GetComponent<UnityEngine.XR.Interaction.Toolkit.Interactables.XRGrabInteractable>();
            if (grab != null) return grab.isSelected;

            // 没有 grab 组件时退化：任意子物体被抓也算
            foreach (var g in unit.GetComponentsInChildren<UnityEngine.XR.Interaction.Toolkit.Interactables.XRGrabInteractable>(true))
                if (g.isSelected) return true;
            return false;
        }

        void ApplyAlpha(float a)
        {
            if (mpb == null) mpb = new MaterialPropertyBlock();
            Color c = ghostColor;
            c.a *= a;
            if (bodyRenderers == null) return;
            for (int i = 0; i < bodyRenderers.Length; i++)
            {
                var r = bodyRenderers[i];
                if (r == null) continue;
                r.GetPropertyBlock(mpb);
                mpb.SetColor(BaseColorId, c);
                mpb.SetColor(ColorId, c);
                r.SetPropertyBlock(mpb);
            }
        }

        void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(0.35f, 0.65f, 1f, 0.9f);
            Gizmos.DrawWireCube(transform.position, new Vector3(0.35f, 0.06f, 0.35f));
        }
    }
}
