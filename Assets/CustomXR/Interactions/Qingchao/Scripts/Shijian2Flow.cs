using System.Collections;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 清朝第二节（挂在 `QINGCHAO/shijian2` 上）：建桥主事登场讲桥的来历，石墩上的工匠听着。
    ///
    ///   第一节说完 → 0.5 s → 韩愈渐隐 → 本节开始
    ///   主事在 point1 渐显 → 沿 point1→point2 走到 point2（Brutal To Happy Walking）
    ///   到点 → Right Turn 90（片段自带 102.6°，补到精确 90°）→ 面朝石墩，转成 Breathing Idle
    ///   说话：zs_1「凿石为墩，浮舟为梁……」——
    ///         同时石墩上的七八个工匠逐个渐显（Idle）
    ///   zs_2「世人唤它湘子桥，传是韩湘子相助而成。」——
    ///         念到这句（默认 zs_2 第 4.1 s）工匠切 Cheer
    ///   zs_2 说完：主事 Quick Formal Bow，工匠 Clap
    ///   拱手礼播完 + 0.5 s → 全场渐隐
    /// </summary>
    [DisallowMultipleComponent]
    public class Shijian2Flow : MonoBehaviour
    {
        [System.Serializable]
        public class Line
        {
            public AudioClip clip;
            [TextArea(1, 3)] public string subtitle;
        }

        [Header("主事")]
        [SerializeField] Transform zhuShiRoot;
        [SerializeField] QcCharacterActor zhuShiActor;
        [SerializeField] Animator zhuShiAnimator;
        [SerializeField] CharacterFader zhuShiFader;

        [Header("点位")]
        [SerializeField] Transform point1;
        [SerializeField] Transform point2;
        [Tooltip("落脚微调（米）：正数再往下沉一点，负数抬高。地面高度与脚底偏移由 QcGround 自动算，这里只做手工补差")]
        [SerializeField] float footOffset = 0f;

        [Header("语音 / 字幕")]
        [Tooltip("旁白音源（备用；主事有 3D 音源时走他自己的）")]
        [SerializeField] AudioSource narration;
        [Tooltip("留空则自动找相机上的")]
        [SerializeField] SubtitlePlayer subtitle;
        [Tooltip("zs_1 → zs_2")]
        [SerializeField] Line[] lines = new Line[0];

        [Header("工匠")]
        [Tooltip("石墩上的工人根节点，逐个渐显")]
        [SerializeField] Transform[] workers = new Transform[0];
        [SerializeField] string workerIdleState = "Idle";
        [SerializeField] string workerCheerState = "Cheer";
        [SerializeField] string workerClapState = "Clap";
        [Tooltip("相邻工匠渐显的间隔（秒）")]
        [SerializeField] float workerStagger = 0.18f;
        [Tooltip("单个工匠渐显用时（秒）")]
        [SerializeField] float workerFadeDuration = 0.9f;

        [Header("动作状态名")]
        [SerializeField] string walkState = "Walk";
        [SerializeField] string turnState = "TurnRight90";
        [SerializeField] string idleState = "Idle";
        [SerializeField] string bowState = "Bow";

        [Header("节奏 / 参数")]
        [Tooltip("主事渐显用时（秒）")]
        [SerializeField] float fadeInDuration = 1.2f;
        [Tooltip("走路速度（米/秒）")]
        [SerializeField] float walkSpeed = 1.0f;
        [Tooltip("Walk 片段原生速度（米/秒）：0.847 m / 1.3 s × 模型缩放 1.60")]
        [SerializeField] float naturalWalkSpeed = 1.045f;
        [Tooltip("转身角度（度）")]
        [SerializeField] float turnDegrees = 90f;
        [Tooltip("转身收尾过渡（秒）")]
        [SerializeField] float turnBlend = 0.35f;
        [Tooltip("句与句之间的气口（秒）")]
        [SerializeField] float gap = 0.25f;
        [Tooltip("第几句里出现「传是韩湘子相助而成」→ 工匠开始欢呼")]
        [SerializeField] int cheerLineIndex = 1;
        [Tooltip("该句开始后多少秒切欢呼（zs_2 里这句约在第 4.1 s 收尾）")]
        [SerializeField] float cheerCueTime = 4.1f;
        [Tooltip("拱手礼播完后再停留多久才渐隐（秒）")]
        [SerializeField] float lingerAfterBow = 0.5f;
        [Tooltip("全场渐隐用时（秒）")]
        [SerializeField] float fadeOutDuration = 1.0f;

        [Header("下一节")]
        [Tooltip("本节收场后自动开始（第三节：知府讲铁牛）")]
        [SerializeField] Shijian3Flow nextFlow;

        Coroutine routine;
        bool running;

        public bool IsPlaying => running;

        void Awake()
        {
            if (subtitle == null)
            {
                var cam = Camera.main;
                if (cam != null) subtitle = cam.GetComponentInChildren<SubtitlePlayer>(true);
            }
            if (zhuShiActor == null && zhuShiRoot != null) zhuShiActor = zhuShiRoot.GetComponent<QcCharacterActor>();
            if (zhuShiAnimator == null && zhuShiRoot != null) zhuShiAnimator = zhuShiRoot.GetComponentInChildren<Animator>(true);
            if (zhuShiFader == null && zhuShiRoot != null) zhuShiFader = zhuShiRoot.GetComponent<CharacterFader>();

            // 登场前先藏起来
            if (zhuShiFader != null) zhuShiFader.HideImmediate();
            if (zhuShiRoot != null) zhuShiRoot.gameObject.SetActive(false);

            if (workers != null)
                foreach (var w in workers)
                {
                    if (w == null) continue;
                    var f = w.GetComponent<CharacterFader>();
                    if (f != null) f.HideImmediate();
                    w.gameObject.SetActive(false);
                }
        }

        [ContextMenu("▶ 播放第二节")]
        public void Begin()
        {
            if (running) return;
            // 节点若被停用，先激活（SetActive 会同步触发 Awake，引用才拿得到）
            if (!gameObject.activeSelf) gameObject.SetActive(true);
            routine = StartCoroutine(Run());
        }

        void OnDisable()
        {
            if (routine != null) { StopCoroutine(routine); routine = null; }
            running = false;
        }

        IEnumerator Run()
        {
            running = true;

            if (zhuShiRoot == null || point1 == null || point2 == null)
            {
                Debug.LogWarning("[第二节] 主事或点位缺失，跳过");
                running = false;
                routine = null;
                yield break;
            }

            PrepareZhuShi();

            // 渐显 + 走到 point2
            yield return WalkAndFadeIn();

            // 转身 90°
            yield return DoTurn();

            // 说 zs_1 / zs_2，工人渐显与欢呼都挂在这两段上
            bool workersShown = false;
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line == null || line.clip == null) continue;

                var src = zhuShiActor != null && zhuShiActor.Voice != null ? zhuShiActor.Voice : narration;
                if (src != null)
                {
                    src.Stop();
                    src.clip = line.clip;
                    src.loop = false;
                    src.time = 0f;
                    src.Play();
                }
                if (subtitle != null && !string.IsNullOrEmpty(line.subtitle)) subtitle.ShowLine(line.subtitle);

                float dur = line.clip.length;

                // 两句主事台词期间：第一句开始让工匠渐显
                if (!workersShown && i == 0)
                {
                    workersShown = true;
                    StartCoroutine(ShowWorkersRoutine());
                }

                if (i == cheerLineIndex)
                    yield return WaitWithCue(dur, cheerCueTime, CheerWorkers);
                else
                    yield return WaitSeconds(dur);

                if (subtitle != null) subtitle.HideLine();
                if (gap > 0f) yield return WaitSeconds(gap);
            }

            // 拱手礼 + 打掌
            PlayOnActor(bowState, 0.25f);
            SwitchWorkers(workerClapState, 0.3f);

            float bowLen = ClipLength(bowState, 2.3f);
            yield return WaitSeconds(bowLen);
            yield return WaitSeconds(Mathf.Max(0f, lingerAfterBow));

            // 全场渐隐
            yield return FadeOutAll();

            if (zhuShiRoot != null) zhuShiRoot.gameObject.SetActive(false);
            if (workers != null)
                foreach (var w in workers)
                    if (w != null) w.gameObject.SetActive(false);

            running = false;
            routine = null;

            // 接第三节（知府登场）
            if (nextFlow != null) nextFlow.Begin();
        }

        // ---------------------------------------------------------------- 出场

        void PrepareZhuShi()
        {
            zhuShiRoot.gameObject.SetActive(true);
            zhuShiRoot.position = QcGround.PlaceFeet(point1.position, zhuShiRoot, zhuShiAnimator.transform, footOffset);

            Vector3 dir = point2.position - point1.position;
            dir.y = 0f;
            if (dir.sqrMagnitude > 0.0001f)
                zhuShiRoot.rotation = Quaternion.LookRotation(dir.normalized, Vector3.up);

            if (zhuShiFader != null)
            {
                zhuShiFader.SetAlpha(0f);
                zhuShiFader.HideImmediate();
            }

            // 说话期间不要随机比划：动作全部由本流程指定
            if (zhuShiActor != null) zhuShiActor.enabled = false;
        }

        IEnumerator WalkAndFadeIn()
        {
            if (zhuShiFader != null)
            {
                float t = 0f;
                while (t < fadeInDuration)
                {
                    t += Time.deltaTime;
                    zhuShiFader.SetAlpha(Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / fadeInDuration)));
                    yield return null;
                }
                zhuShiFader.SetAlpha(1f);
            }

            Vector3 from = QcGround.PlaceFeet(point1.position, zhuShiRoot, zhuShiAnimator.transform, footOffset);
            Vector3 to = QcGround.PlaceFeet(point2.position, zhuShiRoot, zhuShiAnimator.transform, footOffset);
            var info = new QcWalk.WalkInfo();
            yield return StartCoroutine(QcWalk.WalkTo(zhuShiRoot, zhuShiAnimator, from, to, walkSpeed, naturalWalkSpeed, walkState, info));
            modelRoot = info.model;
            modelBaseLocal = info.modelBaseLocalPosition;
        }

        Transform modelRoot;
        Vector3 modelBaseLocal;

        IEnumerator DoTurn()
        {
            float yaw0 = zhuShiRoot.eulerAngles.y;
            float len = ClipLength(turnState, 1.0f);
            float blend = 0.25f;

            zhuShiAnimator.applyRootMotion = false;
            zhuShiAnimator.speed = 1f;

            // 走路把模型往后抵了一个步幅，转身前先把这段抵偿归零，避免换动作时人往后弹
            CrossFade(turnState, blend);

            if (modelRoot != null)
            {
                // 只收回走路的水平抵偿，保留 y（脚底贴地高度），否则人会沉下去一个脚底偏移
                Vector3 off = modelRoot.localPosition;
                Vector3 done = new Vector3(0f, modelBaseLocal.y, 0f);
                float t0 = 0f;
                while (t0 < blend)
                {
                    t0 += Time.deltaTime;
                    modelRoot.localPosition = Vector3.Lerp(off, done, t0 / blend);
                    yield return null;
                }
                modelRoot.localPosition = done;
            }
            else
            {
                yield return WaitSeconds(blend);
            }

            if (len > blend) yield return WaitSeconds(len - blend);

            // 片段自带约 102.6°，这里让根节点补到精确 90°，姿势同步淡回 Idle
            float dur = Mathf.Max(0.05f, turnBlend);
            CrossFade(idleState, dur);

            float t = 0f;
            while (t < dur)
            {
                t += Time.deltaTime;
                float k = Mathf.SmoothStep(0f, 1f, t / dur);
                zhuShiRoot.rotation = Quaternion.Euler(0f, Mathf.LerpAngle(yaw0, yaw0 + turnDegrees, k), 0f);
                yield return null;
            }
            zhuShiRoot.rotation = Quaternion.Euler(0f, yaw0 + turnDegrees, 0f);
        }

        // ---------------------------------------------------------------- 工匠

        IEnumerator ShowWorkersRoutine()
        {
            if (workers == null || workers.Length == 0) yield break;

            for (int i = 0; i < workers.Length; i++)
            {
                var w = workers[i];
                if (w == null) continue;

                w.gameObject.SetActive(true);
                PlayOn(w, workerIdleState, 0f);
                var fader = w.GetComponent<CharacterFader>();
                if (fader != null) fader.SetAlpha(0f);

                StartCoroutine(FadeWorker(fader));
                if (workerStagger > 0f) yield return WaitSeconds(workerStagger);
            }
        }

        IEnumerator FadeWorker(CharacterFader fader)
        {
            if (fader == null) yield break;
            float t = 0f;
            float dur = Mathf.Max(0.05f, workerFadeDuration);
            while (t < dur)
            {
                t += Time.deltaTime;
                fader.SetAlpha(Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / dur)));
                yield return null;
            }
            fader.SetAlpha(1f);
        }

        void CheerWorkers()
        {
            SwitchWorkers(workerCheerState, 0.25f);
        }

        void SwitchWorkers(string state, float fade)
        {
            if (workers == null || string.IsNullOrEmpty(state)) return;
            foreach (var w in workers)
                if (w != null) PlayOn(w, state, fade);
        }

        IEnumerator FadeOutAll()
        {
            float dur = Mathf.Max(0.05f, fadeOutDuration);
            float t = 0f;
            while (t < dur)
            {
                t += Time.deltaTime;
                float a = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / dur));
                if (zhuShiFader != null) zhuShiFader.SetAlpha(a);
                if (workers != null)
                    foreach (var w in workers)
                    {
                        if (w == null) continue;
                        var f = w.GetComponent<CharacterFader>();
                        if (f != null) f.SetAlpha(a);
                    }
                yield return null;
            }
            if (zhuShiFader != null) zhuShiFader.SetAlpha(0f);
            if (workers != null)
                foreach (var w in workers)
                {
                    if (w == null) continue;
                    var f = w.GetComponent<CharacterFader>();
                    if (f != null) f.SetAlpha(0f);
                }
        }

        // ---------------------------------------------------------------- 工具

        void PlayOnActor(string state, float fade)
        {
            if (zhuShiAnimator == null || string.IsNullOrEmpty(state)) return;
            if (fade > 0f) zhuShiAnimator.CrossFadeInFixedTime(state, fade, 0);
            else zhuShiAnimator.Play(state, 0, 0f);
        }

        void PlayOn(Transform root, string state, float fade)
        {
            if (root == null || string.IsNullOrEmpty(state)) return;
            var anim = root.GetComponentInChildren<Animator>(true);
            if (anim == null) return;
            if (fade > 0f) anim.CrossFadeInFixedTime(state, fade, 0);
            else anim.Play(state, 0, 0f);
        }

        void CrossFade(string state, float duration)
        {
            if (zhuShiAnimator == null || string.IsNullOrEmpty(state)) return;
            zhuShiAnimator.CrossFadeInFixedTime(state, duration, 0);
        }

        float ClipLength(string state, float fallback)
        {
            if (zhuShiAnimator == null || zhuShiAnimator.runtimeAnimatorController == null) return fallback;
            foreach (var c in zhuShiAnimator.runtimeAnimatorController.animationClips)
                if (c != null && c.name == state) return c.length;
            return fallback;
        }

        /// <summary>等 clip 播完，中途到 cueTime 时触发一次回调。</summary>
        IEnumerator WaitWithCue(float duration, float cueTime, System.Action cue)
        {
            double start = Time.unscaledTimeAsDouble;
            bool fired = false;
            while (true)
            {
                double el = Time.unscaledTimeAsDouble - start;
                if (!fired && el >= cueTime) { fired = true; if (cue != null) cue(); }
                if (el >= duration) yield break;
                yield return null;
            }
        }

        IEnumerator WaitSeconds(float seconds)
        {
            if (seconds <= 0f) yield break;
            double end = Time.unscaledTimeAsDouble + seconds;
            while (Time.unscaledTimeAsDouble < end) yield return null;
        }
    }
}
