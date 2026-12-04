using System;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 世界空间的「任务提示」横幅（如「观察广济桥浮桥的启闭方式」）。
    ///
    /// 交互链路和 <see cref="PanelButton"/> / 对话胶囊完全一致：SpriteRenderer + 碰撞体 +
    /// XRSimpleInteractable，靠手柄射线的 "指到 + 扳机" 触发，不走 EventSystem 的 UI 射线。
    ///
    /// 摆放：以玩家眼睛为基准浮在视线前下方（默认 1.45 m 远、视线下 0.30 m），
    /// 每帧带阻尼跟随 + 朝向玩家，避免抬头/转头时横幅跑出视野；竖直方向压在视线下方，
    /// 这样横幅出现时不会挡住正在观察的浮桥。
    ///
    /// 同一条横幅可以复用给后续几张提示图：<see cref="Show(Sprite)"/> 直接换图即可。
    /// </summary>
    [DisallowMultipleComponent]
    public class HintBanner : MonoBehaviour
    {
        [Header("引用")]
        [SerializeField] SpriteRenderer body;
        [SerializeField] XRSimpleInteractable interactable;
        [Tooltip("点不到的碰撞体，隐藏时一并关掉，避免挡住后面的射线")]
        [SerializeField] Collider hitArea;

        [Header("摆放")]
        [Tooltip("离眼睛的距离（米）")]
        [SerializeField] float distance = 1.45f;
        [Tooltip("相对视线的上下偏移，负值往下")]
        [SerializeField] float verticalOffset = -0.30f;
        [Tooltip("跟随阻尼，越大越跟手")]
        [SerializeField] float followSpeed = 9f;

        [Header("动效")]
        [SerializeField] float fadeSpeed = 8f;
        [Tooltip("出现时从这个缩放弹到 1（0.88 = 从 88% 弹到 100%）")]
        [SerializeField] float popFrom = 0.88f;
        [SerializeField] float popDuration = 0.3f;
        [SerializeField] float hoverScale = 1.04f;
        [SerializeField] float hoverSpeed = 10f;

        /// <summary>被点击（扳机 / 握把都算）。</summary>
        public event Action Clicked;

        public bool IsShown => shown;

        Camera cam;
        bool shown;
        bool hovered;
        bool wired;
        float alpha;
        float alphaTarget;
        float popTime;
        float hover;
        Vector3 baseScale = Vector3.one;
        bool baseScaleReady;

        void Awake()
        {
            if (body == null) body = GetComponentInChildren<SpriteRenderer>(true);
            if (interactable == null) interactable = GetComponentInChildren<XRSimpleInteractable>(true);
            if (hitArea == null) hitArea = GetComponentInChildren<Collider>(true);

            // 从预制体里的缩放取"设计尺寸"，动画只在这个尺寸上做缩放，不会越缩越小
            if (transform.localScale != Vector3.zero)
            {
                baseScale = transform.localScale;
                baseScaleReady = true;
            }

            Hide(true);
        }

        void OnEnable()
        {
            if (cam == null) cam = Camera.main;
            Wire(true);
        }

        void OnDisable() => Wire(false);

        void Wire(bool on)
        {
            if (interactable == null || on == wired) return;
            wired = on;

            if (on)
            {
                interactable.activated.AddListener(OnActivated);
                interactable.selectEntered.AddListener(OnSelected);
                interactable.hoverEntered.AddListener(OnHoverIn);
                interactable.hoverExited.AddListener(OnHoverOut);
            }
            else
            {
                interactable.activated.RemoveListener(OnActivated);
                interactable.selectEntered.RemoveListener(OnSelected);
                interactable.hoverEntered.RemoveListener(OnHoverIn);
                interactable.hoverExited.RemoveListener(OnHoverOut);
            }
        }

        /// <summary>显示。sprite 不为空时顺手换图（后续几张提示图复用同一条横幅）。</summary>
        public void Show(Sprite sprite = null, bool instant = false)
        {
            if (sprite != null && body != null) body.sprite = sprite;

            shown = true;
            hovered = false;
            hover = 0f;
            popTime = 0f;
            alphaTarget = 1f;
            if (instant) alpha = 1f;

            SetClickable(true);
            Place(true);
            Apply();
        }

        /// <summary>隐藏（淡出后自动关掉渲染与碰撞）。</summary>
        public void Hide(bool instant = false)
        {
            shown = false;
            hovered = false;
            hover = 0f;
            alphaTarget = 0f;
            if (instant) alpha = 0f;

            SetClickable(false);
            Apply();
        }

        void SetClickable(bool on)
        {
            if (interactable != null) interactable.enabled = on;
            if (hitArea != null) hitArea.enabled = on;
        }

        void OnActivated(ActivateEventArgs args) => Click();
        void OnSelected(SelectEnterEventArgs args) => Click();
        void OnHoverIn(HoverEnterEventArgs args) => hovered = true;
        void OnHoverOut(HoverExitEventArgs args) => hovered = false;

        void Click()
        {
            if (!shown) return;
            Hide(true);
            Clicked?.Invoke();
        }

        void LateUpdate()
        {
            if (!shown)
            {
                // 淡出还没走完时继续把透明度推到 0
                if (alpha > 0f) Apply();
                return;
            }

            popTime += Time.deltaTime;
            hover = Mathf.MoveTowards(hover, hovered ? 1f : 0f, hoverSpeed * Time.deltaTime);
            Place(false);
            Apply();
        }

        /// <summary>把横幅摆到玩家眼前（instant=true 时直接吸附，避免从上一处飞过来）。</summary>
        void Place(bool instant)
        {
            if (cam == null) cam = Camera.main;
            if (cam == null) return;

            Transform ct = cam.transform;
            Vector3 target = ct.position + ct.forward * distance + ct.up * verticalOffset;

            transform.position = instant
                ? target
                : Vector3.Lerp(transform.position, target, 1f - Mathf.Exp(-followSpeed * Time.deltaTime));

            // forward 指向相机的反方向：精灵正面（局部 -Z）对着玩家，文字不会镜像
            Vector3 away = transform.position - ct.position;
            if (away.sqrMagnitude > 0.0001f)
                transform.rotation = Quaternion.LookRotation(away.normalized, Vector3.up);
        }

        void Apply()
        {
            if (!baseScaleReady && transform.localScale != Vector3.zero)
            {
                baseScale = transform.localScale;
                baseScaleReady = true;
            }

            alpha = Mathf.MoveTowards(alpha, alphaTarget, fadeSpeed * Time.deltaTime);

            float pop = popDuration > 0.01f
                ? Mathf.Lerp(popFrom, 1f, EaseOutCubic(Mathf.Clamp01(popTime / popDuration)))
                : 1f;
            float scale = pop * Mathf.Lerp(1f, hoverScale, hover);
            transform.localScale = baseScale * scale;

            if (body != null)
            {
                var c = body.color;
                if (!Mathf.Approximately(c.a, alpha))
                {
                    c.a = alpha;
                    body.color = c;
                }
                body.enabled = alpha > 0.002f;
            }
        }

        static float EaseOutCubic(float t) => 1f - Mathf.Pow(1f - t, 3f);

        [ContextMenu("Debug 显示")]
        void DebugShow() => Show();

        [ContextMenu("Debug 隐藏")]
        void DebugHide() => Hide();
    }
}
