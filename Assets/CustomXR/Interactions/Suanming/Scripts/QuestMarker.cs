using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 世界空间任务图标：始终朝向玩家、上下轻浮、呼吸缩放，支持淡入淡出与悬停高亮。
    /// 结构：根节点（锚点，不动）→ Icon / Glow 两个 SpriteRenderer 子物体。
    /// 根节点只做浮动偏移，朝向只作用于子物体，避免锚点自身的旋转影响上层逻辑。
    /// </summary>
    [DisallowMultipleComponent]
    public class QuestMarker : MonoBehaviour
    {
        [Header("引用")]
        [SerializeField] SpriteRenderer icon;
        [SerializeField] SpriteRenderer glow;

        [Header("浮动")]
        [Tooltip("上下浮动幅度（米）")]
        [SerializeField] float bobHeight = 0.045f;
        [Tooltip("浮动的往返周期（秒）")]
        [SerializeField] float bobPeriod = 2.6f;

        [Header("呼吸")]
        [Tooltip("图标缩放的呼吸幅度，0 为不呼吸")]
        [SerializeField] float pulseScale = 0.055f;
        [SerializeField] float pulsePeriod = 1.7f;

        [Header("悬停")]
        [SerializeField] float hoverScale = 1.14f;
        [SerializeField] float hoverGlowBoost = 0.55f;
        [SerializeField] float hoverSpeed = 9f;

        [Header("过渡")]
        [SerializeField] float fadeSpeed = 6f;

        [Header("尺寸")]
        [Tooltip("整体缩放系数。本脚本每帧直接写 localScale，所以父节点带缩放时（父 lossy 越大图标越大），" +
                 "用这个把最终世界尺寸压回想要的大小。1 = 不调整")]
        [SerializeField] float scaleMultiplier = 1f;

        [Header("初始状态")]
        [Tooltip("勾选后一进场就显示（用于需要常驻的任务标记）。默认关闭，由流程脚本调用 Show() 控制。")]
        [SerializeField] bool startVisible;

        Camera cam;
        Vector3 anchorLocalPos;
        float visible;        // 0..1 当前可见度
        float visibleTarget;
        float hover;          // 0..1 悬停程度
        bool hoverTarget;
        float timeOffset;

        public bool IsVisible => visibleTarget > 0.5f;

        void Awake()
        {
            anchorLocalPos = transform.localPosition;
            cam = Camera.main;
            timeOffset = Random.value * 10f;
            if (startVisible)
            {
                visibleTarget = 1f;
                visible = 1f;
            }
            Apply(visible, 0f);
        }

        void OnEnable()
        {
            // 切场景 / 从禁用恢复时重新取一次主相机
            if (cam == null) cam = Camera.main;
        }

        /// <summary>显示 / 隐藏（带淡入淡出）。</summary>
        public void Show(bool instant = false)
        {
            visibleTarget = 1f;
            if (instant) visible = 1f;
        }

        public void Hide(bool instant = false)
        {
            visibleTarget = 0f;
            hoverTarget = false;
            hover = 0f;
            if (instant)
            {
                visible = 0f;
                Apply(0f, 0f);
            }
        }

        /// <summary>悬停高亮：略微放大 + 光晕变亮。</summary>
        public void SetHighlight(bool on) => hoverTarget = on;

        void LateUpdate()
        {
            if (cam == null) cam = Camera.main;

            visible = Mathf.MoveTowards(visible, visibleTarget, fadeSpeed * Time.deltaTime);
            hover = Mathf.MoveTowards(hover, hoverTarget ? 1f : 0f, hoverSpeed * Time.deltaTime);
            Apply(visible, hover);
        }

        void Apply(float vis, float hoverAmount)
        {
            float t = Time.time + timeOffset;

            // 浮动只作用于根节点，锚点位置在方位上保持不动
            float bob = Mathf.Sin(t / Mathf.Max(0.01f, bobPeriod) * Mathf.PI * 2f) * bobHeight;
            transform.localPosition = anchorLocalPos + Vector3.up * (bob * vis);

            if (cam != null)
            {
                // 只绕竖直轴朝向玩家：图标保持竖直，俯视时不会歪斜；
                // forward 指向相机的反方向，让精灵正面（局部 -Z）对着玩家，避免镜像。
                Vector3 flat = cam.transform.position - transform.position;
                flat.y = 0f;
                if (flat.sqrMagnitude > 0.0001f)
                {
                    transform.rotation = Quaternion.LookRotation(-flat.normalized, Vector3.up);
                }
            }

            float pulse = 1f + Mathf.Sin(t / Mathf.Max(0.01f, pulsePeriod) * Mathf.PI * 2f) * pulseScale;
            float scale = pulse * Mathf.Lerp(1f, hoverScale, hoverAmount);
            transform.localScale = Vector3.one * (scale * Mathf.Lerp(0.6f, 1f, vis) * scaleMultiplier);

            SetAlpha(icon, vis);
            SetAlpha(glow, vis * Mathf.Lerp(0.35f, 0.35f + hoverGlowBoost, hoverAmount));
        }

        static void SetAlpha(SpriteRenderer sr, float alpha)
        {
            if (sr == null) return;
            var c = sr.color;
            if (Mathf.Approximately(c.a, alpha)) return;
            c.a = alpha;
            sr.color = c;
            sr.enabled = alpha > 0.002f;
        }
    }
}
