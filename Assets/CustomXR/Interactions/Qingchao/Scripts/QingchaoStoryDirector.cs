using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 清朝剧情导演：按顺序播 13 段语音，轮到哪个角色说话就让谁「边说边比划」，
    /// 说完回到待机。旁白段不带动角色动作。
    ///
    /// 顺序：穿越旁白(2) → 韩愈(2) → 主事(2) → 知府(2) → 搬铁牛后旁白(5)
    ///
    /// **镜头完全交给 XR**：本脚本不再碰 Main Camera、TrackedPoseDriver、FixedEyeHeight、
    /// XR Origin 的位姿，也不禁用手柄或移动。玩家戴上头显看到的就是自己的眼睛，
    /// 可以自由站立、走动、环顾。
    ///
    /// 铁律：不要在这里改相机或 rig 的 transform —— 之前那套「反向搬 rig 锁机位」
    /// 在 -44000 量级的世界坐标下每帧写 transform，float 精度只有约 4 mm，
    /// 结果是画面持续微抖 + 重投影预测失配，戴上就晕。已经全部移除。
    /// </summary>
    [DefaultExecutionOrder(20001)]
    public class QingchaoStoryDirector : MonoBehaviour
    {
        public enum Speaker { Narration, HanYu, ZhuShi, ZhiFu }

        [System.Serializable]
        public class Beat
        {
            [Tooltip("谁在说。Narration = 旁白，不带动角色动作")]
            public Speaker speaker = Speaker.Narration;
            public AudioClip clip;
            [TextArea(1, 3)]
            [Tooltip("字幕文本，留空则不显示字幕")]
            public string subtitle;
            [Tooltip("这句播完额外停顿（秒）")]
            public float pauseAfter = 0.35f;
        }

        [Header("角色")]
        [SerializeField] QcCharacterActor hanYu;
        [SerializeField] QcCharacterActor zhuShi;
        [SerializeField] QcCharacterActor zhiFu;

        [Header("旁白")]
        [Tooltip("旁白用独立音源，2D 播放，避免跟随角色位置衰减")]
        [SerializeField] AudioSource narrationSource;
        [Tooltip("留空则自动在场景里找")]
        [SerializeField] SubtitlePlayer subtitlePlayer;

        [Header("剧情段")]
        [SerializeField] List<Beat> beats = new List<Beat>();

        [Header("选项")]
        [SerializeField] bool playOnStart = true;
        [Tooltip("进场后延迟多久开始（秒）")]
        [SerializeField] float startDelay = 0.6f;
        [Tooltip("句与句之间额外的呼吸间隔（秒）")]
        [SerializeField] float gapBetween = 0.15f;

        [Header("诊断")]
        [Tooltip("把超长帧（>50ms）统计进 Console，方便定位卡顿发生在哪一句")]
        [SerializeField] bool logSlowFrames = true;

        // ---------------- 运行时状态 ----------------
        Coroutine routine;

        // 诊断计数
        int slowFrames;
        float worstFrameMs;

        // 预先过滤好的节拍（不含空 clip）与它在 beats 里的原始下标
        readonly List<Beat> order = new List<Beat>();
        readonly List<int> orderIndex = new List<int>();

        public bool IsPlaying { get; private set; }
        public int CurrentIndex { get; private set; } = -1;
        public string CurrentSubtitle { get; private set; }

        // ---------------------------------------------------------------- 生命周期

        void Start()
        {
            ResolveRefs();
            HideStrayShotCamera();
            if (playOnStart) Play();
        }

        void ResolveRefs()
        {
            if (subtitlePlayer == null)
            {
                // 场景里可能有两套（民国 / 清朝各一份字幕画布），优先用正在激活的那份
                var all = FindObjectsOfType<SubtitlePlayer>(true);
                foreach (var s in all)
                {
                    if (s != null && s.gameObject.activeInHierarchy) { subtitlePlayer = s; break; }
                }
                if (subtitlePlayer == null && all.Length > 0) subtitlePlayer = all[0];
            }
            if (narrationSource == null) narrationSource = GetComponent<AudioSource>();
        }

        /// <summary>
        /// 只是保险：QingchaoStory/Camera 是早期取景用的相机，已经不用了，
        /// 万一有人在编辑器里把它勾回 enabled，这里保证它不会盖一层画面上去。
        /// </summary>
        void HideStrayShotCamera()
        {
            var t = transform.Find("Camera");
            if (t == null) return;
            var cam = t.GetComponent<Camera>();
            if (cam != null && cam.enabled) cam.enabled = false;
            var listener = t.GetComponent<AudioListener>();
            if (listener != null && listener.enabled) listener.enabled = false;
        }

        // ---------------------------------------------------------------- 对外接口

        /// <summary>从头播放整段剧情。</summary>
        [ContextMenu("▶ 播放剧情")]
        public void Play()
        {
            if (routine != null) StopCoroutine(routine);
            routine = StartCoroutine(Run());
        }

        /// <summary>中断剧情，所有角色回待机。</summary>
        [ContextMenu("■ 停止剧情")]
        public void Stop()
        {
            if (routine != null) { StopCoroutine(routine); routine = null; }
            IsPlaying = false;
            CurrentIndex = -1;
            CurrentSubtitle = null;
            IdleAll();
            if (subtitlePlayer != null) subtitlePlayer.HideLine();
            if (narrationSource != null) narrationSource.Stop();
            if (logSlowFrames && (slowFrames > 0 || worstFrameMs > 0f))
                Debug.Log("[剧情] 本次演出超长帧 " + slowFrames + " 次，最慢 " + worstFrameMs.ToString("F0") + " ms");
        }

        void OnDisable()
        {
            if (routine != null) { StopCoroutine(routine); routine = null; }
            IsPlaying = false;
        }

        // ---------------------------------------------------------------- 节拍引擎

        IEnumerator Run()
        {
            IsPlaying = true;
            CurrentIndex = -1;
            CurrentSubtitle = null;
            slowFrames = 0;
            worstFrameMs = 0f;

            Prepare();

            if (startDelay > 0f) yield return WaitSeconds(startDelay);

            for (int i = 0; i < order.Count; i++)
            {
                var b = order[i];
                CurrentIndex = orderIndex[i];
                var actor = Resolve(b.speaker);
                var src = actor != null && actor.Voice != null ? actor.Voice : narrationSource;

                if (actor != null) actor.StartSpeaking();
                IdleOthers(b.speaker);

                CurrentSubtitle = b.subtitle;
                if (subtitlePlayer != null)
                {
                    if (!string.IsNullOrEmpty(b.subtitle)) subtitlePlayer.ShowLine(b.subtitle);
                    else subtitlePlayer.HideLine();
                }

                if (src != null && b.clip != null)
                {
                    src.Stop();
                    src.clip = b.clip;
                    src.loop = false;
                    src.Play();
                }

                // 绝对时间戳等待：不受帧率与 deltaTime 累加漂移影响，也不会像 WaitForSeconds 那样每句分配一次
                double wait = b.clip != null ? b.clip.length : 0.5;
                yield return WaitSeconds((float)wait);

                if (b.pauseAfter > 0f) yield return WaitSeconds(b.pauseAfter);
                if (actor != null) actor.PlayIdle();
                if (subtitlePlayer != null && string.IsNullOrEmpty(NextSubtitle(i))) subtitlePlayer.HideLine();
                if (gapBetween > 0f) yield return WaitSeconds(gapBetween);
            }

            IdleAll();
            if (subtitlePlayer != null) subtitlePlayer.HideLine();
            CurrentSubtitle = null;
            CurrentIndex = -1;
            IsPlaying = false;
            routine = null;

            if (logSlowFrames && (slowFrames > 0 || worstFrameMs > 0f))
                Debug.Log("[剧情] 演出期间超长帧 " + slowFrames + " 次，最慢 " + worstFrameMs.ToString("F0") + " ms");
        }

        /// <summary>过滤空节拍 + 预解码语音（第一次 Play 时解码会造成换句卡顿）。</summary>
        void Prepare()
        {
            order.Clear();
            orderIndex.Clear();
            for (int i = 0; i < beats.Count; i++)
            {
                var b = beats[i];
                if (b == null || b.clip == null) continue;
                order.Add(b);
                orderIndex.Add(i);

                if (b.clip.loadState != AudioDataLoadState.Loaded)
                    b.clip.LoadAudioData();
            }
        }

        void LateUpdate()
        {
            if (!logSlowFrames || !IsPlaying) return;
            float ms = Time.unscaledDeltaTime * 1000f;
            if (ms > 50f) { slowFrames++; if (ms > worstFrameMs) worstFrameMs = ms; }
        }

        IEnumerator WaitSeconds(float seconds)
        {
            if (seconds <= 0f) yield break;
            double end = Time.unscaledTimeAsDouble + seconds;
            while (Time.unscaledTimeAsDouble < end) yield return null;
        }

        string NextSubtitle(int i)
        {
            int next = i + 1;
            return next < order.Count ? order[next].subtitle : null;
        }

        QcCharacterActor Resolve(Speaker s)
        {
            switch (s)
            {
                case Speaker.HanYu: return hanYu;
                case Speaker.ZhuShi: return zhuShi;
                case Speaker.ZhiFu: return zhiFu;
                default: return null;
            }
        }

        void IdleOthers(Speaker keep)
        {
            if (keep != Speaker.HanYu && hanYu != null) hanYu.PlayIdle();
            if (keep != Speaker.ZhuShi && zhuShi != null) zhuShi.PlayIdle();
            if (keep != Speaker.ZhiFu && zhiFu != null) zhiFu.PlayIdle();
        }

        void IdleAll()
        {
            if (hanYu != null) hanYu.PlayIdle();
            if (zhuShi != null) zhuShi.PlayIdle();
            if (zhiFu != null) zhiFu.PlayIdle();
        }
    }
}
