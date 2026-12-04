using System;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 面板上的一个 3D 按钮（求财 / 出行 / 家宅）。
    /// 用 Quad + SpriteRenderer + XRSimpleInteractable 而不是 UGUI Button：
    /// 本项目的射线交互走 NearFarInteractor，"指到 + 按扳机"这条链路已经在胶囊体上验证过，
    /// 3D 按钮直接复用同一套，不需要 EventSystem 的 UI 射线。
    /// </summary>
    [DisallowMultipleComponent]
    public class PanelButton : MonoBehaviour
    {
        [SerializeField] SpriteRenderer icon;
        [SerializeField] XRSimpleInteractable interactable;
        [SerializeField] int index;

        [Header("反馈")]
        [SerializeField] float hoverScale = 1.07f;
        [SerializeField] Color normalTint = Color.white;
        [SerializeField] Color hoverTint = new Color(1f, 0.94f, 0.78f);
        [SerializeField] float speed = 12f;

        public event Action<int> Clicked;
        public int Index => index;

        bool wired;
        bool enabledButton;
        bool hovered;
        Vector3 baseScale;
        bool baseScaleReady;
        float highlight;

        void Awake()
        {
            EnsureBaseScale();
            if (icon != null) icon.color = normalTint;
        }

        /// <summary>
        /// 取"设计尺寸"。注意不能只在 Awake 里取：
        /// LotPanelUI.Awake 会在按钮还是 inactive 的子物体时就调用 SetInteractable()，
        /// 那时本组件的 Awake 还没执行，baseScale 还是零，一 Apply 就把缩放写成 0，
        /// 之后按钮真正被激活时再读 localScale 就永远是 0 —— 按钮从此隐形。所以改成惰性初始化。
        /// </summary>
        void EnsureBaseScale()
        {
            if (baseScaleReady) return;
            var s = transform.localScale;
            if (s == Vector3.zero) return;   // 尺寸被外部清零过，等下帧再取
            baseScale = s;
            baseScaleReady = true;
        }

        void OnEnable() => Wire(true);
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

        public void SetInteractable(bool on)
        {
            enabledButton = on;
            if (interactable != null) interactable.enabled = on;
            if (!on)
            {
                hovered = false;
                highlight = 0f;
                Apply();
            }
        }

        public void SetTint(Color c)
        {
            normalTint = c;
            if (icon != null) icon.color = c;
        }

        void OnActivated(ActivateEventArgs args) => Click();

        /// <summary>握把/捏合选中也算点击（与胶囊体一致的双通道）；抬起时不再重复。</summary>
        void OnSelected(SelectEnterEventArgs args) => Click();

        void OnHoverIn(HoverEnterEventArgs args) => hovered = true;
        void OnHoverOut(HoverExitEventArgs args) => hovered = false;

        void Click()
        {
            if (!enabledButton) return;
            Clicked?.Invoke(index);
        }

        void Update()
        {
            if (!enabledButton)
            {
                highlight = Mathf.MoveTowards(highlight, 0f, Time.deltaTime * speed);
                Apply();
                return;
            }

            highlight = Mathf.MoveTowards(highlight, hovered ? 1f : 0f, Time.deltaTime * speed);
            Apply();
        }

        void Apply()
        {
            EnsureBaseScale();
            if (!baseScaleReady) return;
            transform.localScale = baseScale * Mathf.Lerp(1f, hoverScale, highlight);
            if (icon != null) icon.color = Color.Lerp(normalTint, hoverTint, highlight);
        }

        public void EditorBind(SpriteRenderer sr, XRSimpleInteractable xi, int idx)
        {
            icon = sr;
            interactable = xi;
            index = idx;
        }
    }
}
