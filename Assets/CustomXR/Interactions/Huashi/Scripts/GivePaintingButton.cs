using System;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 画师流程里的「递画」按钮：一张 SpriteRenderer 贴图 + BoxCollider + XRSimpleInteractable。
    /// 和算命摊的 <see cref="PanelButton"/> 同一套命中链路（NearFarInteractor 指到 + 扳机），
    /// 不走 UGUI 的 EventSystem 射线，所以不需要 GraphicRaycaster。
    ///
    /// 淡入淡出用颜色的 alpha，alpha=0 时直接把 SpriteRenderer 关掉（省一次透明排序）。
    /// </summary>
    [DisallowMultipleComponent]
    public class GivePaintingButton : MonoBehaviour
    {
        [SerializeField] SpriteRenderer icon;
        [SerializeField] XRSimpleInteractable interactable;

        [Header("反馈")]
        [SerializeField] float fadeSpeed = 5f;
        [SerializeField] float hoverScale = 1.08f;
        [SerializeField] float hoverSpeed = 10f;

        /// <summary>被点到（已扣除未激活状态）。</summary>
        public event Action Clicked;

        /// <summary>按钮当前是否可点（显示中且流程在等它）。</summary>
        public bool Armed { get; private set; }

        float alpha;
        float targetAlpha;
        float highlight;
        bool hovered;
        bool wired;
        Vector3 baseScale;
        bool baseScaleReady;

        void Awake()
        {
            if (icon == null) icon = GetComponentInChildren<SpriteRenderer>(true);
            if (interactable == null) interactable = GetComponent<XRSimpleInteractable>();
            ApplyAlpha(0f);
            if (interactable != null) interactable.enabled = false;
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

        /// <summary>弹出来，可以点。</summary>
        public void Show()
        {
            Armed = true;
            targetAlpha = 1f;
            if (interactable != null) interactable.enabled = true;
        }

        /// <summary>收起来（淡出，不再可点）。</summary>
        public void Hide()
        {
            Armed = false;
            targetAlpha = 0f;
            hovered = false;
            if (interactable != null) interactable.enabled = false;
        }

        /// <summary>立刻消失。</summary>
        public void HideImmediate()
        {
            Armed = false;
            targetAlpha = 0f;
            hovered = false;
            highlight = 0f;
            ApplyAlpha(0f);
            if (interactable != null) interactable.enabled = false;
        }

        void OnActivated(ActivateEventArgs args) => Click();
        void OnSelected(SelectEnterEventArgs args) => Click();

        void OnHoverIn(HoverEnterEventArgs args) => hovered = true;
        void OnHoverOut(HoverExitEventArgs args) => hovered = false;

        void Click()
        {
            if (!Armed) return;
            Armed = false;
            Hide();
            Clicked?.Invoke();
        }

        void Update()
        {
            alpha = Mathf.MoveTowards(alpha, targetAlpha, fadeSpeed * Time.deltaTime);
            ApplyAlpha(alpha);

            highlight = Mathf.MoveTowards(highlight, (Armed && hovered) ? 1f : 0f, hoverSpeed * Time.deltaTime);
            EnsureBaseScale();
            if (baseScaleReady) transform.localScale = baseScale * Mathf.Lerp(1f, hoverScale, highlight);
        }

        void EnsureBaseScale()
        {
            if (baseScaleReady) return;
            var s = transform.localScale;
            if (s == Vector3.zero) return;
            baseScale = s;
            baseScaleReady = true;
        }

        void ApplyAlpha(float a)
        {
            if (icon == null) return;
            var c = icon.color;
            c.a = a;
            icon.color = c;
            icon.enabled = a > 0.002f;
        }
    }
}
