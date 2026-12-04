using System.Collections;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 茶馆老板的送酒流程（挂在 `InteractEvents/Interact_Chaguan` 上）：
    ///
    ///   玩家没进店 → 老板呼吸待机
    ///   走进 enterRadius → 转身面向玩家 + 播 cg_1「客官想买些什么？」
    ///   cg_1 说完 → 提示玩家「取下腰间的酒葫芦」，等玩家从腰间把葫芦取下来递过去
    ///   玩家把酒葫芦送到老板胸前 → 老板接过葫芦（挂到右手骨上）+ 做一遍 Opening
    ///                                 + 立刻弹「已完成送酒任务」图
    ///   接着连播 cg_2 ~ cg_10，说话期间老板随机在 Wave / Nod 之间切动作
    ///   全部说完 → 老板回待机
    ///
    /// 头顶任务图标（`TaskIcon`）跟居民一样：30 m 内亮着，招呼/接酒说话时收起，
    /// 等递酒那一段重新亮起来提示玩家，送完酒永不再出现。
    ///
    /// 葫芦**不会凭空生成**：优先取玩家腰间那只（<see cref="MaijiuFlow.CurrentHeldGourd"/>，
    /// 即买酒任务给的、由 WaistHolster 焊在腰上的那只）；玩家腰上确实没有时，
    /// 才在腰间挂点上现挂一只（同样是「别在腰上」，不是从眼前变出来）。
    ///
    /// 语音一句一个 clip，字幕走 <see cref="SubtitlePlayer"/> 的手动挡（ShowLine / HideLine），
    /// 不跟音频时间轴 —— 编辑器没有声卡时 `audio.time` 会瞬间跑到末尾，跟时间轴会一闪就没。
    /// </summary>
    [DisallowMultipleComponent]
    public class ChaguanFlow : MonoBehaviour
    {
        public enum ChaguanState
        {
            Idle,           // 等玩家进店
            Greeting,       // 正在播 cg_1
            WaitHandOver,   // 等玩家从腰间取下酒葫芦递给老板
            Playing,        // 收下酒，播 cg_2~cg_10
            Done            // 收尾
        }

        [System.Serializable]
        public class Line
        {
            public AudioClip clip;
            [TextArea(1, 3)] public string subtitle;
        }

        [Header("引用")]
        [Tooltip("老板本体（胶囊体），会转过来面向玩家；留空则不转")]
        [SerializeField] Transform bossRoot;
        [Tooltip("动作状态机，留空则取 bossRoot 上的")]
        [SerializeField] ChaguanBossAnimator bossAnimator;
        [Tooltip("语音音源（挂在老板胶囊体上）")]
        [SerializeField] AudioSource voice;
        [Tooltip("「已完成送酒任务」提示图，留空则不弹")]
        [SerializeField] TaskCardDisplay doneToast;

        [Header("递酒（从腰间取酒）")]
        [Tooltip("酒葫芦预制体（Wine_Gourd）。只有玩家腰上没有葫芦时，才用它现挂一只到腰间")]
        [SerializeField] GameObject gourdPrefab;
        [Tooltip("玩家的腰间挂点（MaijiuFlow 的 gourdHook / SocketPoint 下的 SocektSimple）；" +
                 "玩家腰上没有葫芦时在这里挂一只。留空则必须靠买酒任务给的葫芦")]
        [SerializeField] Transform playerWaistHook;
        [Tooltip("判定「递到了」的胸口点；留空按名字找 mixamorig:Spine2，再不行用胶囊体往上偏")]
        [SerializeField] Transform bossChest;
        [Tooltip("老板接酒后葫芦挂到的手骨；留空按名字找 mixamorig:RightHand")]
        [SerializeField] Transform bossHand;
        [Tooltip("葫芦进到老板胸口这个距离内就算递到（米）")]
        [SerializeField] float handoverRadius = 0.7f;
        [Tooltip("递到之后让葫芦挂到老板手上（不勾则原地消失）")]
        [SerializeField] bool bossHoldsGourd = true;
        [Tooltip("葫芦从玩家手里滑到老板手上的用时（秒）")]
        [SerializeField] float gourdMoveTime = 0.3f;
        [Tooltip("接酒后葫芦离手掌心往外挪多少（米），免得埋进身体里")]
        [SerializeField] float gourdHandOutset = 0.10f;
        [Tooltip("葫芦掉到离玩家这么远（米）就塞回腰间，让玩家重新取，而不是再变一只新的")]
        [SerializeField] float gourdLostDistance = 8f;
        [Tooltip("等递酒时显示的提示字幕（手挡字幕），留空则不提示")]
        [SerializeField] string handOverHint = "（从腰间取下酒葫芦，递给老板）";
        [SerializeField] bool showHandOverHint = true;

        [Header("语音")]
        [Tooltip("进店第一句 cg_1")]
        [SerializeField] Line enterLine;
        [Tooltip("递酒之后连播 cg_2 ~ cg_10")]
        [SerializeField] Line[] lines = new Line[0];

        [Header("字幕")]
        [Tooltip("留空自动找相机上的 SubtitlePlayer")]
        [SerializeField] SubtitlePlayer subtitle;
        [SerializeField] bool showSubtitles = true;

        [Header("触发")]
        [Tooltip("玩家进到这么近就开始招呼（米）")]
        [SerializeField] float enterRadius = 6f;
        [Tooltip("玩家跑远到这个倍数还没递酒，就把葫芦收走、回到等客人（下次进来重新招呼）")]
        [SerializeField] bool rearmWhenPlayerLeaves = true;
        [SerializeField] float leaveFactor = 2f;

        [Header("节奏")]
        [SerializeField] float startDelay = 0.6f;
        [Tooltip("两句之间留多久气口（秒）")]
        [SerializeField] float gap = 0.3f;
        [Tooltip("说完 cg_1 到葫芦浮出来之间的小停顿（秒）")]
        [SerializeField] float panelDelay = 0.3f;
        [Tooltip("转身面向玩家的用时（秒）")]
        [SerializeField] float turnDuration = 0.6f;
        [Tooltip("「已完成送酒任务」停留时长（秒）")]
        [SerializeField] float toastSeconds = 2f;

        [Header("头顶任务图标")]
        [Tooltip("老板头顶的任务图标（QuestMarker），留空则自动找子物体 TaskIcon")]
        [SerializeField] QuestMarker questMarker;
        [Tooltip("玩家进到这么近才显示图标（米）")]
        [SerializeField] float markerVisibleRadius = 30f;

        public ChaguanState State { get; private set; } = ChaguanState.Idle;

        /// <summary>当前用来递酒的酒葫芦（玩家腰间那只），没有则为 null，调试用。</summary>
        public GameObject Gourd => gourd;

        Coroutine running;
        GameObject gourd;
        Rigidbody gourdBody;
        XRGrabInteractable gourdGrab;

        bool markerDone;    // 送完酒了，图标不再出现

        void Awake()
        {
            if (bossRoot == null)
            {
                var cap = transform.Find("Capsule");
                if (cap != null) bossRoot = cap;
            }
            if (bossAnimator == null && bossRoot != null) bossAnimator = bossRoot.GetComponent<ChaguanBossAnimator>();
            if (bossAnimator == null) bossAnimator = GetComponentInChildren<ChaguanBossAnimator>(true);
            if (voice == null) voice = GetComponentInChildren<AudioSource>(true);
            if (subtitle == null)
            {
#if UNITY_2023_1_OR_NEWER
                subtitle = Object.FindFirstObjectByType<SubtitlePlayer>(FindObjectsInactive.Include);
#else
                subtitle = Object.FindObjectOfType<SubtitlePlayer>(true);
#endif
            }

            if (bossChest == null) bossChest = FindBone("mixamorig:Spine2");
            if (bossHand == null) bossHand = FindBone("mixamorig:RightHand");
            if (questMarker == null) questMarker = GetComponentInChildren<QuestMarker>(true);
        }

        void Start()
        {
            if (bossAnimator != null) bossAnimator.PlayIdle();
        }

        void OnDisable()
        {
            StopRoutine();
            ReleaseGourd();
            if (subtitle != null) subtitle.HideLine();
            if (questMarker != null) questMarker.Hide(true);
        }

        void Update()
        {
            switch (State)
            {
                case ChaguanState.Idle:
                    if (PlayerDistance() <= enterRadius && PlayerDistance() > 0f) Begin();
                    break;

                case ChaguanState.WaitHandOver:
                    // 拿着葫芦跑远了就收走、回到等客人，下次进来重新招呼
                    if (rearmWhenPlayerLeaves && PlayerDistance() > enterRadius * Mathf.Max(1f, leaveFactor))
                    {
                        ResetToIdle();
                        break;
                    }
                    CheckHandOver();
                    break;
            }

            UpdateMarker();
        }

        /// <summary>
        /// 头顶任务图标：任务还没交付、人又在看得见的范围内就亮着。
        /// 招呼（Greeting）和已接酒（Playing）时收起，等递酒（WaitHandOver）时重新亮起来提示玩家该动手了。
        /// </summary>
        void UpdateMarker()
        {
            if (questMarker == null || markerDone) return;

            bool talking = State == ChaguanState.Greeting || State == ChaguanState.Playing;
            float dist = PlayerDistance();
            bool want = !talking && dist > 0f && dist <= markerVisibleRadius;

            if (want) questMarker.Show();
            else questMarker.Hide();
        }

        // ---------------- 对外接口 ----------------

        /// <summary>开始招呼（也可从 Inspector 的 Debug 菜单调）。</summary>
        public void Begin()
        {
            if (State != ChaguanState.Idle) return;

            State = ChaguanState.Greeting;
            StopRoutine();
            running = StartCoroutine(GreetRoutine());
        }

        // ---------------- 流程 ----------------

        IEnumerator GreetRoutine()
        {
            yield return FacePlayer();

            if (startDelay > 0f) yield return new WaitForSeconds(startDelay);

            yield return PlayLine(enterLine);
            if (State != ChaguanState.Greeting) yield break;

            yield return new WaitForSeconds(panelDelay);
            if (State != ChaguanState.Greeting) yield break;

            EnterWaitHandOver();
        }

        /// <summary>从玩家腰间取酒：腰上有那只就直接用，没有才在腰间挂点现挂一只。</summary>
        void EnterWaitHandOver()
        {
            State = ChaguanState.WaitHandOver;
            AcquireGourd();
            ShowHandOverHint();
            running = null;
        }

        /// <summary>每帧看葫芦离老板胸口够不够近。</summary>
        void CheckHandOver()
        {
            if (gourd == null && !AcquireGourd()) return;

            bool held = gourdGrab != null && gourdGrab.isSelected;
            var cam = Camera.main;
            if (!held && cam != null)
            {
                bool tooFar = Vector3.Distance(gourd.transform.position, cam.transform.position) > gourdLostDistance;
                bool fellThrough = gourd.transform.position.y < ChestPoint().y - 5f;
                if (tooFar || fellThrough)
                {
                    // 塞回腰间让玩家重新取，而不是凭空再变一只新的
                    RecaptureGourd();
                    return;
                }
            }

            if (Vector3.Distance(gourd.transform.position, ChestPoint()) <= handoverRadius)
            {
                // 还焊在腰上时不算「递到」，哪怕人贴得再近
                var holster = gourd.GetComponent<WaistHolster>();
                if (holster != null && holster.IsHolstered) return;

                State = ChaguanState.Playing;
                StopRoutine();
                running = StartCoroutine(HandOverRoutine());
            }
        }

        IEnumerator HandOverRoutine()
        {
            HideHandOverHint();

            // 酒已经送到，头顶图标不用再提示了
            markerDone = true;
            if (questMarker != null) questMarker.Hide();

            // 1) 老板把酒接过去
            if (bossHoldsGourd) yield return TakeGourd();
            else ReleaseGourd();

            // 2) 接酒的动作 + 「已完成送酒任务」同时来
            if (bossAnimator != null) bossAnimator.PlayOpening();
            if (doneToast != null) doneToast.Show(toastSeconds);

            float hold = bossAnimator != null ? bossAnimator.OpeningSeconds : 0.3f;
            yield return new WaitForSeconds(Mathf.Max(hold, toastSeconds));
            if (State != ChaguanState.Playing) yield break;

            // 3) 说话期间随机比划
            if (bossAnimator != null) bossAnimator.StartSpeaking();

            for (int i = 0; i < lines.Length; i++)
            {
                yield return PlayLine(lines[i]);
                if (State != ChaguanState.Playing) yield break;
            }

            // 4) 收尾
            if (bossAnimator != null) bossAnimator.PlayIdle();
            State = ChaguanState.Done;
            running = null;
        }

        /// <summary>把葫芦从玩家手里滑到老板手上，然后挂死在手骨上（还能被动作带着动）。</summary>
        IEnumerator TakeGourd()
        {
            if (gourd == null) yield break;

            // 腰间那只葫芦身上有 WaistHolster，它每帧 LateUpdate 会把葫芦焊回腰上，
            // 不先停掉的话「递到手上」会跟它打架，葫芦会往腰间弹。
            var holster = gourd.GetComponent<WaistHolster>();
            if (holster != null)
            {
                holster.enabled = false;
                holster.Detach();
            }

            if (gourdGrab != null)
            {
                gourdGrab.selectEntered.RemoveListener(OnGourdGrabbed);
                gourdGrab.selectExited.RemoveListener(OnGourdReleased);
                gourdGrab.enabled = false;
            }
            if (gourdBody != null)
            {
                // 腰上的葫芦已经是 kinematic，再写速度会刷 warning
                if (!gourdBody.isKinematic)
                {
                    gourdBody.linearVelocity = Vector3.zero;
                    gourdBody.angularVelocity = Vector3.zero;
                }
                gourdBody.isKinematic = true;
                gourdBody.useGravity = false;
                gourdBody.interpolation = RigidbodyInterpolation.None;
            }

            // 挂在手上就别再挡玩家了
            foreach (var c in gourd.GetComponentsInChildren<Collider>(true)) c.enabled = false;

            if (bossHand == null) { RecaptureGourd(); yield break; }

            // 目标位姿：手掌心里、往身体外侧偏一点，葫芦立着
            Vector3 outward = bossHand.position - ChestPoint();
            outward.y *= 0.25f;
            if (outward.sqrMagnitude < 0.0001f) outward = transform.forward;
            outward.Normalize();

            Vector3 wantPos = bossHand.position + outward * gourdHandOutset;
            Quaternion wantRot = Quaternion.LookRotation(outward, Vector3.up);

            Vector3 fromPos = gourd.transform.position;
            Quaternion fromRot = gourd.transform.rotation;

            float dur = Mathf.Max(0.05f, gourdMoveTime);
            float t = 0f;
            while (t < dur)
            {
                t += Time.deltaTime;
                float k = Mathf.SmoothStep(0f, 1f, t / dur);
                gourd.transform.position = Vector3.Lerp(fromPos, wantPos, k);
                gourd.transform.rotation = Quaternion.Slerp(fromRot, wantRot, k);
                yield return null;
            }
            gourd.transform.position = wantPos;
            gourd.transform.rotation = wantRot;

            // 挂到手骨上，之后动作怎么甩都跟着手走（SetParent 保留世界缩放，不会变大变小）
            gourd.transform.SetParent(bossHand, true);

            // 这只葫芦已经送给老板了，让买酒流程别再把它当「腰间的」吸回去
            MaijiuFlow.ForgetHeldGourd(gourd);
        }

        /// <summary>
        /// 取得递酒用的葫芦：**先取玩家腰间已有的那只**（买酒任务给的，WaistHolster 焊在腰上），
        /// 腰上确实没有时，才在腰间挂点现挂一只（也是别在腰上，不从眼前凭空变出来）。
        /// 返回 false 表示既没现成的、也没有挂点可用。
        /// </summary>
        bool AcquireGourd()
        {
            if (gourd != null) return true;

            var held = MaijiuFlow.FindHeldGourd();
            if (held != null)
            {
                BindGourd(held);
                return true;
            }

            if (gourdPrefab == null || playerWaistHook == null) return false;

            var go = Instantiate(gourdPrefab, playerWaistHook.position, playerWaistHook.rotation, playerWaistHook);
            go.name = "Wine_Gourd_Held";

            var grab = go.GetComponent<XRGrabInteractable>();
            if (grab == null)
            {
                Debug.LogWarning("[ChaguanFlow] 酒葫芦预制体上没有 XRGrabInteractable，无法挂到腰间。", this);
                Destroy(go);
                return false;
            }
            grab.retainTransformParent = false;

            var holster = go.GetComponent<WaistHolster>();
            if (holster == null) holster = go.AddComponent<WaistHolster>();
            holster.Attach(playerWaistHook);

            // 腰间的葫芦别顶住玩家自己的身体，否则走动会卡
            var body = playerWaistHook.GetComponentInParent<CharacterController>();
            if (body != null)
                foreach (var c in go.GetComponentsInChildren<Collider>(true))
                    Physics.IgnoreCollision(body, c, true);

            MaijiuFlow.RememberHeldGourd(go);
            BindGourd(go);
            return true;
        }

        /// <summary>把某只葫芦登记成「这只就是递酒用的」，并接管它的抓取事件。</summary>
        void BindGourd(GameObject go)
        {
            gourd = go;
            gourdBody = go.GetComponent<Rigidbody>();
            gourdGrab = go.GetComponent<XRGrabInteractable>();

            if (gourdGrab != null)
            {
                gourdGrab.selectEntered.RemoveListener(OnGourdGrabbed);
                gourdGrab.selectExited.RemoveListener(OnGourdReleased);
                gourdGrab.selectEntered.AddListener(OnGourdGrabbed);
                gourdGrab.selectExited.AddListener(OnGourdReleased);
            }
        }

        /// <summary>葫芦掉远了/掉穿地面：塞回腰间，让玩家重新取一次。</summary>
        void RecaptureGourd()
        {
            if (gourd == null) return;

            var holster = gourd.GetComponent<WaistHolster>();
            if (holster != null && playerWaistHook != null)
            {
                holster.enabled = true;
                holster.Attach(playerWaistHook);
                if (gourdGrab != null) gourdGrab.enabled = true;
                ShowHandOverHint();
                return;
            }

            ReleaseGourd();
            AcquireGourd();
        }

        /// <summary>解除本流程对葫芦的接管。玩家腰上的那只不销毁，只放手。</summary>
        void ReleaseGourd()
        {
            if (gourdGrab != null)
            {
                gourdGrab.enabled = true;      // 中途被打断时别把玩家腰上的葫芦锁死
                gourdGrab.selectEntered.RemoveListener(OnGourdGrabbed);
                gourdGrab.selectExited.RemoveListener(OnGourdReleased);
                gourdGrab = null;
            }
            gourdBody = null;

            if (gourd != null)
            {
                // 不管是不是本流程挂上去的，都留在腰间继续给玩家用（不销毁）
                MaijiuFlow.RememberHeldGourd(gourd);
            }

            gourd = null;
        }

        void OnGourdGrabbed(SelectEnterEventArgs args)
        {
            // 腰间的葫芦抓起后要变成动态，松手才会正常掉在桌上/地上
            if (gourdBody != null)
            {
                gourdBody.isKinematic = false;
                gourdBody.useGravity = true;
                gourdBody.interpolation = RigidbodyInterpolation.Interpolate;
            }
            HideHandOverHint();
        }

        void OnGourdReleased(SelectExitEventArgs args)
        {
            if (gourdBody != null) gourdBody.interpolation = RigidbodyInterpolation.Interpolate;
        }

        void ShowHandOverHint()
        {
            if (!showHandOverHint || subtitle == null || string.IsNullOrEmpty(handOverHint)) return;
            subtitle.ShowLine(handOverHint);
        }

        void HideHandOverHint()
        {
            if (subtitle != null) subtitle.HideLine();
        }

        /// <summary>收回葫芦、回到等玩家进店。</summary>
        void ResetToIdle()
        {
            StopRoutine();
            ReleaseGourd();
            HideHandOverHint();
            if (bossAnimator != null) bossAnimator.PlayIdle();
            State = ChaguanState.Idle;
        }

        // ---------------- 工具 ----------------

        /// <summary>玩家（相机）到老板的距离；找不到相机返回 -1。</summary>
        float PlayerDistance()
        {
            var cam = Camera.main;
            if (cam == null) return -1f;
            return Vector3.Distance(cam.transform.position, transform.position);
        }

        Vector3 ChestPoint()
        {
            if (bossChest != null) return bossChest.position;
            if (bossRoot != null) return bossRoot.position + Vector3.up * 0.5f;
            return transform.position + Vector3.up;
        }

        Transform FindBone(string boneName)
        {
            if (bossRoot == null) return null;
            foreach (var t in bossRoot.GetComponentsInChildren<Transform>(true))
                if (t.name == boneName) return t;
            return null;
        }

        /// <summary>播一句：语音 + 手动挡字幕，按片段时长等它说完。</summary>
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

            if (showSubtitles && subtitle != null && !string.IsNullOrEmpty(line.subtitle))
                subtitle.ShowLine(line.subtitle);

            // 用片段时长判定，不用 isPlaying：编辑器没声卡时它开局就 false
            float dur = line.clip.length;
            float t = 0f;
            while (t < dur) { t += Time.deltaTime; yield return null; }

            if (showSubtitles && subtitle != null) subtitle.HideLine();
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

        void StopRoutine()
        {
            if (running != null) { StopCoroutine(running); running = null; }
        }

        [ContextMenu("Debug 开始招呼")]
        void DebugBegin() => Begin();

        [ContextMenu("Debug 直接摆出酒葫芦")]
        void DebugSpawnGourd()
        {
            State = ChaguanState.WaitHandOver;
            AcquireGourd();
            ShowHandOverHint();
        }

        [ContextMenu("Debug 直接递酒")]
        void DebugHandOver()
        {
            if (gourd == null) AcquireGourd();
            State = ChaguanState.Playing;
            StopRoutine();
            running = StartCoroutine(HandOverRoutine());
        }
    }
}
