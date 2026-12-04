using System;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 求签结果面板：一张签文卷轴 + 三个事项按钮（求财 / 出行 / 家宅）。
    /// 面板本身挂在相机下（跟随视线），所以这里只管显隐、切图、转发按钮点击。
    /// </summary>
    [DisallowMultipleComponent]
    public class LotPanelUI : MonoBehaviour
    {
        [SerializeField] GameObject root;
        [SerializeField] SpriteRenderer sheet;
        [SerializeField] PanelButton[] options;

        [Header("出屏动画")]
        [SerializeField] float showDuration = 0.22f;
        [SerializeField] float fromScale = 0.9f;

        public event Action<int> OptionChosen;

        bool showing;
        float showTimer;
        Vector3 baseScale;

        void Awake()
        {
            if (root == null) root = gameObject;
            baseScale = root.transform.localScale;

            if (options != null)
            {
                foreach (var b in options)
                {
                    if (b == null) continue;
                    b.Clicked += OnOptionClicked;
                    b.SetInteractable(false);
                }
            }

            // 面板默认是隐藏的（预制体存成 inactive）。这里不要在 Awake 里强制关掉：
            // 对象首次激活时 ShowSheet 会先 SetActive(true)，紧接着触发的 Awake 再关一次就会把面板吞掉。
        }

        void OnDestroy()
        {
            if (options == null) return;
            foreach (var b in options)
                if (b != null) b.Clicked -= OnOptionClicked;
        }

        /// <summary>显示签文卷轴（传 null 表示只显示按钮）。</summary>
        public void ShowSheet(Sprite sprite)
        {
            if (sheet != null)
            {
                sheet.sprite = sprite;
                sheet.enabled = sprite != null;
            }
            ShowRoot();
            ShowOptions(false);
        }

        public void ShowOptions(bool on)
        {
            if (options == null) return;
            foreach (var b in options)
            {
                if (b == null) continue;
                b.gameObject.SetActive(on);
                b.SetInteractable(on);
            }
        }

        public void HideAll()
        {
            showing = false;
            ShowOptions(false);
            if (root != null) root.SetActive(false);
        }

        bool IsShown => root != null && root.activeSelf;

        void ShowRoot()
        {
            if (root == null) return;
            if (!root.activeSelf) root.SetActive(true);
            showing = true;
            showTimer = 0f;
            root.transform.localScale = baseScale * fromScale;
        }

        void Update()
        {
            if (!showing || root == null) return;
            if (showTimer >= showDuration) return;

            showTimer += Time.deltaTime;
            float e = Mathf.Clamp01(showTimer / Mathf.Max(0.01f, showDuration));
            e = 1f - Mathf.Pow(1f - e, 3f);      // ease out
            root.transform.localScale = baseScale * Mathf.Lerp(fromScale, 1f, e);
        }

        void OnOptionClicked(int index) => OptionChosen?.Invoke(index);
    }
}
