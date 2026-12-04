using System.Collections;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 两个居民的对话编排：语音按 <see cref="lines"/> 的顺序一句句播，
    /// 轮到谁说话就交给那个 <see cref="TalkingNpc"/>（它会随机挑一个说话动作），
    /// 同时把这句话的中文文本推给相机上的 <see cref="SubtitlePlayer"/>。
    ///
    /// 默认等玩家走近才开演；玩家跑远了会掐断并复位，下次走近从头再来。
    /// </summary>
    [DisallowMultipleComponent]
    public class TalkingConversation : MonoBehaviour
    {
        [System.Serializable]
        public class Line
        {
            [Tooltip("说这句话的人：0 = 数组第 0 个（居民1 / Capsule (1)），1 = 第 1 个（居民2 / Capsule）")]
            [Range(0, 7)] public int speaker;
            [Tooltip("这句话的语音")]
            public AudioClip clip;
            [Tooltip("这句话的字幕文本")]
            [TextArea(1, 3)] public string subtitle;
            [Tooltip("说到这句时转身面向玩家（破第四面墙那种招呼，比如「客官」）")]
            public bool facePlayer;
        }

        [Header("说话的人")]
        [Tooltip("按顺序对应 lines 里的 speaker 下标")]
        [SerializeField] TalkingNpc[] speakers = new TalkingNpc[0];

        [Header("台词（按顺序播）")]
        [SerializeField] Line[] lines = new Line[0];

        [Header("字幕")]
        [Tooltip("留空时运行时自动找场景里的 SubtitlePlayer（挂在 Main Camera 上）")]
        [SerializeField] SubtitlePlayer subtitle;
        [SerializeField] bool showSubtitles = true;

        [Header("播放")]
        [Tooltip("玩家进入范围后等多久开口（秒）")]
        [SerializeField] float startDelay = 1.2f;
        [Tooltip("两句之间留多久气口（秒）")]
        [SerializeField] float gapBetweenLines = 0.45f;
        [Tooltip("整段说完是否从头再来")]
        [SerializeField] bool loop = true;
        [Tooltip("重播前歇多久（秒）")]
        [SerializeField] float loopGap = 6f;
        [Tooltip("转身面向玩家的用时（秒）")]
        [SerializeField] float turnDuration = 0.7f;

        [Header("触发距离")]
        [Tooltip("等玩家走到这个距离内才开口；关掉则场景一加载就聊")]
        [SerializeField] bool waitForListener = true;
        [Tooltip("玩家走到这个距离内开始说话（米）")]
        [SerializeField] float activateRadius = 14f;
        [Tooltip("玩家走远到这个倍数的距离就掐断，下次走近从头再来")]
        [SerializeField] bool resetWhenPlayerLeaves = true;
        [SerializeField] float leaveFactor = 2f;

        [Header("强制听完（空气墙）")]
        [Tooltip("开聊的同时在玩家周围围一圈看不见的墙，听完才放人")]
        [SerializeField] bool cageWhileTalking = true;
        [Tooltip("只有第一轮围；之后玩家再来听就不再拦（免得反复被关住）")]
        [SerializeField] bool cageFirstRoundOnly = true;
        [Tooltip("留空则运行时自动在本物体上挂一个")]
        [SerializeField] TalkingAirWall airWall;

        [Header("任务图标")]
        [Tooltip("两人头顶的任务图标（QuestMarker）；走近显示，开聊时收起，任务做完永久不显示")]
        [SerializeField] QuestMarker questMarker;
        [Tooltip("玩家走到这个距离内才显示任务图标（米）")]
        [SerializeField] float markerVisibleRadius = 30f;

        [Header("听完之后")]
        [Tooltip("整段对话听完后弹任务提示卡")]
        [SerializeField] bool showTaskCard = true;
        [Tooltip("留空则运行时在相机上找 TaskCardDisplay")]
        [SerializeField] TaskCardDisplay taskCard;
        [Tooltip("只在第一次听完时弹（之后再听不再弹）")]
        [SerializeField] bool taskCardOnce = true;
        [Tooltip("提示卡显示时长（秒，含淡入淡出）")]
        [SerializeField] float taskCardSeconds = 2f;
        [Tooltip("弹完提示卡就收尾（不再循环重播）")]
        [SerializeField] bool stopAfterTaskCard = true;

        Coroutine flow;
        Quaternion[] homeRotations;
        Coroutine turnRoutine;
        bool taskCardDone;
        bool talking;       // 正在说台词（这段时间把头顶图标收起来）
        bool markerDone;    // 任务已交付，图标不再出现

        void Awake()
        {
            if (speakers != null)
            {
                homeRotations = new Quaternion[speakers.Length];
                for (int i = 0; i < speakers.Length; i++)
                    if (speakers[i] != null) homeRotations[i] = speakers[i].transform.rotation;
            }
        }

        void OnEnable()
        {
            if (showSubtitles && subtitle == null) subtitle = FindSubtitlePlayer();
            if (showTaskCard && taskCard == null) taskCard = FindTaskCard();
            flow = StartCoroutine(RunFlow());
        }

        /// <summary>头顶任务图标：靠近才亮，说话时收起，交付后不再出现。</summary>
        void Update()
        {
            if (questMarker == null) return;

            bool want = !markerDone && !talking && !TooFar(markerVisibleRadius);
            if (want) questMarker.Show();
            else questMarker.Hide();
        }

        bool TooFar(float radius)
        {
            var t = PlayerCamera();
            if (t == null) return false;
            return Vector3.Distance(t.position, transform.position) > radius;
        }

        void OnDisable()
        {
            if (flow != null) { StopCoroutine(flow); flow = null; }
            if (turnRoutine != null) { StopCoroutine(turnRoutine); turnRoutine = null; }
            if (speakers != null)
                foreach (var s in speakers) if (s != null) s.ShutUp();
            if (subtitle != null) subtitle.HideLine();
            OpenCage();
            if (taskCard != null) taskCard.HideImmediate();
            talking = false;
            if (questMarker != null) questMarker.Hide();
        }

        static TaskCardDisplay FindTaskCard()
        {
#if UNITY_2023_1_OR_NEWER
            return Object.FindFirstObjectByType<TaskCardDisplay>(FindObjectsInactive.Include);
#else
            return Object.FindObjectOfType<TaskCardDisplay>(true);
#endif
        }

        /// <summary>在玩家周围围一圈空气墙，成功返回 true。</summary>
        bool CloseCage()
        {
            if (airWall == null) airWall = GetComponent<TalkingAirWall>();
            if (airWall == null) airWall = gameObject.AddComponent<TalkingAirWall>();

            var cam = PlayerCamera();
            if (cam == null) return false;

            // 以两个人中间为圆心：玩家在圈里怎么走都行，就是走不出这个范围
            airWall.CloseAround(transform.position, cam);
            return airWall.IsClosed;
        }

        void OpenCage()
        {
            if (airWall != null) airWall.Open();
        }

        static SubtitlePlayer FindSubtitlePlayer()
        {
#if UNITY_2023_1_OR_NEWER
            return Object.FindFirstObjectByType<SubtitlePlayer>(FindObjectsInactive.Include);
#else
            return Object.FindObjectOfType<SubtitlePlayer>(true);
#endif
        }

        static Transform PlayerCamera()
        {
            var cam = Camera.main;
            return cam != null ? cam.transform : null;
        }

        bool PlayerTooFar()
        {
            var t = PlayerCamera();
            if (t == null) return false;
            return Vector3.Distance(t.position, transform.position) > activateRadius * Mathf.Max(1f, leaveFactor);
        }

        IEnumerator RunFlow()
        {
            bool firstRound = true;

            while (true)
            {
                // 1) 等玩家进入范围
                if (waitForListener)
                {
                    var t = PlayerCamera();
                    if (t != null)
                    {
                        while (Vector3.Distance(t.position, transform.position) > activateRadius)
                        {
                            t = PlayerCamera();
                            if (t == null) break;
                            yield return new WaitForSeconds(0.4f);
                        }
                    }
                }

                // 2) 复位朝向（上一轮被掐断时可能还朝着玩家）
                yield return ResetPoses();

                // 3) 开聊的同时围墙：玩家只能在圈里听，走不掉
                if (cageWhileTalking && (firstRound || !cageFirstRoundOnly))
                    CloseCage();

                if (startDelay > 0f) yield return new WaitForSeconds(startDelay);

                // 4) 一句一句来
                talking = true;
                bool aborted = false;
                for (int i = 0; i < lines.Length; i++)
                {
                    var line = lines[i];
                    if (line == null || line.clip == null) continue;
                    if (line.speaker < 0 || line.speaker >= speakers.Length) continue;

                    var npc = speakers[line.speaker];
                    if (npc == null) continue;

                    if (line.facePlayer) StartTurn(npc.transform, FacingCamera(npc.transform));

                    npc.Speak(line.clip);
                    if (showSubtitles && subtitle != null) subtitle.ShowLine(line.subtitle);

                    float dur = line.clip.length + gapBetweenLines;
                    float t = 0f;
                    while (t < dur)
                    {
                        if (resetWhenPlayerLeaves && PlayerTooFar()) { aborted = true; break; }
                        t += Time.deltaTime;
                        yield return null;
                    }

                    if (showSubtitles && subtitle != null) subtitle.HideLine();
                    if (aborted) break;
                }

                // 5) 收尾
                talking = false;
                if (showSubtitles && subtitle != null) subtitle.HideLine();

                if (aborted)
                {
                    // 走远被掐断：墙必须拆掉，不然人回不来
                    OpenCage();
                    foreach (var s in speakers) if (s != null) s.ShutUp();
                    continue;      // 回去等玩家再走近
                }

                // 6) 整段听完了：拆墙 → 弹任务提示卡
                OpenCage();

                bool cardShown = false;
                if (showTaskCard && taskCard != null && !(taskCardOnce && taskCardDone))
                {
                    taskCardDone = true;
                    cardShown = true;
                    taskCard.Show(taskCardSeconds);
                }

                // 听完一遍就算任务交付了，头顶图标不再挂出来
                if (stopAfterTaskCard || !loop) markerDone = true;

                firstRound = false;

                if (cardShown && stopAfterTaskCard)
                {
                    foreach (var s in speakers) if (s != null) s.ShutUp();
                    break;
                }

                if (!loop) break;
                yield return new WaitForSeconds(loopGap);
            }

            flow = null;
        }

        IEnumerator ResetPoses()
        {
            if (homeRotations == null) yield break;

            bool anyTurned = false;
            for (int i = 0; i < speakers.Length; i++)
            {
                if (speakers[i] == null) continue;
                if (Quaternion.Angle(speakers[i].transform.rotation, homeRotations[i]) < 1f) continue;
                StartTurn(speakers[i].transform, homeRotations[i]);
                anyTurned = true;
            }

            if (anyTurned) yield return new WaitForSeconds(turnDuration);
        }

        Quaternion FacingCamera(Transform who)
        {
            var cam = PlayerCamera();
            if (cam == null) return who.rotation;

            Vector3 to = cam.position - who.position;
            to.y = 0f;
            if (to.sqrMagnitude < 0.01f) return who.rotation;
            return Quaternion.LookRotation(to.normalized, Vector3.up);
        }

        void StartTurn(Transform who, Quaternion target)
        {
            if (turnRoutine != null) StopCoroutine(turnRoutine);
            turnRoutine = StartCoroutine(TurnRoutine(who, target));
        }

        IEnumerator TurnRoutine(Transform who, Quaternion target)
        {
            Quaternion from = who.rotation;
            float t = 0f;
            float dur = Mathf.Max(0.05f, turnDuration);
            while (t < dur)
            {
                t += Time.deltaTime;
                who.rotation = Quaternion.Slerp(from, target, Mathf.SmoothStep(0f, 1f, t / dur));
                yield return null;
            }
            who.rotation = target;
            turnRoutine = null;
        }

        [ContextMenu("Debug 立刻开聊")]
        void DebugStart()
        {
            if (flow != null) StopCoroutine(flow);
            waitForListener = false;
            startDelay = 0f;
            flow = StartCoroutine(RunFlow());
        }
    }
}
