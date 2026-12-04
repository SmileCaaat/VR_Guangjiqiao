using System.Collections;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 任务提示卡（一张整图：`Talking/Textures/RWTS.png`）。
    ///
    /// 挂在相机下那块 WorldSpace 小画布上，平时整块藏起来；
    /// 调用 <see cref="Show(float)"/> 后淡入 → 停留 → 淡出，总时长就是传进去的秒数。
    ///
    /// 用 CanvasGroup.alpha 做淡入淡出而不是开关物体：
    /// ① 编辑器的世界空间画布缩放到 0.001，物体一关一开会闪一帧；
    /// ② 淡入淡出跟字幕、CG 影片的观感一致。
    /// 缩放只作用在 <see cref="content"/> 上（画布根不能动，它带着 0.001 的世界缩放）。
    /// </summary>
    [DisallowMultipleComponent]
    public class TaskCardDisplay : MonoBehaviour
    {
        [Header("内容")]
        [Tooltip("真正显示图片的那层（画布的子物体），淡出后会被关掉")]
        [SerializeField] RectTransform content;
        [Tooltip("本体透明度的总闸，留空自动取/加")]
        [SerializeField] CanvasGroup group;

        [Header("节奏")]
        [Tooltip("淡入用时（秒）")]
        [SerializeField] float fadeIn = 0.35f;
        [Tooltip("淡出用时（秒）")]
        [SerializeField] float fadeOut = 0.45f;
        [Tooltip("不传参调用 Show() 时用这个总时长（秒）")]
        [SerializeField] float defaultSeconds = 2f;
        [Tooltip("淡入时从多小的比例弹到原尺寸（1 = 不做缩放动画）")]
        [SerializeField] float popFrom = 0.96f;

        Coroutine routine;

        public bool IsShowing { get; private set; }

        void Awake()
        {
            if (group == null) group = GetComponent<CanvasGroup>();
            if (group == null) group = gameObject.AddComponent<CanvasGroup>();
            if (content == null && transform.childCount > 0) content = transform.GetChild(0) as RectTransform;

            HideImmediate();
        }

        /// <summary>显示 <see cref="defaultSeconds"/> 秒。</summary>
        public void Show() => Show(defaultSeconds);

        /// <summary>显示 <paramref name="seconds"/> 秒（含淡入淡出，即从出现到完全消失的总时长）。</summary>
        public void Show(float seconds)
        {
            if (routine != null) StopCoroutine(routine);
            routine = StartCoroutine(Run(Mathf.Max(0.2f, seconds)));
        }

        /// <summary>立刻收掉（流程被打断时用）。</summary>
        public void HideImmediate()
        {
            if (routine != null) { StopCoroutine(routine); routine = null; }
            IsShowing = false;

            if (group != null)
            {
                group.alpha = 0f;
                group.blocksRaycasts = false;
                group.interactable = false;
            }
            if (content != null) content.gameObject.SetActive(false);
        }

        IEnumerator Run(float total)
        {
            IsShowing = true;

            float fin = Mathf.Clamp(fadeIn, 0f, total * 0.5f);
            float fout = Mathf.Clamp(fadeOut, 0f, total * 0.5f);
            float hold = Mathf.Max(0f, total - fin - fout);

            if (content != null) content.gameObject.SetActive(true);
            if (group != null) group.alpha = 0f;

            // 淡入
            float t = 0f;
            while (fin > 0.001f && t < fin)
            {
                t += Time.deltaTime;
                Apply(Mathf.Clamp01(t / fin));
                yield return null;
            }
            Apply(1f);

            if (hold > 0f) yield return new WaitForSeconds(hold);

            // 淡出
            t = 0f;
            while (fout > 0.001f && t < fout)
            {
                t += Time.deltaTime;
                Apply(1f - Mathf.Clamp01(t / fout));
                yield return null;
            }

            HideImmediate();
        }

        /// <summary><paramref name="t"/>: 0 = 完全透明，1 = 完全显示。</summary>
        void Apply(float t)
        {
            float e = Mathf.SmoothStep(0f, 1f, t);
            if (group != null) group.alpha = e;
            if (content != null && popFrom < 0.999f)
                content.localScale = Vector3.one * Mathf.Lerp(popFrom, 1f, e);
        }

        [ContextMenu("Debug 显示 2 秒")]
        void DebugShow() => Show(2f);
    }
}
