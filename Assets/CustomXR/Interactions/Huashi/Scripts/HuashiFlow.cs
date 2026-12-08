using System.Collections;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 画师的第一次见面流程（挂在 `InteractEvents/Interact_Huashi` 上）：
    ///
    ///   玩家没进区域 → 画师在 Breathing Idle / Orc Idle 之间随机待机
    ///   走进 enterRadius → 转身面向玩家，一边在 HappyGesture / See / HeadNod 之间随机比划，
    ///                     一边连播 hs_1 ~ hs_2，每句带字幕
    ///   两句说完 → 弹出「递画」按钮，等玩家点头（点按钮）
    ///   点了 → 收起按钮，接着按顺序播 hs_3 ~ hs_8
    ///   说完 → 画师做 Give（递画）动作，铁牛画像在眼前渐渐显现，
    ///          **完全显现后只停 3 秒就淡出**，hs_9 ~ hs_13 的讲解继续在后头播（不挡视线）
    ///   说完 → 画师回待机
    ///
    /// 字幕走相机上的 <see cref="SubtitlePlayer"/>（手动挡 ShowLine / HideLine，跟居民/杂货铺共用）。
    /// 一句语音一个 clip，用 clip.length 计时（编辑器没声卡时 isPlaying 会立刻变 false）。
    /// </summary>
    [DisallowMultipleComponent]
    public class HuashiFlow : MonoBehaviour
    {
        public enum HuashiState
        {
            Idle,        // 等玩家进区域
            Greeting,    // 招呼 + hs_1 ~ hs_2
            WaitClick,   // 等玩家点「递画」
            Talking,     // hs_3 ~ hs_8
            Gift,        // 递画 + 画像渐显 + hs_9 ~ hs_13
            Transmigration, // hs_14 + 画像溶解成湘子桥 + 墨晕渐黑 + 传送清朝
            Done         // 收尾
        }

        [System.Serializable]
        public class Line
        {
            public AudioClip clip;
            [TextArea(1, 3)] public string subtitle;
        }

        [Header("引用")]
        [Tooltip("画师本体（胶囊体），会转过来面向玩家；留空则自动找子物体 Capsule")]
        [SerializeField] Transform bossRoot;
        [Tooltip("动作状态机，留空则取子物体上的")]
        [SerializeField] HuashiBossAnimator bossAnimator;
        [Tooltip("语音音源（挂在画师胶囊体上）")]
        [SerializeField] AudioSource voice;
        [Tooltip("字幕（Main Camera 上的 SubtitlePlayer）；留空则自动找相机上的")]
        [SerializeField] SubtitlePlayer subtitle;
        [Tooltip("「递画」按钮；留空则运行时在相机下找")]
        [SerializeField] GivePaintingButton giveButton;
        [Tooltip("铁牛画像的画布（相机下的 WorldSpace Canvas 上的 CanvasGroup）")]
        [SerializeField] CanvasGroup paintingGroup;

        [Header("穿越")]
        [Tooltip("讲解结束后接管：hs_14 + 画像溶解成湘子桥 + 墨晕渐黑 + 传送到清朝")]
        [SerializeField] HuashiTransmigration transmigration;

        [Header("语音")]
        [Tooltip("进区域先说的两句：hs_1 ~ hs_2")]
        [SerializeField] Line[] greetLines = new Line[0];
        [Tooltip("点了递画之后：hs_3 ~ hs_8")]
        [SerializeField] Line[] talkLines = new Line[0];
        [Tooltip("看着画讲的故事：hs_9 ~ hs_13")]
        [SerializeField] Line[] giftLines = new Line[0];

        [Header("触发")]
        [Tooltip("玩家进到这么近就开始招呼（米）")]
        [SerializeField] float enterRadius = 6f;

        [Header("节奏")]
        [SerializeField] float startDelay = 0.4f;
        [Tooltip("两句之间留多久气口（秒）")]
        [SerializeField] float gap = 0.25f;
        [Tooltip("转身面向玩家的用时（秒）")]
        [SerializeField] float turnDuration = 0.6f;
        [Tooltip("铁牛画像淡入用时（秒）")]
        [SerializeField] float paintingFadeIn = 0.9f;
        [Tooltip("铁牛画像淡出用时（秒）")]
        [SerializeField] float paintingFadeOut = 0.6f;
        [Tooltip("画像完全显现后停留多久（秒），到点自动淡出；hs_9~13 的讲解不跟着它走")]
        [SerializeField] float paintingHoldSeconds = 3f;

        public HuashiState State { get; private set; } = HuashiState.Idle;

        Coroutine running;
        Coroutine paintingRoutine;
        bool clicked;
        float paintingAlpha;

        void Awake()
        {
            if (bossRoot == null)
            {
                var cap = transform.Find("Capsule");
                if (cap != null) bossRoot = cap;
            }
            if (bossAnimator == null) bossAnimator = GetComponentInChildren<HuashiBossAnimator>(true);
            if (voice == null) voice = GetComponentInChildren<AudioSource>(true);

            var cam = Camera.main;
            if (cam != null)
            {
                if (subtitle == null) subtitle = cam.GetComponentInChildren<SubtitlePlayer>(true);
                if (giveButton == null) giveButton = cam.GetComponentInChildren<GivePaintingButton>(true);
            }

            if (giveButton != null) giveButton.Clicked += OnGiveClicked;
            SetPaintingAlpha(0f);
        }

        void OnDestroy()
        {
            if (giveButton != null) giveButton.Clicked -= OnGiveClicked;
        }

        void Start()
        {
            if (bossAnimator != null) bossAnimator.PlayIdle();
        }

        void OnDisable()
        {
            StopRoutine();
            if (subtitle != null) subtitle.HideLine();
            if (giveButton != null) giveButton.HideImmediate();
            SetPaintingAlpha(0f);
        }

        void Update()
        {
            if (State == HuashiState.Idle)
            {
                float d = PlayerDistance();
                if (d > 0f && d <= enterRadius) Begin();
            }
        }

        // ---------------- 对外接口 ----------------

        public void Begin()
        {
            if (State != HuashiState.Idle) return;

            State = HuashiState.Greeting;
            clicked = false;
            StopRoutine();
            running = StartCoroutine(RunRoutine());
        }

        void OnGiveClicked()
        {
            clicked = true;
        }

        // ---------------- 流程 ----------------

        IEnumerator RunRoutine()
        {
            yield return FacePlayer();

            if (startDelay > 0f) yield return new WaitForSeconds(startDelay);

            // 1) 一边招呼一边比划，先说两句
            if (bossAnimator != null) bossAnimator.StartGesturing();

            for (int i = 0; i < greetLines.Length; i++)
            {
                yield return PlayLine(greetLines[i]);
                if (State != HuashiState.Greeting) yield break;
            }

            // 2) 弹「递画」按钮，等玩家点
            State = HuashiState.WaitClick;
            clicked = false;
            if (giveButton != null) giveButton.Show();

            while (!clicked) yield return null;

            if (giveButton != null) giveButton.Hide();
            if (State != HuashiState.WaitClick) yield break;

            // 3) 点了之后接着讲 hs_3 ~ hs_8
            State = HuashiState.Talking;

            for (int i = 0; i < talkLines.Length; i++)
            {
                yield return PlayLine(talkLines[i]);
                if (State != HuashiState.Talking) yield break;
            }

            // 4) 递画 + 画像渐显（只看几秒）+ hs_9 ~ hs_13
            State = HuashiState.Gift;
            if (bossAnimator != null) bossAnimator.PlayGive();

            // 画像自己一条时间线：淡入 → 停 paintingHoldSeconds → 淡出。
            // 不跟语音走：hs_9~hs_13 有 30 多秒，画一直贴在眼前太挡视线。
            paintingRoutine = StartCoroutine(PaintingRoutine());

            for (int i = 0; i < giftLines.Length; i++)
            {
                var line = giftLines[i];
                if (line == null || line.clip == null) continue;

                yield return PlayLine(line);
                if (State != HuashiState.Gift) yield break;
            }

            // 5) 等画像那条线收干净（正常情况下早就淡完了）
            while (paintingRoutine != null) yield return null;

            // 5.5) 穿越段：hs_14 → 画像溶解成湘子桥 → 墨晕渐黑 → 落到清朝 Birthpoint
            if (transmigration != null)
            {
                State = HuashiState.Transmigration;
                yield return transmigration.Run();
                if (State != HuashiState.Transmigration) yield break;
            }

            // 6) 收尾
            if (bossAnimator != null) bossAnimator.PlayIdle();
            State = HuashiState.Done;
            running = null;
        }

        // ---------------- 工具 ----------------

        /// <summary>
        /// 画像的独立时间线：淡入 → 完全显现后停 <see cref="paintingHoldSeconds"/> → 淡出。
        /// 和语音解耦，长段讲解（hs_9~13 三十多秒）不会再让画一直糊在眼前。
        /// </summary>
        IEnumerator PaintingRoutine()
        {
            yield return FadePainting(1f, paintingFadeIn);

            if (paintingHoldSeconds > 0f) yield return new WaitForSeconds(paintingHoldSeconds);

            yield return FadePainting(0f, paintingFadeOut);

            paintingRoutine = null;
        }

        IEnumerator FadePainting(float target, float duration)
        {
            if (paintingGroup == null) { paintingAlpha = target; yield break; }

            float from = paintingGroup.alpha;
            float t = 0f;
            float dur = Mathf.Max(0.01f, duration);

            while (t < dur)
            {
                t += Time.deltaTime;
                SetPaintingAlpha(Mathf.Lerp(from, target, Mathf.SmoothStep(0f, 1f, t / dur)));
                yield return null;
            }
            SetPaintingAlpha(target);
        }

        /// <summary>
        /// 只动 alpha，**不用 SetActive 开关画布**：WorldSpace 画布反复开关很容易跟协程、
        /// 父级激活状态打架（实测出现过 alpha 已经 1、物体却是 inactive，画根本没出来）。
        /// alpha = 0 时它本来就看不见、也不吃射线，代价只是一次空 UI 绘制。
        /// </summary>
        void SetPaintingAlpha(float a)
        {
            paintingAlpha = a;
            if (paintingGroup == null) return;

            paintingGroup.alpha = a;
            bool shown = a > 0.5f;
            paintingGroup.interactable = shown;
            paintingGroup.blocksRaycasts = shown;
        }

        /// <summary>播一句：语音 + 字幕，按片段时长等它说完。</summary>
        IEnumerator PlayLine(Line line)
        {
            if (line == null || line.clip == null) yield break;

            if (voice != null)
            {
                voice.Stop();
                voice.clip = line.clip;
                voice.time = 0f;
                voice.Play();
            }

            if (subtitle != null) subtitle.ShowLine(line.subtitle);

            float dur = line.clip.length;
            float t = 0f;
            while (t < dur) { t += Time.deltaTime; yield return null; }

            if (subtitle != null) subtitle.HideLine();
            if (gap > 0f) yield return new WaitForSeconds(gap);
        }

        /// <summary>转过来面向玩家。</summary>
        IEnumerator FacePlayer()
        {
            if (bossRoot == null) yield break;

            var cam = Camera.main;
            if (cam == null) yield break;

            Vector3 to = cam.transform.position - bossRoot.position;
            to.y = 0f;
            if (to.sqrMagnitude < 0.01f) yield break;

            Quaternion from = bossRoot.rotation;
            Quaternion target = Quaternion.LookRotation(to.normalized, Vector3.up);

            float t = 0f;
            float dur = Mathf.Max(0.05f, turnDuration);
            while (t < dur)
            {
                t += Time.deltaTime;
                bossRoot.rotation = Quaternion.Slerp(from, target, Mathf.SmoothStep(0f, 1f, t / dur));
                yield return null;
            }
            bossRoot.rotation = target;
        }

        /// <summary>玩家（相机）到画师的距离；找不到相机返回 -1。</summary>
        float PlayerDistance()
        {
            var cam = Camera.main;
            if (cam == null) return -1f;
            Vector3 pivot = bossRoot != null ? bossRoot.position : transform.position;
            return Vector3.Distance(cam.transform.position, pivot);
        }

        void StopRoutine()
        {
            if (running != null) { StopCoroutine(running); running = null; }
            if (paintingRoutine != null) { StopCoroutine(paintingRoutine); paintingRoutine = null; }
        }

        [ContextMenu("Debug 开始招呼")]
        void DebugBegin() => Begin();
    }
}
