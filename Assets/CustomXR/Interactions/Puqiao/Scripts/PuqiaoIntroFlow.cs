using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 浮桥开场流程（船夫喊话 → 俯视看开合 → 邀你铺板）。
    ///
    /// 时间线：
    /// 1. 玩家走进桥头的触发区（本物体上的 Trigger / 包围盒）
    /// 2. 船夫三句喊话 CF_1~CF_3（「莫再往前走了 / 浮桥还没合上 / 稍等片刻」）
    /// 3. 镜头平滑升到浮桥正上方俯视（<see cref="PuqiaoCameraFlyover"/>）
    /// 4. **镜头一到位就同时做两件事**：船开始撑开 + 船夫接着讲 CF_4~CF_7。
    ///    以前是「等船全挪完再开口」，中间会冷场二十多秒，所以改成并行。
    /// 5. 讲解说完且船也挪完了，镜头落回玩家视角，CF_8「看明白了吧」
    /// 6. 船合拢（<see cref="PuqiaoBoatChoreography.CloseRoutine"/>：先中间浮船再两侧），
    ///    同时讲 CF_9~CF_10（该合桥了 / 帮我搭把手）
    /// 7. 流程收尾：桥板组 / 缺口提示 / 板槽全部确认启用，玩家可以上手铺板。
    ///    **空气墙不动** —— 它要一直挡到所有桥板铺到位（见 <see cref="PuqiaoBridgeCompleteVoice"/>）。
    /// 8. 开始铺板后：第 1 组到位播 CF_11，第 8 组到位播 CF_12
    ///
    /// 触发体是 <see cref="PuqiaoIntroTrigger"/>（独立物体，踩到即自毁），
    /// 本脚本挂在 `Interact_Puqiao` 上，不能跟着一起销毁，否则协程会断。
    ///
    /// 流程期间会临时压掉 <see cref="PuqiaoAirWall"/> 的劝阻语音：
    /// CF_1 本身就是「莫再往前走了」，再叠一句“莫急莫急”会吵。压的只是语音，墙体照旧挡住玩家。
    /// </summary>
    [DisallowMultipleComponent]
    public class PuqiaoIntroFlow : MonoBehaviour
    {
        [Header("触发")]
        [Tooltip("触发区碰撞体，留空取本物体上的 Collider")]
        [SerializeField] Collider zone;
        [Tooltip("钩上则只触发一次")]
        [SerializeField] bool playOnce = true;

        [Header("引用")]
        [SerializeField] AudioSource voice;
        [SerializeField] SubtitlePlayer subtitle;
        [SerializeField] PuqiaoCameraFlyover flyover;
        [SerializeField] PuqiaoBridgeGate gate;
        [Tooltip("烘焙轨迹回放；有它时优先于下面两个（零运行时决策，完全可复现）")]
        [SerializeField] PuqiaoBoatPathPlayer pathPlayer;
        [Tooltip("勾上才会用烘焙轨迹（BoatPathData.json）。默认关：那份数据是旧船位时代的快照，" +
                 "和新编排的并拢态对不上，回放会把船直接拽走")]
        [SerializeField] bool preferBakedTrack = false;
        [Tooltip("船只开合编排；没有 pathPlayer 时优先于 gate 播放")]
        [SerializeField] PuqiaoBoatChoreography choreography;
        [SerializeField] PlankGhostRegistry registry;
        [SerializeField] PuqiaoAirWall airWall;
        [Tooltip("过船：浮桥让开水道之后从东岸开到西岸，再开远")]
        [SerializeField] PuqiaoGuochuanPass guochuan;
        [Tooltip("船夫动作（Idle / 摆手 / 跪指指挥 / 招手让玩家铺板）")]
        [SerializeField] PuqiaoChuanfuAnimator chuanfuAnim;

        [Header("视觉表现开关")]
        [Tooltip("船开合（含过船）。关掉后船原地不动，开桥画面改用 AIGC 影片表现。")]
        [SerializeField] bool useBoatMotion = false;
        [Tooltip("镜头飞升俯视。关掉后全程留在玩家视角，不再动镜头。")]
        [SerializeField] bool useFlyover = false;
        [Tooltip("开船之前先把桥板组 / 缺口提示 / 板槽收走（整桥解板）。" +
                 "只在 useBoatMotion 打开时生效：船不动就没必要撤板，板留着还能直接铺")]
        [SerializeField] bool retractPlanksBeforeOpening = true;
        [Tooltip("撤板之后停多久再起飞镜头（秒）：让玩家看清板被收走这一拍")]
        [SerializeField] float plankRetractSettle = 0.5f;

        [Header("AIGC 影片（占位 / 可替换）")]
        [Tooltip("开桥影片。换片子只替换它的 clip，不用动流程")]
        [SerializeField] PuqiaoCgVideo cgVideo;
        [Tooltip("播影片代替 CF_4~7 那段讲解画面。关掉则退回纯语音（船不动、镜头不动）")]
        [SerializeField] bool useCgVideo = true;
        [Tooltip("影片播放时船夫是否继续讲 CF_4~7。默认不叠：影片自带原声，两路一起响会糊")]
        [SerializeField] bool talkDuringCg = false;

        [Header("第一段：喊话（CF_1~3）")]
        [SerializeField] AudioClip[] hailClips;
        [SerializeField] string[] hailLines;

        [Header("第二段：俯视讲解（CF_4~7）")]
        [SerializeField] AudioClip[] explainClips;
        [SerializeField] string[] explainLines;
        [Tooltip("船只让开水道要赶在这句语音开口前完成（填 CF_6：过船就在它开口时起航穿过渡口）")]
        [SerializeField] AudioClip finishMoveBeforeClip;
        [Tooltip("船只要比这句语音早多少秒停稳，留一点视觉余量")]
        [SerializeField] float settleLead = 0.15f;

        [Header("第三段：邀你铺板（CF_8~10）")]
        [SerializeField] AudioClip[] inviteClips;
        [SerializeField] string[] inviteLines;

        [Header("铺板反馈")]
        [Tooltip("第 1 组桥板到位（CF_11）")]
        [SerializeField] AudioClip firstPlankClip;
        [SerializeField] string firstPlankLine = "对，就是那个位置，放稳当些。";
        [Tooltip("第 8 组桥板到位（CF_12）")]
        [SerializeField] AudioClip eighthPlankClip;
        [SerializeField] string eighthPlankLine = "好手力，再搭上一块便成了。";

        [Header("空气墙")]
        [Tooltip("流程期间压掉空气墙的\"莫急莫急\"提示：CF_1 已经是\"莫再往前走了\"，叠在一起太吵。墙照旧挡人，只是不出语音")]
        [SerializeField] bool muteAirWallWhileTalking = true;
        [Tooltip("默认不撤墙。挡人的墙只在所有桥板铺到位时由 PuqiaoBridgeCompleteVoice 撤掉，保证玩家搭完才能过桥")]
        [SerializeField] bool openAirWallOnBegin = false;
        [Tooltip("同上，默认不撤。留作调试开关")]
        [SerializeField] bool openAirWallOnFinish = false;
        [Tooltip("收尾时确保启用的容器（桥板组 / 缺口提示 / 板槽），留空自动按路径查找")]
        [SerializeField] GameObject[] plankContainers;

        [Header("节奏")]
        [Tooltip("两句之间的停顿（秒）")]
        [SerializeField] float gap = 0.15f;

        bool started;
        bool flowActive;
        bool watchPlanks;
        bool playedFirst;
        bool playedEighth;
        int totalUnits = -1;

        float busyUntil;

        readonly Queue<(AudioClip clip, string line)> pending = new Queue<(AudioClip, string)>();
        Coroutine queueRoutine;
        CharacterController player;

        public bool HasPlayed => started;
        /// <summary>舞台流程（喊话/俯视/合桥）是否还在跑；铺板反馈排队要看它。</summary>
        public bool FlowActive => flowActive;

        /// <summary>
        /// 这一遍实际可用的烘焙轨迹播放器。`preferBakedTrack` 关掉时恒为 null，
        /// 于是开合一律走 <see cref="PuqiaoBoatChoreography"/> 的新编排。
        /// </summary>
        PuqiaoBoatPathPlayer Track =>
            preferBakedTrack && pathPlayer != null && pathPlayer.isActiveAndEnabled ? pathPlayer : null;

        /// <summary>
        /// 这句船夫话预计说到什么时候（按片段长度算，不看 isPlaying）。
        /// 收尾的感谢语音用它排队，避免和船夫同时开口；音频设备异常时也不会误判成"已经说完了"。
        /// </summary>
        public float BusyUntil => busyUntil;

        void Awake()
        {
            if (zone == null)
            {
                // 触发体是独立物体（挂在 InteractEvents 下，不跟船夫走），先扫场景再按路径兜
                var trigComp = FindFirstObjectByType<PuqiaoIntroTrigger>(FindObjectsInactive.Include);
                if (trigComp != null) zone = trigComp.GetComponent<Collider>();
                if (zone == null)
                {
                    var trig = GameObject.Find("InteractEvents/IntroTrigger");
                    if (trig != null) zone = trig.GetComponent<Collider>();
                }
            }
            if (zone == null) zone = GetComponent<Collider>();
            if (flyover == null) flyover = FindFirstObjectByType<PuqiaoCameraFlyover>(FindObjectsInactive.Include);
            if (gate == null) gate = FindFirstObjectByType<PuqiaoBridgeGate>(FindObjectsInactive.Include);
            if (choreography == null) choreography = FindFirstObjectByType<PuqiaoBoatChoreography>(FindObjectsInactive.Include);
            if (preferBakedTrack && pathPlayer == null) pathPlayer = FindFirstObjectByType<PuqiaoBoatPathPlayer>(FindObjectsInactive.Include);
            if (registry == null) registry = FindFirstObjectByType<PlankGhostRegistry>(FindObjectsInactive.Include);
            if (airWall == null) airWall = FindFirstObjectByType<PuqiaoAirWall>(FindObjectsInactive.Include);
            if (guochuan == null) guochuan = FindFirstObjectByType<PuqiaoGuochuanPass>(FindObjectsInactive.Include);
            if (chuanfuAnim == null) chuanfuAnim = FindFirstObjectByType<PuqiaoChuanfuAnimator>(FindObjectsInactive.Include);
            if (cgVideo == null) cgVideo = FindFirstObjectByType<PuqiaoCgVideo>(FindObjectsInactive.Include);
            if (subtitle == null) subtitle = FindFirstObjectByType<SubtitlePlayer>(FindObjectsInactive.Include);
            if (voice == null)
            {
                var cf = GameObject.Find("InteractEvents/Interact_Puqiao/chuanfu");
                if (cf != null) voice = cf.GetComponent<AudioSource>();
            }
            player = FindFirstObjectByType<CharacterController>(FindObjectsInactive.Include);
            if (plankContainers == null || plankContainers.Length == 0)
                plankContainers = FindPlankContainers();

            // 场景里没接这句时按名字兜一次（CF_6 是"桥撑开了、船要过"那一句）。
            // 找不到就退回第三句；再不行就不做时点对齐，按原速播。
            if (finishMoveBeforeClip == null && explainClips != null)
            {
                foreach (var c in explainClips)
                    if (c != null && c.name.Replace("_", "").ToUpperInvariant().EndsWith("CF6"))
                    { finishMoveBeforeClip = c; break; }
                if (finishMoveBeforeClip == null && explainClips.Length >= 3)
                    finishMoveBeforeClip = explainClips[2];
            }
        }

        void Start()
        {
            // 场景里这几个容器万一被存成了失活状态，铺板整条链（抓取/提示/铺满判定）都会哑掉。
            // 这里开机就先保一手。
            EnsurePlankReady();
        }

        void Update()
        {
            if (!started && PlayerInside()) Begin();
            if (watchPlanks) WatchPlanks();
        }

        /// <summary>玩家包围盒是否踩进触发区。</summary>
        bool PlayerInside()
        {
            if (zone == null || !zone.enabled) return false;
            var b = zone.bounds;
            b.Expand(0.05f);
            return b.Intersects(PlayerBounds());
        }

        Bounds PlayerBounds()
        {
            if (player != null && player.enabled && player.gameObject.activeInHierarchy) return player.bounds;
            var cam = Camera.main;
            if (cam == null) return new Bounds(Vector3.zero, Vector3.zero);
            return new Bounds(cam.transform.position - cam.transform.up * 0.85f, new Vector3(0.7f, 1.7f, 0.7f));
        }

        /// <summary>开始整套开场流程（重复调用只跑一次）。</summary>
        public void Begin()
        {
            if (started && playOnce) return;
            started = true;
            flowActive = true;

            if (openAirWallOnBegin && airWall != null)
            {
                airWall.SetSuppressed(true);
                airWall.Open();
            }

            StartCoroutine(RunFlow());
        }

        IEnumerator RunFlow()
        {
            // 船夫在喊"莫再往前走了"，先把空气墙那句重复的劝阻压掉（墙本身照旧挡人）
            if (muteAirWallWhileTalking && airWall != null) airWall.SetSuppressed(true);

            // 摆手：别往前走了（CF_1~3）—— 播完会自己回到呼吸待机
            if (chuanfuAnim != null) chuanfuAnim.PlayDismiss();

            yield return PlaySequence(hailClips, hailLines);          // CF_1~3

            // ---- 撤板：整座浮桥要解开，先把桥板 / 缺口提示 / 板槽收走 ----
            // 顺序按玩家要求：撤板 → 镜头起飞 → 两侧泊船离位 → 中间浮船让开 → 商船过。
            // 只在这一遍真的动船时才撤；走 AIGC 影片那条路时桥不动，板得留着。
            if (useBoatMotion && retractPlanksBeforeOpening)
            {
                HidePlankContainers();
                if (plankRetractSettle > 0f) yield return new WaitForSeconds(plankRetractSettle);
            }

            // ---- 镜头升到俯视 ----
            // 切换视角开始就在指挥船：跪着指点（播完停在末帧，一直保持到船挪完）
            if (useFlyover && flyover != null)
            {
                if (chuanfuAnim != null) chuanfuAnim.PlayPoint();
                yield return flyover.FlyToOverview();
            }

            // ---- 开桥 + 讲解 ----
            // 现在**默认不开船、不飞镜头**：开桥画面由 AIGC 影片替代，船保持合拢停在原地。
            // 两个开关（useBoatMotion / useFlyover）打开就能回到原来的现场演示。
            if (useBoatMotion)
            {
                // 镜头一到位：船立刻开始撑开，船夫同时开口讲 CF_4~7。
                // 两者并行，不再等船挪完才说话。
                //
                // 但收尾时刻要对上语音：三组船「让开水道」必须赶在 finishMoveBeforeClip（CF_6）
                // 开口之前完成 —— 那一刻过船要起航穿过渡口（见 GuochuanAfterOpen）。
                // 编排原表 14.65 s，而 CF_6 在 CF_4 起 10.07 s 就开口，所以按语音时点反算倍率。
                PlanBoatMove(out float moveDelay, out float moveRate);

                Coroutine explain = StartCoroutine(PlaySequence(explainClips, explainLines));
                Coroutine open = StartCoroutine(OpenBoats(moveDelay, moveRate));

                // 浮桥让开水道之后再放那条过船：它自己开，不参与主流程等待
                // （镜头落回玩家视角之后它还在往远处开）
                // 注意：这里不能把 open 这个 Coroutine 传进去 —— Unity 只允许一个协程等同一个
                // Coroutine，第二个会报 "Another coroutine is already waiting for this coroutine!"
                // 并且永远收不到恢复（下面 yield return open 就是第一个等待者）。
                StartCoroutine(GuochuanAfterOpen());

                yield return explain;      // 讲解说完
                yield return open;         // 再确保船也全都挪到位了
            }
            else if (useCgVideo && cgVideo != null)
            {
                // ---- AIGC 影片：开桥这一段不用真船动，画面交给成片 ----
                // 这就是留给后续换片的口子：只替换 PuqiaoCgVideo 上的 VideoClip，
                // 渐入渐出、-15 dB 音量、播完自己回流程，都由组件内部处理。
                // 影片通常是 30~40 s 的成片，比 CF_4~7 那几句长，所以默认不再叠船夫的讲解
                // （talkDuringCg 钩上才会两边同时来）。
                if (talkDuringCg && explainClips != null && explainClips.Length > 0)
                {
                    Coroutine talk = StartCoroutine(PlaySequence(explainClips, explainLines));
                    yield return cgVideo.PlayRoutine();
                    yield return talk;          // 影片比讲解短时，把剩下的话听完再往下走
                }
                else
                {
                    yield return cgVideo.PlayRoutine();
                }
            }
            else
            {
                yield return PlaySequence(explainClips, explainLines);   // CF_4~7，船不动
            }

            // 船挪完、镜头要落回了，指挥姿势收起来回到待机
            if (chuanfuAnim != null) chuanfuAnim.PlayIdle();

            // 落回玩家视角，但**先不放出桥板组**：船这会儿还没归位，
            // 桥板放早了会直接浮在水面上（等合桥完成后再放，见下面收尾）。
            if (useFlyover && flyover != null) yield return flyover.FlyBack(false);  // 落回玩家视角

            // CF_8「看明白了吧」→ 播到 CF_9「咱们也该把桥合上了」时并行开始合桥，
            // PlaySequence 结尾会等合桥彻底收尾（CF_10 说完之后可能还要再等几秒船靠稳）。
            yield return PlaySequence(inviteClips, inviteLines, startClose: useBoatMotion ? 1 : 0);

            // 兜底：万一 invite 的句子不足两句、没触发上面那条合桥，这里补一次。
            // 已经合拢时 EnsureClosed 直接返回 —— 以前这里无条件再调一次 CloseBoats()，
            // 船会先瞬移回散开位再合一遍，就是玩家看到的"归位了两次"。
            if (useBoatMotion) yield return EnsureClosed();

            // ---- 收尾：把铺板要用的东西都交还给玩家 ----
            // 桥板交给玩家之前先招手：叫玩家过来搭板（循环，放上第一块后回待机）
            if (chuanfuAnim != null) chuanfuAnim.PlayWave();
            // **船全部归位之后**才放出 CHUANBAN / PlankGhosts / PlankSockets ——
            // 提前放会看到木板悬在水面上（桥还没合上，板底下是空的）。
            if (flyover != null) flyover.RestoreContainers();
            // 注意：这里**不撤空气墙**。墙要留到"所有桥板铺到位"，
            // 由 PuqiaoBridgeCompleteVoice 监听 PlankGhostRegistry.AllPlacedReached 后再撤。
            EnsurePlankReady();
            if (openAirWallOnFinish && airWall != null) airWall.Open();

            flowActive = false;
            // 流程说完，把空气墙的"莫急莫急"提示还给它：玩家这期间去撞墙还能听到劝阻
            if (airWall != null) airWall.SetSuppressed(false);
            watchPlanks = true;

            DrainIfIdle();
        }

        /// <summary>
        /// 船让开：有编排就走编排（可指定倍率），否则退回老的船闸动画。
        /// </summary>
        IEnumerator OpenBoats(float delay = 0f, float rate = -1f)
        {
            boatsOpenDone = false;
            if (delay > 0f) yield return new WaitForSeconds(delay);
            var track = Track;
            if (track != null) yield return track.OpenRoutine(rate);
            else if (choreography != null) yield return choreography.OpenRoutine(rate);
            else if (gate != null) yield return gate.OpenRoutine();
            boatsOpenDone = true;
        }

        /// <summary>开桥这一遍是否已经播完（给过船协程看，避免两个协程等同一个 Coroutine）。</summary>
        bool boatsOpenDone = true;

        /// <summary>
        /// 算这一遍开桥该怎么播，让它正好在 <see cref="finishMoveBeforeClip"/> 开口前收尾。
        /// 原速来得及就晚点起（不动速度）；来不及才提速（上限 <see cref="maxMoveRate"/>）。
        /// 只改播放速度/起点，航线几何一字不动，所以不会撞。
        /// </summary>
        void PlanBoatMove(out float delay, out float rate)
        {
            delay = 0f;
            rate = 1f;
            var track = Track;
            if (choreography == null && track == null) return;

            float target = SequenceStartTime(explainClips, finishMoveBeforeClip);
            float natural = track != null ? track.PlanDuration : choreography.PlanDuration;
            if (target <= 0.2f || natural <= 0.1f) return;

            // 留一点余量：船先停稳，语音再开口
            float budget = Mathf.Max(0.2f, target - settleLead);

            // 视觉真实优先：**不再为了赶语音把船提速**。
            // 原速来得及就晚点起航；来不及就照原速走，宁可让船慢慢挪完，
            // 也不要开成飞艇（玩家明确要求「总时长先不用管」）。
            delay = Mathf.Max(0f, budget - natural);
            rate = 1f;
        }

        /// <summary>某段连播里，<paramref name="target"/> 这句开口的时刻（相对这段开始），找不到返回 -1。</summary>
        float SequenceStartTime(AudioClip[] clips, AudioClip target)
        {
            if (clips == null || target == null) return -1f;
            float t = 0f;
            for (int i = 0; i < clips.Length; i++)
            {
                var c = clips[i];
                if (c == null) continue;
                if (c == target) return t;
                t += c.length + gap;
            }
            return -1f;
        }

        /// <summary>船合拢：同上。</summary>
        IEnumerator CloseBoats()
        {
            var track = Track;
            if (track != null) yield return track.CloseRoutine();
            else if (choreography != null) yield return choreography.CloseRoutine();
            else if (gate != null) yield return gate.CloseRoutine();
        }

        /// <summary>
        /// 等浮桥让开水道（<see cref="OpenBoats"/> 跑完）之后，把过船放出去。
        /// 故意不参与主流程等待：镜头落回玩家视角时它还在往远处开。
        ///
        /// 这里**轮询标志位**而不是 `yield return` 那个 Coroutine：Unity 一个 Coroutine
        /// 只允许一个等待者，主流程已经在等它了，第二个等待者会永久挂起。
        /// </summary>
        IEnumerator GuochuanAfterOpen()
        {
            while (!boatsOpenDone) yield return null;
            if (guochuan == null) yield break;
            yield return guochuan.PassRoutine();
        }

        /// <summary>
        /// 确保船已合拢，**已经合拢就不再播一遍**。
        /// 每次合桥要 14.7 秒，重复播一遍玩家能明显看到船又散开再靠回来。
        /// </summary>
        IEnumerator EnsureClosed()
        {
            var track = Track;
            if (track != null)
            {
                if (track.IsOpen) yield return track.CloseRoutine();
                yield break;
            }
            if (choreography != null)
            {
                if (choreography.IsOpen) yield return choreography.CloseRoutine();
                yield break;
            }
            if (gate != null && gate.IsOpen) yield return gate.CloseRoutine();
        }

        /// <summary>
        /// 连播一段语音。startClose 不为 0 时，播到第 startClose 句时并行开始合桥，
        /// 让「咱们也该把桥合上了」和船靠拢对上。
        /// </summary>
        IEnumerator PlaySequence(AudioClip[] clips, string[] lines, int startClose = 0)
        {
            if (clips == null) yield break;

            Coroutine close = null;
            for (int i = 0; i < clips.Length; i++)
            {
                if (startClose > 0 && i == startClose && close == null)
                    close = StartCoroutine(CloseBoats());

                string line = lines != null && i < lines.Length ? lines[i] : null;
                yield return PlayOnce(clips[i], line);
            }

            if (close != null) yield return close;
        }

        IEnumerator PlayOnce(AudioClip clip, string line)
        {
            if (clip == null || voice == null) yield break;

            busyUntil = Time.time + clip.length + gap;

            voice.Stop();
            voice.clip = clip;
            voice.time = 0f;
            voice.Play();

            if (subtitle != null && !string.IsNullOrEmpty(line))
                subtitle.Play(new[] { new SubtitleLine { start = 0f, end = 0f, text = line } }, voice);

            yield return null;

            // 正常情况等音频播完；如果音频设备异常（编辑器没声卡时会 Play 即停），
            // 退化成按片段长度计时，保证整段流程的节奏不走形
            float elapsed = 0f;
            float limit = clip.length + 0.1f;
            while (elapsed < limit && (voice == null || voice.isPlaying || elapsed < 0.05f))
            {
                elapsed += Time.deltaTime;
                yield return null;
            }

            if (gap > 0f) yield return new WaitForSeconds(gap);
        }

        // ---------------- 铺板准备 / 反馈 ----------------

        /// <summary>
        /// 桥板组 / 缺口提示 / 板槽。必须在**民国区**里找 ——
        /// 清朝区有一套同名容器，短路径 `GameObject.Find` 会拿到那一份，
        /// 结果流程收尾"放出桥板"放的是远处的板，玩家眼前仍然空着。
        /// </summary>
        /// <summary>
        /// 把桥板组 / 缺口提示 / 板槽收起来（整桥解板，给船让路）。
        ///
        /// 恢复交给 <see cref="PuqiaoCameraFlyover.RestoreContainers"/>：镜头起飞时它会把这三个
        /// 容器记进自己的隐藏列表，落回 + 合桥完成后统一放回，所以这里只管藏。
        /// （即使不飞镜头，收尾的 <see cref="EnsurePlankReady"/> 也会兜一次。）
        /// </summary>
        public void HidePlankContainers()
        {
            if (plankContainers == null || plankContainers.Length == 0)
                plankContainers = FindPlankContainers();

            foreach (var go in plankContainers)
            {
                if (go == null) continue;
                if (go.activeSelf) go.SetActive(false);
            }
        }

        static GameObject[] FindPlankContainers()
        {
            return PuqiaoRefs.PlankContainers();
        }

        /// <summary>
        /// 确保桥板组 / 缺口提示 / 板槽都是启用状态，并让缺口登记表重新收集一次。
        /// 俯视镜头回来、或者场景被存成失活时都靠这一步兜底。
        /// </summary>
        public void EnsurePlankReady()
        {
            if (plankContainers == null || plankContainers.Length == 0)
                plankContainers = FindPlankContainers();

            foreach (var go in plankContainers)
            {
                if (go == null) continue;
                if (!go.activeSelf) go.SetActive(true);
            }

            if (registry == null) registry = FindFirstObjectByType<PlankGhostRegistry>(FindObjectsInactive.Include);
            if (registry != null)
            {
                registry.Rebuild();
                registry.ResetCompletion();
            }
        }

        void WatchPlanks()
        {
            if (registry == null) return;
            if (totalUnits < 0) totalUnits = registry.Ghosts != null ? registry.Ghosts.Length : 0;
            if (totalUnits <= 0) return;

            int placed = totalUnits - registry.MissingCount;

            if (!playedFirst && placed >= 1)
            {
                playedFirst = true;
                Speak(firstPlankClip, firstPlankLine);
                // 玩家已经动手了，船夫收起招手，回到呼吸待机
                if (chuanfuAnim != null) chuanfuAnim.PlayIdle();
            }

            // 「再搭上一块便成了」要正好卡在只剩一组时（原来硬编码 8，是 9 组时代的 total-1）
            if (!playedEighth && placed >= Mathf.Max(1, totalUnits - 1))
            {
                playedEighth = true;
                Speak(eighthPlankClip, eighthPlankLine);
            }
        }

        /// <summary>插播一句（主流程在跑时排队，跑完再念）。</summary>
        void Speak(AudioClip clip, string line)
        {
            if (clip == null) return;
            pending.Enqueue((clip, line));
            DrainIfIdle();
        }

        void DrainIfIdle()
        {
            if (flowActive || queueRoutine != null || pending.Count == 0) return;
            queueRoutine = StartCoroutine(DrainQueue());
        }

        IEnumerator DrainQueue()
        {
            while (pending.Count > 0)
            {
                var item = pending.Dequeue();
                yield return PlayOnce(item.clip, item.line);
            }
            queueRoutine = null;
        }

        // ---------------- 调试 ----------------

        [ContextMenu("Debug 从头播一遍")]
        void DebugBegin()
        {
            started = false;
            playedFirst = false;
            playedEighth = false;
            watchPlanks = false;
            Begin();
        }

        [ContextMenu("Debug 播放 CF_11")]
        void DebugFirst() => Speak(firstPlankClip, firstPlankLine);

        [ContextMenu("Debug 播放 CF_12")]
        void DebugEighth() => Speak(eighthPlankClip, eighthPlankLine);

        [ContextMenu("Debug 启用铺板容器")]
        void DebugEnsurePlanks() => EnsurePlankReady();
    }
}
