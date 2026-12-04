using System.Text;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace CustomXR
{
    /// <summary>
    /// 挂在可交互道具上：被选中（抓取 / 点按 / 传送）时把自己的信息推给 <see cref="XRInfoPanel"/>。
    /// 道具的标题、分类、说明、操作提示都在 Inspector 里填，面板本身是全场共享的一块。
    /// </summary>
    [DisallowMultipleComponent]
    public class XRItemInfo : MonoBehaviour
    {
        [Header("内容")]
        [SerializeField] private string title = "未命名道具";
        [SerializeField] private string category = "分类";
        [TextArea(2, 6)]
        [SerializeField] private string description = "";
        [SerializeField] private string usage = "";

        [Header("行为")]
        [Tooltip("勾选后悬停（不按下）也会显示面板")]
        [SerializeField] private bool showOnHover = false;

        [Tooltip("面板与道具表面的间距基准半径；填 0 表示按渲染包围盒自动计算")]
        [SerializeField] private float radiusOverride = 0f;

        private XRBaseInteractable[] _interactables;
        private float _radius;
        private XRInfoPanel _panel;

        public string Title => title;
        public string Category => category;
        public string Description => description;
        public string Usage => usage;

        /// <summary>面板摆放时使用的包围球半径（米）。</summary>
        public float Radius => _radius > 0.01f ? _radius : 0.2f;

        private void Awake()
        {
            CacheInteractables();
            _radius = radiusOverride > 0f ? radiusOverride : MeasureRadius();
        }

        private void OnEnable()
        {
            if (_interactables == null || _interactables.Length == 0)
                CacheInteractables();

            foreach (var interactable in _interactables)
            {
                if (interactable == null)
                    continue;

                interactable.selectEntered.AddListener(OnSelectEntered);
                interactable.selectExited.AddListener(OnSelectExited);
                interactable.activated.AddListener(OnActivated);

                if (showOnHover)
                {
                    interactable.hoverEntered.AddListener(OnHoverEntered);
                    interactable.hoverExited.AddListener(OnHoverExited);
                }
            }
        }

        private void OnDisable()
        {
            if (_interactables == null)
                return;

            foreach (var interactable in _interactables)
            {
                if (interactable == null)
                    continue;

                interactable.selectEntered.RemoveListener(OnSelectEntered);
                interactable.selectExited.RemoveListener(OnSelectExited);
                interactable.activated.RemoveListener(OnActivated);
                interactable.hoverEntered.RemoveListener(OnHoverEntered);
                interactable.hoverExited.RemoveListener(OnHoverExited);
            }
        }

        private void CacheInteractables()
        {
            _interactables = GetComponentsInChildren<XRBaseInteractable>(true);
        }

        /// <summary>只统计 MeshRenderer，避免高亮 / 指针类渲染器把包围盒撑大。</summary>
        private float MeasureRadius()
        {
            var renderers = GetComponentsInChildren<MeshRenderer>(true);
            if (renderers.Length == 0)
                return 0.2f;

            var bounds = renderers[0].bounds;
            for (var i = 1; i < renderers.Length; i++)
                bounds.Encapsulate(renderers[i].bounds);

            return Mathf.Max(0.02f, bounds.extents.magnitude);
        }

        // ---------------- 交互回调 ----------------

        private void OnSelectEntered(SelectEnterEventArgs args) => Present();
        private void OnSelectExited(SelectExitEventArgs args) => Release();

        private void OnActivated(ActivateEventArgs args) => Present();

        private void OnHoverEntered(HoverEnterEventArgs args)
        {
            if (showOnHover)
                Present();
        }

        private void OnHoverExited(HoverExitEventArgs args)
        {
            if (showOnHover)
                Release();
        }

        // ---------------- 对外接口 ----------------

        /// <summary>显示本道具的信息面板（也可被 UnityEvent 直接挂上）。</summary>
        public void Present()
        {
            _panel ??= XRInfoPanel.Instance;
            if (_panel == null)
                return;

            _panel.Show(this);
        }

        /// <summary>松开 / 离开后收起面板（延迟由面板控制）。</summary>
        public void Release()
        {
            _panel ??= XRInfoPanel.Instance;
            if (_panel == null)
                return;

            _panel.NotifyReleased(this);
        }

        /// <summary>面板正文：分类 + 说明 + 操作提示，带简单富文本配色。</summary>
        public string BuildBody()
        {
            var sb = new StringBuilder();

            if (!string.IsNullOrEmpty(category))
                sb.Append("<color=#6FD3FF>").Append(category).Append("</color>");

            if (!string.IsNullOrEmpty(description))
            {
                if (sb.Length > 0)
                    sb.Append("\n\n");
                sb.Append(description);
            }

            if (!string.IsNullOrEmpty(usage))
            {
                if (sb.Length > 0)
                    sb.Append("\n\n");
                sb.Append("<color=#8FA6BE>操作</color>   ").Append(usage);
            }

            return sb.ToString();
        }

        /// <summary>编辑器内配置内容用（构建脚本调用）。</summary>
        public void EditorSetContent(string newTitle, string newCategory, string newDescription, string newUsage)
        {
            title = newTitle;
            category = newCategory;
            description = newDescription;
            usage = newUsage;
        }
    }
}
