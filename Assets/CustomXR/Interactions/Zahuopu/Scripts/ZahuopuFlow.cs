using System.Collections;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 杂货铺老板的第一次见面流程（挂在 `InteractEvents/Interact_Zahuopu` 上）：
    ///
    ///   玩家没进店 → 老板 `Orc Idle` 循环待机
    ///   走进 enterRadius → 转身面向玩家，一边做 `Happy Hand Gesture` 招呼，
    ///                     一边逐句播 zh_1 ~ zh_6（每句底部出字幕）
    ///   六句说完 → 桌上那张铁牛画像 **渐渐浮现**（同时毛笔沙沙声 `sfx_brush`）
    ///   毛笔声停 → 画像**完全显现**（换成完整那张）+ 一声疑惑 `sfx_puzzled`
    ///   再停 holdSeconds（默认 2 秒）→ 画像淡出
    ///   画像消失的同时 → 老板做一遍「从柜台下掏出东西」的 OpeningDoor
    ///   动作做完 → 接着连播 zh_7 ~ zh_11
    ///   zh_11 说完 → 才弹「获得道具」卡（停留 cardSeconds）→ 回待机
    ///
    /// 头顶任务图标（`TaskIcon`）跟居民 / 茶馆一样：markerVisibleRadius 内亮着，
    /// 招呼客人时收起，把画像给完（Done）就永久不显示了。
    ///
    /// 一句语音一个 clip，用 clip.length 计时（编辑器没声卡时 `isPlaying` 会立刻变 false）。
    /// </summary>
    [DisallowMultipleComponent]
    public class ZahuopuFlow : MonoBehaviour
    {
        public enum ZahuopuState
        {
            Idle,       // 等玩家进店
            Greeting,   // 招呼 + zh_1 ~ zh_6
            Ink,        // 画像显现 / 完全显现 / 停留
            Reward,     // 开门 + 获得道具 + zh_7 ~ zh_11
            Done        // 收尾
        }

        [System.Serializable]
        public class Line
        {
            public AudioClip clip;
            [TextArea(1, 3)] public string subtitle;
        }

        [Header("引用")]
        [Tooltip("老板本体（胶囊体），会转过来面向玩家；留空则自动找子物体 Capsule")]
        [SerializeField] Transform bossRoot;
        [Tooltip("动作状态机，留空则取子物体上的")]
        [SerializeField] ZahuopuBossAnimator bossAnimator;
        [Tooltip("语音音源（挂在老板胶囊体上）")]
        [SerializeField] AudioSource voice;
        [Tooltip("音效音源（毛笔 / 疑惑）；留空则自动加一个")]
        [SerializeField] AudioSource sfx;
        [Tooltip("铁牛画像的显影控制（相机下的 WorldSpace 画布）")]
        [SerializeField] IronOxIllustration illustration;
        [Tooltip("「获得道具」提示图，留空则不弹")]
        [SerializeField] TaskCardDisplay gotItemCard;
        [Tooltip("字幕（Main Camera/SubtitleCanvas 上的 SubtitlePlayer）；留空则自动找相机上的")]
        [SerializeField] SubtitlePlayer subtitle;

        [Header("语音")]
        [Tooltip("进店招呼：zh_1 ~ zh_6")]
        [SerializeField] Line[] enterLines = new Line[0];
        [Tooltip("掏完东西接着说：zh_7 ~ zh_11")]
        [SerializeField] Line[] afterLines = new Line[0];

        [Header("音效")]
        [Tooltip("毛笔勾线的沙沙声（画像渐显时播）")]
        [SerializeField] AudioClip brushClip;
        [Tooltip("疑惑声（画像完全显现时播）")]
        [SerializeField] AudioClip puzzledClip;

        [Header("触发")]
        [Tooltip("玩家进到这么近就开始招呼（米）")]
        [SerializeField] float enterRadius = 6f;

        [Header("节奏")]
        [SerializeField] float startDelay = 0.4f;
        [Tooltip("两句之间留多久气口（秒）")]
        [SerializeField] float gap = 0.25f;
        [Tooltip("转身面向玩家的用时（秒）")]
        [SerializeField] float turnDuration = 0.6f;
        [Tooltip("画像完全显现后停留多久再消失（秒）")]
        [SerializeField] float holdSeconds = 2f;
        [Tooltip("「获得道具」卡停留时长（秒）")]
        [SerializeField] float cardSeconds = 3f;
        [Tooltip("画像淡出用时（秒）")]
        [SerializeField] float illustrationFadeOut = 0.45f;

        [Header("头顶任务图标")]
        [Tooltip("老板头顶的任务图标（QuestMarker），留空则自动找子物体 TaskIcon")]
        [SerializeField] QuestMarker questMarker;
        [Tooltip("玩家进到这么近才显示图标（米）")]
        [SerializeField] float markerVisibleRadius = 30f;

        public ZahuopuState State { get; private set; } = ZahuopuState.Idle;

        Coroutine running;
        bool markerDone;

        void Awake()
        {
            if (bossRoot == null)
            {
                var cap = transform.Find("Capsule");
                if (cap != null) bossRoot = cap;
            }
            if (bossAnimator == null) bossAnimator = GetComponentInChildren<ZahuopuBossAnimator>(true);
            if (voice == null) voice = GetComponentInChildren<AudioSource>(true);

            if (sfx == null)
            {
                sfx = gameObject.AddComponent<AudioSource>();
                sfx.playOnAwake = false;
                sfx.spatialBlend = voice != null ? voice.spatialBlend : 0f;
            }

            if (questMarker == null) questMarker = GetComponentInChildren<QuestMarker>(true);

            if (subtitle == null)
            {
                var cam = Camera.main;
                if (cam != null) subtitle = cam.GetComponentInChildren<SubtitlePlayer>(true);
            }
        }

        void Start()
        {
            if (bossAnimator != null) bossAnimator.PlayIdle();
        }

        void OnDisable()
        {
            StopRoutine();
            if (illustration != null) illustration.HideImmediate();
            if (gotItemCard != null) gotItemCard.HideImmediate();
            if (questMarker != null) questMarker.Hide(true);
            if (subtitle != null) subtitle.HideLine();
        }

        void Update()
        {
            if (State == ZahuopuState.Idle)
            {
                float d = PlayerDistance();
                if (d > 0f && d <= enterRadius) Begin();
            }

            UpdateMarker();
        }

        /// <summary>
        /// 头顶任务图标：任务还没给完、人又在看得见的范围内就亮着；招呼/演画像/掏东西时收起。
        /// </summary>
        void UpdateMarker()
        {
            if (questMarker == null || markerDone) return;

            bool busy = State != ZahuopuState.Idle;
            float dist = PlayerDistance();
            bool want = !busy && dist > 0f && dist <= markerVisibleRadius;

            if (want) questMarker.Show();
            else questMarker.Hide();
        }

        // ---------------- 对外接口 ----------------

        /// <summary>开始招呼（也可从 Inspector 的 Debug 菜单调）。</summary>
        public void Begin()
        {
            if (State != ZahuopuState.Idle) return;

            State = ZahuopuState.Greeting;
            StopRoutine();
            running = StartCoroutine(RunRoutine());
        }

        // ---------------- 流程 ----------------

        IEnumerator RunRoutine()
        {
            yield return FacePlayer();

            if (startDelay > 0f) yield return new WaitForSeconds(startDelay);

            // 1) 一边招呼一边比划，连播 zh_1 ~ zh_6
            if (bossAnimator != null) bossAnimator.StartGesturing();

            for (int i = 0; i < enterLines.Length; i++)
            {
                yield return PlayLine(enterLines[i]);
                if (State != ZahuopuState.Greeting) yield break;
            }

            // 2) 铁牛画像渐渐浮现（毛笔声多长，就渐变多久）
            State = ZahuopuState.Ink;
            if (bossAnimator != null) bossAnimator.PlayIdle();

            float brushSeconds = brushClip != null ? brushClip.length : 3f;
            if (brushClip != null && sfx != null) sfx.PlayOneShot(brushClip);
            if (illustration != null) illustration.RevealFaint(brushSeconds);

            yield return new WaitForSeconds(brushSeconds);
            if (State != ZahuopuState.Ink) yield break;

            // 3) 完全显现 + 一声疑惑
            if (puzzledClip != null && sfx != null) sfx.PlayOneShot(puzzledClip);
            if (illustration != null) illustration.RevealFull();

            yield return new WaitForSeconds(puzzledClip != null ? puzzledClip.length : 1.2f);
            if (State != ZahuopuState.Ink) yield break;

            // 4) 留两秒，再让画像淡出
            yield return new WaitForSeconds(holdSeconds);
            if (illustration != null) illustration.Hide(illustrationFadeOut);
            yield return new WaitForSeconds(illustrationFadeOut);
            if (State != ZahuopuState.Ink) yield break;

            // 5) 掏东西的动作（这时候先不弹卡，卡留到 zh_11 说完再给）
            State = ZahuopuState.Reward;
            if (bossAnimator != null) bossAnimator.PlayDoor();

            float doorSeconds = bossAnimator != null ? bossAnimator.DoorSeconds : 3.2f;
            yield return new WaitForSeconds(doorSeconds);
            if (State != ZahuopuState.Reward) yield break;

            // 6) 接着讲故事，zh_7 ~ zh_11
            if (bossAnimator != null) bossAnimator.StartGesturing();

            for (int i = 0; i < afterLines.Length; i++)
            {
                yield return PlayLine(afterLines[i]);
                if (State != ZahuopuState.Reward) yield break;
            }

            // 7) 最后一句（zh_11「您拿着这张画去找他…」）说完，才把「获得道具」卡递给玩家
            if (bossAnimator != null) bossAnimator.PlayIdle();

            if (gotItemCard != null)
            {
                gotItemCard.Show(cardSeconds);
                yield return new WaitForSeconds(cardSeconds);
            }

            // 8) 收尾
            markerDone = true;
            if (questMarker != null) questMarker.Hide();
            State = ZahuopuState.Done;
            running = null;
        }

        // ---------------- 工具 ----------------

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

            // 说完先收字幕，再留气口；不然两句字幕会叠在一起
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

        /// <summary>玩家（相机）到老板的距离；找不到相机返回 -1。</summary>
        float PlayerDistance()
        {
            var cam = Camera.main;
            if (cam == null) return -1f;
            // 以老板本身为圆心，不用交互根节点（根节点和老板能差两米多）
            Vector3 pivot = bossRoot != null ? bossRoot.position : transform.position;
            return Vector3.Distance(cam.transform.position, pivot);
        }

        void StopRoutine()
        {
            if (running != null) { StopCoroutine(running); running = null; }
        }

        [ContextMenu("Debug 开始招呼")]
        void DebugBegin() => Begin();
    }
}
