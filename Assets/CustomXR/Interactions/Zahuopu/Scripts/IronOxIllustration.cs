using System.Collections;
using UnityEngine;
using UnityEngine.UI;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 杂货铺那张「铁牛」画像的显影动画（挂在相机下那块 WorldSpace 小画布上）。
    ///
    /// 三个阶段由 <see cref="ZahuopuFlow"/> 依次调用：
    ///   <see cref="RevealFaint"/> → 毛笔在纸上勾线，画面**渐渐浮现**（alpha 0 → maxFaintAlpha）
    ///   <see cref="RevealFull"/>  → 勾完了，换成完整那张并**完全显现**（alpha → 1）
    ///   <see cref="Hide"/>        → 淡出收掉
    ///
    /// `faintSprite` / `fullSprite` 两张可以给不同的图（素材里 `抽象铁牛.png` 与 `抽象铁牛-1.png`）；
    /// `fullSprite` 留空就用同一张，只做透明度上的「由淡转实」。
    ///
    /// 用 CanvasGroup.alpha 而不是开关物体：画布根带着 0.001 的世界缩放，一关一开会闪一帧。
    /// </summary>
    [DisallowMultipleComponent]
    public class IronOxIllustration : MonoBehaviour
    {
        [Header("内容")]
        [Tooltip("显示画像的 Image（画布的子物体）")]
        [SerializeField] Image image;
        [Tooltip("透明度总闸，留空自动取/加")]
        [SerializeField] CanvasGroup group;

        [Header("两张图")]
        [Tooltip("渐显阶段用的图（抽象铁牛）")]
        [SerializeField] Sprite faintSprite;
        [Tooltip("完全显现后换的图（抽象铁牛-1）；留空表示还是同一张")]
        [SerializeField] Sprite fullSprite;

        [Header("观感")]
        [Tooltip("渐显结束时到多不透明（0~1），留点余地给后面「完全显现」")]
        [SerializeField, Range(0.2f, 1f)] float faintAlpha = 0.72f;
        [Tooltip("由淡转实这一下用多久（秒）")]
        [SerializeField] float solidifyTime = 0.25f;
        [Tooltip("淡出用时（秒）")]
        [SerializeField] float fadeOut = 0.45f;

        Coroutine routine;

        public bool IsVisible { get; private set; }

        void Awake()
        {
            if (group == null) group = GetComponent<CanvasGroup>();
            if (group == null) group = gameObject.AddComponent<CanvasGroup>();
            if (image == null) image = GetComponentInChildren<Image>(true);

            HideImmediate();
        }

        /// <summary>渐渐浮现，用 <paramref name="seconds"/> 秒（一般就给毛笔音效的时长）。</summary>
        public void RevealFaint(float seconds)
        {
            Stop();
            IsVisible = true;
            routine = StartCoroutine(FadeInRoutine(Mathf.Max(0.2f, seconds)));
        }

        /// <summary>完全显现：换成完整那张图，透明度补满。</summary>
        public void RevealFull()
        {
            Stop();
            IsVisible = true;

            if (image != null && fullSprite != null) image.sprite = fullSprite;

            float from = group != null ? group.alpha : 0f;
            routine = StartCoroutine(LerpAlphaRoutine(from, 1f, solidifyTime));
        }

        /// <summary>淡出收掉。</summary>
        public void Hide() => Hide(fadeOut);

        /// <summary>用 <paramref name="seconds"/> 秒淡出。</summary>
        public void Hide(float seconds)
        {
            Stop();
            IsVisible = false;
            float from = group != null ? group.alpha : 0f;
            routine = StartCoroutine(LerpAlphaRoutine(from, 0f, Mathf.Max(0.05f, seconds), true));
        }

        /// <summary>立刻收掉（流程被打断时用）。</summary>
        public void HideImmediate()
        {
            Stop();
            IsVisible = false;

            if (group != null)
            {
                group.alpha = 0f;
                group.blocksRaycasts = false;
                group.interactable = false;
            }
            if (image != null)
            {
                if (faintSprite != null) image.sprite = faintSprite;
                image.gameObject.SetActive(false);
            }
        }

        IEnumerator FadeInRoutine(float seconds)
        {
            Prepare();

            float t = 0f;
            while (t < seconds)
            {
                t += Time.deltaTime;
                SetAlpha(Mathf.SmoothStep(0f, faintAlpha, Mathf.Clamp01(t / seconds)));
                yield return null;
            }
            SetAlpha(faintAlpha);
            routine = null;
        }

        IEnumerator LerpAlphaRoutine(float from, float to, float seconds, bool hideAtEnd = false)
        {
            if (to > 0f) Prepare();

            float t = 0f;
            while (t < seconds)
            {
                t += Time.deltaTime;
                SetAlpha(Mathf.Lerp(from, to, Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / seconds))));
                yield return null;
            }
            SetAlpha(to);

            if (hideAtEnd) Tuck();
            routine = null;
        }

        void Prepare()
        {
            if (image != null)
            {
                if (faintSprite != null) image.sprite = faintSprite;
                image.gameObject.SetActive(true);
                image.preserveAspect = true;
            }
            if (group != null)
            {
                group.blocksRaycasts = false;
                group.interactable = false;
            }
        }

        void Tuck()
        {
            if (image != null) image.gameObject.SetActive(false);
        }

        void SetAlpha(float a)
        {
            if (group != null) group.alpha = a;
        }

        void Stop()
        {
            if (routine != null) { StopCoroutine(routine); routine = null; }
        }
    }
}
