using System.Collections;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 清朝第三节（挂在 `QINGCHAO/shijian3` 上）：知府登场讲铁牛镇桥，石墩上两个工匠推拉铁牛。
    ///
    ///   第二节收场（主事与众工匠渐隐）后自动开始
    ///   知府在 point1 渐显，边走边显（Walking）→ 沿 point1→point2 走到 point2
    ///   到点 → Right Turn 90（片段自带 102.6°，补到精确 90°）→ 面朝石墩
    ///   说 zf_1「韩江洪浪不息，桥屡遭摧折。」——
    ///   说 zf_2「今铸鉎牛，坐镇桥间，愿风波平息，舟楫常通。」——
    ///         开口前 0.3 s，石墩上的铁牛先出现（实心模型只能硬切）
    ///         开口同时，两个工匠渐显：一个推、一个拉铁牛
    ///   话音落 → 0.5 s → 全场渐隐 → 隐没后播收尾语音（cq_pb_last）
    ///
    /// 说话期间的手势交给 <see cref="QcCharacterActor"/>：控制器里 HeadNod / Idle 之间随机切换。
    /// </summary>
    [DisallowMultipleComponent]
    public class Shijian3Flow : MonoBehaviour
    {
        [System.Serializable]
        public class Line
        {
            public AudioClip clip;
            [TextArea(1, 3)] public string subtitle;
        }

        [Header("知府")]
        [SerializeField] Transform zhiFuRoot;
        [SerializeField] QcCharacterActor zhiFuActor;
        [SerializeField] Animator zhiFuAnimator;
        [SerializeField] CharacterFader zhiFuFader;

        [Header("点位")]
        [Tooltip("出场点，同时是走位起点")]
        [SerializeField] Transform point1;
        [Tooltip("走位终点，也是转身说话的位置")]
        [SerializeField] Transform point2;

        [Header("语音 / 字幕")]
        [Tooltip("旁白音源（备用；知府有自己的 3D 音源时走他自己的）")]
        [SerializeField] AudioSource narration;
        [Tooltip("留空则自动找相机上的")]
        [SerializeField] SubtitlePlayer subtitle;
        [Tooltip("zf_1 → zf_2")]
        [SerializeField] Line[] lines = new Line[0];

        [Header("工匠 / 铁牛")]
        [Tooltip("铁牛根节点：本节开始前藏起来，zf_2 开口前 oxLeadTime 秒出现")]
        [SerializeField] Transform oxRoot;
        [Tooltip("铁牛比 zf_2 提前多少秒出现（秒）")]
        [SerializeField] float oxLeadTime = 0.3f;
        [Tooltip("石墩上的两个工匠根节点")]
        [SerializeField] Transform[] craftsmen = new Transform[0];
        [Tooltip("与 craftsmen 一一对应：推 / 拉 的状态名")]
        [SerializeField] string[] craftsmanStates = { "Push", "Pull" };
        [Tooltip("两个工匠之间的渐显间隔（秒）")]
        [SerializeField] float craftsmanStagger = 0.35f;

        [Header("动作状态名")]
        [SerializeField] string walkState = "Walk";
        [SerializeField] string turnState = "TurnRight90";
        [SerializeField] string idleState = "Idle";

        [Header("节奏 / 参数")]
        [Tooltip("知府渐显用时（秒）")]
        [SerializeField] float fadeInDuration = 1.2f;
        [Tooltip("走路速度（米/秒）")]
        [SerializeField] float walkSpeed = 1.0f;
        [Tooltip("Walk 片段原生速度（米/秒）：髋部 1.064 单位 / 1.5 s × 模型缩放 1.591")]
        [SerializeField] float naturalWalkSpeed = 1.128f;
        [Tooltip("转身角度（度）")]
        [SerializeField] float turnDegrees = 90f;
        [Tooltip("转身收尾过渡（秒）")]
        [SerializeField] float turnBlend = 0.35f;
        [Tooltip("句与句之间的气口（秒）")]
        [SerializeField] float gap = 0.25f;
        [Tooltip("第几句开始时工匠渐显（0 基；zf_2 是第 2 句 → 1）")]
        [SerializeField] int craftsmenCueLine = 1;
        [Tooltip("话音落之后再停留多久才渐隐（秒）")]
        [SerializeField] float fadeOutDelay = 0.5f;
        [Tooltip("全场渐隐用时（秒）")]
        [SerializeField] float fadeOutDuration = 1.0f;

        [Header("收尾")]
        [Tooltip("全场渐隐消失后播放的语音（可留空）；走本物体上的 2D 音源")]
        [SerializeField] AudioClip endingClip;
        [Tooltip("收尾语音的字幕（可留空）")]
        [TextArea(1, 3)] [SerializeField] string endingSubtitle;

        [Header("脚底对齐")]
        [Tooltip("Walk 姿势下脚底距根节点的高度（米），实测 0.1379")]
        [SerializeField] float walkFootOffset = 0.1379f;
        [Tooltip("Idle / HeadNod / 转身姿势下脚底距根节点的高度（米），实测 0.1606")]
        [SerializeField] float idleFootOffset = 0.1606f;

        Coroutine routine;
        bool running;
        Transform modelRoot;
        Vector3 modelBaseLocal;
        AudioSource endingSource;

        public bool IsPlaying => running;

        void Awake()
        {
            if (subtitle == null)
            {
                var cam = Camera.main;
                if (cam != null) subtitle = cam.GetComponentInChildren<SubtitlePlayer>(true);
            }
            if (zhiFuActor == null && zhiFuRoot != null) zhiFuActor = zhiFuRoot.GetComponent<QcCharacterActor>();
            if (zhiFuAnimator == null && zhiFuRoot != null) zhiFuAnimator = zhiFuRoot.GetComponentInChildren<Animator>(true);
            if (zhiFuFader == null && zhiFuRoot != null) zhiFuFader = zhiFuRoot.GetComponent<CharacterFader>();

            HideAll();
        }

        void HideAll()
        {
            if (zhiFuFader != null) zhiFuFader.HideImmediate();
            if (zhiFuRoot != null) zhiFuRoot.gameObject.SetActive(false);

            // 铁牛整节开始前就不该在场上（玩家穿越过来看到的是空石墩）
            if (oxRoot != null) oxRoot.gameObject.SetActive(false);

            if (craftsmen != null)
                foreach (var c in craftsmen)
                {
                    if (c == null) continue;
                    var f = c.GetComponent<CharacterFader>();
                    if (f != null) f.HideImmediate();
                    c.gameObject.SetActive(false);
                }
        }

        [ContextMenu("▶ 播放第三节")]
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

            if (zhiFuRoot == null || point1 == null || point2 == null)
            {
                Debug.LogWarning("[第三节] 知府或点位缺失，跳过");
                running = false;
                routine = null;
                yield break;
            }

            PrepareZhiFu();

            // 渐显 + 走到 point2
            yield return WalkAndFadeIn();

            // 转身 90° 面向石墩，同时把脚底高度换成站立基准
            yield return DoTurn();

            // 说 zf_1 / zf_2；第二句开口时工匠渐显
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line == null || line.clip == null) continue;

                var src = zhiFuActor != null && zhiFuActor.Voice != null ? zhiFuActor.Voice : narration;
                if (src != null)
                {
                    src.Stop();
                    src.clip = line.clip;
                    src.loop = false;
                    src.time = 0f;
                    src.Play();
                }
                if (subtitle != null && !string.IsNullOrEmpty(line.subtitle)) subtitle.ShowLine(line.subtitle);

                // 边说话边随机比划（HeadNod / Idle）
                if (zhiFuActor != null) zhiFuActor.StartSpeaking();

                if (i == craftsmenCueLine)
                {
                    StartCoroutine(ShowCraftsmenRoutine());
                    // 兜底：cue 就是第一句（没有「前一句」可提前）时，这里补上
                    if (oxRoot != null && !oxRoot.gameObject.activeSelf) oxRoot.gameObject.SetActive(true);
                }

                // 铁牛要比工匠（zf_2 开口）再早一点出现：在上一句的尾巴上做 cue
                float dur = line.clip.length;
                if (oxRoot != null && i + 1 == craftsmenCueLine && !oxRoot.gameObject.activeSelf)
                {
                    // 牛出现 → zf_2 开口 之间要正好 oxLeadTime 秒，其中 gap 属于句间气口
                    float lead = Mathf.Clamp(oxLeadTime - gap, 0f, dur);
                    yield return WaitSeconds(dur - lead);
                    oxRoot.gameObject.SetActive(true);
                    yield return WaitSeconds(lead);
                }
                else
                {
                    yield return WaitSeconds(dur);
                }

                if (subtitle != null) subtitle.HideLine();
                if (gap > 0f) yield return WaitSeconds(gap);
            }

            if (zhiFuActor != null) zhiFuActor.PlayIdle();

            // 话音落 + 0.5 s → 全部渐隐
            yield return WaitSeconds(Mathf.Max(0f, fadeOutDelay));
            yield return FadeOutAll();

            HideAll();

            // 全场隐没后再播收尾语音（2D，不依赖任何人物音源）
            yield return PlayEnding();

            running = false;
            routine = null;
        }

        IEnumerator PlayEnding()
        {
            if (endingClip == null) yield break;

            if (endingSource == null)
            {
                endingSource = gameObject.AddComponent<AudioSource>();
                endingSource.playOnAwake = false;
                endingSource.spatialBlend = 0f;
                endingSource.dopplerLevel = 0f;
            }
            endingSource.Stop();
            endingSource.clip = endingClip;
            endingSource.loop = false;
            endingSource.time = 0f;
            endingSource.Play();

            if (subtitle != null && !string.IsNullOrEmpty(endingSubtitle)) subtitle.ShowLine(endingSubtitle);

            // 等它念完（留 0.3 s 尾巴，避免最后一个字被切）
            yield return WaitSeconds(endingClip.length + 0.3f);

            if (subtitle != null) subtitle.HideLine();
        }

        // ---------------------------------------------------------------- 出场 / 走位

        void PrepareZhiFu()
        {
            zhiFuRoot.gameObject.SetActive(true);
            zhiFuRoot.position = Grounded(point1.position, walkFootOffset);

            Vector3 dir = point2.position - point1.position;
            dir.y = 0f;
            if (dir.sqrMagnitude > 0.0001f)
                zhiFuRoot.rotation = Quaternion.LookRotation(dir.normalized, Vector3.up);

            if (zhiFuFader != null)
            {
                zhiFuFader.SetAlpha(0f);
                zhiFuFader.HideImmediate();
            }

            // 走路 / 转身期间不要随机比划：动作全部由本流程指定
            if (zhiFuActor != null) zhiFuActor.enabled = false;
        }

        IEnumerator WalkAndFadeIn()
        {
            if (zhiFuFader != null)
            {
                float t = 0f;
                while (t < fadeInDuration)
                {
                    t += Time.deltaTime;
                    zhiFuFader.SetAlpha(Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / fadeInDuration)));
                    yield return null;
                }
                zhiFuFader.SetAlpha(1f);
            }

            Vector3 from = Grounded(point1.position, walkFootOffset);
            Vector3 to = Grounded(point2.position, walkFootOffset);
            var info = new QcWalk.WalkInfo();
            yield return StartCoroutine(QcWalk.WalkTo(zhiFuRoot, zhiFuAnimator, from, to,
                walkSpeed, naturalWalkSpeed, walkState, info));
            modelRoot = info.model;
            modelBaseLocal = info.modelBaseLocalPosition;
        }

        IEnumerator DoTurn()
        {
            float yaw0 = zhiFuRoot.eulerAngles.y;
            float len = ClipLength(turnState, 1.1f);
            float blend = 0.25f;

            zhiFuAnimator.applyRootMotion = false;
            zhiFuAnimator.speed = 1f;

            // 走路把模型往后抵了一个步幅，转身前先把这段抵偿归零，避免换动作时人往后弹
            CrossFade(turnState, blend);

            if (modelRoot != null)
            {
                // 只收回走路的水平抵偿，保留 y（脚底贴地高度）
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

            // 站立姿势脚底比走路高 2.3 cm，顺手把根节点抬回去（转身动作里看不出来）
            float yFrom = zhiFuRoot.position.y;
            float yTo = Grounded(point2.position, idleFootOffset).y;

            float t = 0f;
            while (t < dur)
            {
                t += Time.deltaTime;
                float k = Mathf.SmoothStep(0f, 1f, t / dur);
                zhiFuRoot.position = new Vector3(zhiFuRoot.position.x, Mathf.Lerp(yFrom, yTo, k), zhiFuRoot.position.z);
                zhiFuRoot.rotation = Quaternion.Euler(0f, Mathf.LerpAngle(yaw0, yaw0 + turnDegrees, k), 0f);
                yield return null;
            }
            zhiFuRoot.position = new Vector3(zhiFuRoot.position.x, yTo, zhiFuRoot.position.z);
            zhiFuRoot.rotation = Quaternion.Euler(0f, yaw0 + turnDegrees, 0f);

            // 说话要随机比划，把 actor 重新打开（StartSpeaking 会自己接管状态）
            if (zhiFuActor != null) { zhiFuActor.enabled = true; zhiFuActor.PlayIdle(); }
        }

        // ---------------------------------------------------------------- 工匠

        IEnumerator ShowCraftsmenRoutine()
        {
            if (craftsmen == null || craftsmen.Length == 0) yield break;

            // 铁牛已经由 Run() 提前 cue 过了（zf_2 开口前 oxLeadTime 秒），这里只管工匠
            for (int i = 0; i < craftsmen.Length; i++)
            {
                var c = craftsmen[i];
                if (c == null) continue;

                c.gameObject.SetActive(true);
                string state = craftsmanStates != null && i < craftsmanStates.Length ? craftsmanStates[i] : null;
                if (!string.IsNullOrEmpty(state)) PlayOn(c, state, 0f);

                var fader = c.GetComponent<CharacterFader>();
                if (fader != null) fader.SetAlpha(0f);

                StartCoroutine(FadeOne(fader, fadeInDuration));
                if (craftsmanStagger > 0f && i < craftsmen.Length - 1) yield return WaitSeconds(craftsmanStagger);
            }
        }

        IEnumerator FadeOne(CharacterFader fader, float duration)
        {
            if (fader == null) yield break;
            float t = 0f;
            float dur = Mathf.Max(0.05f, duration);
            while (t < dur)
            {
                t += Time.deltaTime;
                fader.SetAlpha(Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / dur)));
                yield return null;
            }
            fader.SetAlpha(1f);
        }

        IEnumerator FadeOutAll()
        {
            float dur = Mathf.Max(0.05f, fadeOutDuration);
            float t = 0f;
            while (t < dur)
            {
                t += Time.deltaTime;
                float a = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / dur));
                if (zhiFuFader != null) zhiFuFader.SetAlpha(a);
                if (craftsmen != null)
                    foreach (var c in craftsmen)
                    {
                        if (c == null) continue;
                        var f = c.GetComponent<CharacterFader>();
                        if (f != null) f.SetAlpha(a);
                    }
                yield return null;
            }
            if (zhiFuFader != null) zhiFuFader.SetAlpha(0f);
            if (craftsmen != null)
                foreach (var c in craftsmen)
                {
                    if (c == null) continue;
                    var f = c.GetComponent<CharacterFader>();
                    if (f != null) f.SetAlpha(0f);
                }
        }

        // ---------------------------------------------------------------- 工具

        /// <summary>点位常摆在地面之上，先往下打射线拿真实地面，再按脚底偏移把根节点落到位。</summary>
        static Vector3 Grounded(Vector3 marker, float footOffset)
        {
            RaycastHit hit;
            Vector3 ground = marker;
            if (Physics.Raycast(marker + Vector3.up * 2f, Vector3.down, out hit, 6f, ~0, QueryTriggerInteraction.Ignore))
                ground = hit.point;
            ground.y -= footOffset;
            return ground;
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
            if (zhiFuAnimator == null || string.IsNullOrEmpty(state)) return;
            zhiFuAnimator.CrossFadeInFixedTime(state, duration, 0);
        }

        float ClipLength(string state, float fallback)
        {
            if (zhiFuAnimator == null || zhiFuAnimator.runtimeAnimatorController == null) return fallback;
            foreach (var c in zhiFuAnimator.runtimeAnimatorController.animationClips)
                if (c != null && c.name == state) return c.length;
            return fallback;
        }

        IEnumerator WaitSeconds(float seconds)
        {
            if (seconds <= 0f) yield break;
            double end = Time.unscaledTimeAsDouble + seconds;
            while (Time.unscaledTimeAsDouble < end) yield return null;
        }
    }
}
