using System;
using System.Collections;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 买酒任务的事件主体。挂在 Interact_Maijiu 根节点上，配合 TalkEventController 使用：
    ///
    /// 点击胶囊 → TalkEventController 播 Enter 第一句（Intro）
    ///   → onEventStarted 由本脚本接手：播 Enter 第二句 → 出现「购买酒水」
    ///   → 点击购买 → 连播购买后的句子，播到第 acceptAfterClips 句（默认 Buy_04）时停在「接受任务」
    ///   → 点击接受 → 先把剩下的句子补完（默认 Buy_05 的路线说明），再播接受语音 → talk.EndEvent() 收尾
    ///   → onFinished 复位面板，回到待机
    ///
    /// 语音全部走同一个 AudioSource：和 TalkEventController 共用，避免两路声音叠在一起；
    /// 每句之间留 gap 秒，靠 voice.isPlaying 轮询推进，被外部 Stop 也能安全结束。
    /// </summary>
    [DisallowMultipleComponent]
    public class MaijiuFlow : MonoBehaviour
    {
        /// <summary>一句语音对应的一组字幕（SubtitleLine[] 不能直接做"数组的数组"）。</summary>
        [Serializable]
        public class SubtitleBlock
        {
            public SubtitleLine[] lines;
        }

        public enum FlowState
        {
            Idle,       // 等待点击触发
            Greeting,   // 播 Enter 第二句
            WaitBuy,    // 等玩家点「购买酒水」
            Buying,     // 连播购买后的 5 句
            WaitAccept, // 等玩家点「接受任务」
            Accepting,  // 播接受语音
            Done        // 已收尾
        }

        [Header("引用")]
        [SerializeField] TalkEventController talk;
        [Tooltip("与 TalkEventController 共用同一个 AudioSource，留空则自动取")]
        [SerializeField] AudioSource voice;
        [Tooltip("按钮面板根节点（挂在相机下），运行时显隐")]
        [SerializeField] GameObject panel;
        [SerializeField] PanelButton buyButton;
        [SerializeField] PanelButton acceptButton;

        [Header("语音")]
        [Tooltip("Enter 第二句（第一句由 TalkEventController 的 enterClip 播）")]
        [SerializeField] AudioClip greetClip;
        [Tooltip("点击「购买酒水」后依次播放")]
        [SerializeField] AudioClip[] buyClips;
        [Tooltip("点击「接受任务」后播放")]
        [SerializeField] AudioClip acceptClip;

        [Header("任务物品")]
        [Tooltip("接受任务后挂到腰间的酒葫芦预制体")]
        [SerializeField] GameObject gourdPrefab;
        [Tooltip("腰间挂点（XR Origin 下，scale 建议为 1），留空则不生成")]
        [SerializeField] Transform gourdHook;
        [Tooltip("松手时葫芦离挂点这么近（米）就自动吸回腰间，扔更远则留在原地")]
        [SerializeField] float holsterSnapRadius = 0.55f;
        [Tooltip("吸回腰间的动画时长（秒）")]
        [SerializeField] float holsterSnapTime = 0.12f;

        [Header("字幕")]
        [Tooltip("跟随相机 Canvas 上的 SubtitlePlayer（与 TalkEventController 用同一个）")]
        [SerializeField] SubtitlePlayer subtitle;
        [Tooltip("Enter 第二句的字幕，时间以该音频为 0 点")]
        [SerializeField] SubtitleLine[] greetLines;
        [Tooltip("购买后 5 句，顺序与 buyClips 一一对应")]
        [SerializeField] SubtitleBlock[] buyLines;
        [Tooltip("接受任务那句的字幕")]
        [SerializeField] SubtitleLine[] acceptLines;

        [Header("提示图")]
        [Tooltip("点击「接受任务」后弹出的提示图（默认「获得酒壶，已别置腰间」），到时间自动隐藏")]
        [SerializeField] GameObject acceptToast;
        [Tooltip("提示图停留时长（秒）")]
        [SerializeField] float toastDuration = 3f;

        [Header("节奏")]
        [Tooltip("两句之间的停顿（秒）")]
        [SerializeField] float gap = 0.18f;
        [Tooltip("按钮出现前的小停顿（秒）")]
        [SerializeField] float panelDelay = 0.25f;
        [Tooltip("播完第几句之后弹出「接受任务」（从 1 起算）。4 = Buy_04 播完就弹，剩下的 Buy_05 留到点击接受之后再播。" +
                 "设为 0 或大于等于总句数，则全部播完才弹出。")]
        [SerializeField] int acceptAfterClips = 4;

        public FlowState State { get; private set; } = FlowState.Idle;

        /// <summary>已经给出的酒葫芦，避免重复触发时再生一个。</summary>
        GameObject gourd;

        // ---------------- 腰间的酒葫芦（跨流程共用） ----------------

        /// <summary>
        /// 当前挂在玩家腰间的酒葫芦。别的流程（茶馆递酒）要「从腰间取酒」时读这里，
        /// 而不是自己凭空再生一只。
        /// </summary>
        public static GameObject CurrentHeldGourd { get; private set; }

        /// <summary>记下某只葫芦已经挂在腰间（自己生成的或别的流程挂上去的都行）。</summary>
        public static void RememberHeldGourd(GameObject go)
        {
            if (go != null) CurrentHeldGourd = go;
        }

        /// <summary>
        /// 找玩家腰间现成的酒葫芦：先看静态引用，再扫场景里带 <see cref="WaistHolster"/> 的物体。
        /// 返回 null 表示玩家腰上没有。
        /// </summary>
        public static GameObject FindHeldGourd()
        {
            if (CurrentHeldGourd != null) return CurrentHeldGourd;

            foreach (var h in UnityEngine.Object.FindObjectsByType<WaistHolster>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (h == null) continue;
                CurrentHeldGourd = h.gameObject;
                return CurrentHeldGourd;
            }
            return null;
        }

        /// <summary>
        /// 葫芦被别的流程拿走了（比如递给茶馆老板），忘掉引用：
        /// 本流程不再把它当「自己的」葫芦吸回腰间。
        /// </summary>
        public static void ForgetHeldGourd(GameObject go)
        {
            if (go == null) return;
            if (CurrentHeldGourd == go) CurrentHeldGourd = null;

            foreach (var f in UnityEngine.Object.FindObjectsByType<MaijiuFlow>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (f != null && f.gourd == go) f.gourd = null;
        }

        Coroutine running;
        Coroutine toastRoutine;

        void Awake()
        {
            if (talk == null) talk = GetComponent<TalkEventController>();
            if (voice == null && talk != null) voice = talk.Voice;
            if (voice == null) voice = GetComponent<AudioSource>();
            if (subtitle == null) subtitle = FindFirstObjectByType<SubtitlePlayer>(FindObjectsInactive.Include);
            if (acceptToast != null) acceptToast.SetActive(false);
        }

        void OnEnable()
        {
            if (talk != null)
            {
                talk.onEventStarted.AddListener(OnTalkEventStarted);
                talk.onFinished.AddListener(OnTalkFinished);
            }
            if (buyButton != null) buyButton.Clicked += OnBuyClicked;
            if (acceptButton != null) acceptButton.Clicked += OnAcceptClicked;

            HidePanel();
        }

        void OnDisable()
        {
            if (talk != null)
            {
                talk.onEventStarted.RemoveListener(OnTalkEventStarted);
                talk.onFinished.RemoveListener(OnTalkFinished);
            }
            if (buyButton != null) buyButton.Clicked -= OnBuyClicked;
            if (acceptButton != null) acceptButton.Clicked -= OnAcceptClicked;

            StopRoutine();
            HidePanel();

            if (toastRoutine != null)
            {
                StopCoroutine(toastRoutine);
                toastRoutine = null;
            }
            if (acceptToast != null) acceptToast.SetActive(false);
        }

        void OnTalkEventStarted()
        {
            if (State != FlowState.Idle && State != FlowState.Done) return;
            State = FlowState.Greeting;
            HidePanel();
            StopRoutine();
            running = StartCoroutine(GreetRoutine());
        }

        IEnumerator GreetRoutine()
        {
            yield return PlayClip(greetClip, greetLines);

            yield return new WaitForSeconds(panelDelay);
            if (State != FlowState.Greeting) yield break;

            State = FlowState.WaitBuy;
            ShowButton(true);
        }

        void OnBuyClicked(int index)
        {
            if (State != FlowState.WaitBuy) return;
            State = FlowState.Buying;
            HidePanel();
            StopRoutine();
            running = StartCoroutine(BuyRoutine());
        }

        IEnumerator BuyRoutine()
        {
            int lead = LeadCount();

            for (int i = 0; i < lead; i++)
            {
                yield return PlayClip(buyClips[i], LinesAt(i));
                if (State != FlowState.Buying) yield break;
            }

            // 停在「接受任务」，剩下的句子等玩家点完再播
            yield return new WaitForSeconds(panelDelay);
            if (State != FlowState.Buying) yield break;

            State = FlowState.WaitAccept;
            ShowButton(false);
        }

        void OnAcceptClicked(int index)
        {
            if (State != FlowState.WaitAccept) return;
            State = FlowState.Accepting;
            HidePanel();
            StopRoutine();

            // 接下任务就把酒葫芦挂到腰间，玩家可以随时从腰上取下
            GiveGourd();
            ShowToast();

            running = StartCoroutine(AcceptRoutine());
        }

        /// <summary>
        /// 把酒葫芦挂到腰间的挂点上。
        /// 这里用父子挂载 + <see cref="WaistHolster"/> 每帧锁定，而不是 XRSocketInteractor：
        /// socket 会占住 select，手柄就再也没法把葫芦抓出来。
        /// 每帧锁定的原因是 — 只设一次 isKinematic 靠不住：XRGrabInteractable 松手时会还原它抓取时
        /// 记下的 kinematic 状态，真机上 XR Rig 瞬移时 kinematic 刚体还会视觉掉队，看着就像从腰上掉下去。
        /// </summary>
        void GiveGourd()
        {
            if (gourd != null) return;

            // 腰上本来就有（比如茶馆那条线先挂过一只），直接复用，别叠出第二只
            var existing = FindHeldGourd();
            if (existing != null)
            {
                gourd = existing;
                CurrentHeldGourd = existing;
                return;
            }

            if (gourdPrefab == null || gourdHook == null) return;

            gourd = Instantiate(gourdPrefab);
            gourd.name = "Wine_Gourd_Held";

            var grab = gourd.GetComponent<XRGrabInteractable>();
            if (grab == null)
            {
                Debug.LogWarning("[MaijiuFlow] 酒葫芦预制体上没有 XRGrabInteractable，无法挂到腰间。", this);
                Destroy(gourd);
                gourd = null;
                return;
            }

            // 抓下来之后就别再自己漂回挂点了，回不回腰间由 WaistHolster 判断
            grab.retainTransformParent = false;

            var holster = gourd.GetComponent<WaistHolster>();
            if (holster == null) holster = gourd.AddComponent<WaistHolster>();
            holster.Attach(gourdHook, holsterSnapRadius, holsterSnapTime);

            CurrentHeldGourd = gourd;

            // 腰间的葫芦别把玩家自己的身体（XR Origin 上的 CharacterController）顶住，否则走动会卡
            var body = gourdHook.GetComponentInParent<CharacterController>();
            if (body != null)
            {
                foreach (var col in gourd.GetComponentsInChildren<Collider>(true))
                    Physics.IgnoreCollision(body, col, true);
            }
        }

        /// <summary>把已给出的葫芦立刻吸回腰间（给后续流程，比如装完酒收回来时调用）。</summary>
        public void ReturnGourdToWaist()
        {
            if (gourd == null) return;
            var holster = gourd.GetComponent<WaistHolster>();
            if (holster != null) holster.ReturnToHook();
        }

        /// <summary>弹出提示图，toastDuration 秒后自动收起（再点接受会重置计时）。</summary>
        void ShowToast()
        {
            if (acceptToast == null) return;

            if (toastRoutine != null) StopCoroutine(toastRoutine);
            acceptToast.SetActive(true);
            toastRoutine = StartCoroutine(HideToastAfter(toastDuration));
        }

        IEnumerator HideToastAfter(float seconds)
        {
            yield return new WaitForSeconds(seconds);
            if (acceptToast != null) acceptToast.SetActive(false);
            toastRoutine = null;
        }

        IEnumerator AcceptRoutine()
        {
            // 先把按钮出现前没播的句子补完（默认 Buy_05 的路线说明），再道谢收尾
            int count = buyClips != null ? buyClips.Length : 0;
            for (int i = LeadCount(); i < count; i++)
            {
                yield return PlayClip(buyClips[i], LinesAt(i));
                if (State != FlowState.Accepting) yield break;
            }

            yield return PlayClip(acceptClip, acceptLines);
            if (State != FlowState.Accepting) yield break;

            // 交给 TalkEventController 播 Exit 语音、收尾
            if (talk != null) talk.EndEvent();
            else State = FlowState.Done;
        }

        void OnTalkFinished()
        {
            StopRoutine();
            HidePanel();
            State = FlowState.Idle;
        }

        /// <summary>
        /// TalkEventController 被外部复位（ResetEvent）时，本流程也要跟着回 Idle。
        /// 否则 State 会卡在 WaitBuy / WaitAccept，下次点击被 OnTalkEventStarted 的准入判断挡掉，
        /// 表现为"第二次点击没反应"。
        /// </summary>
        void Update()
        {
            if (talk != null && talk.State == TalkEventState.Ready && State != FlowState.Idle)
            {
                StopRoutine();
                HidePanel();
                State = FlowState.Idle;
            }
        }

        // ---------------- 工具 ----------------

        /// <summary>按钮出现前要播的句数：acceptAfterClips 越界时退回"全部播完再弹"。</summary>
        int LeadCount()
        {
            int count = buyClips != null ? buyClips.Length : 0;
            return (acceptAfterClips <= 0 || acceptAfterClips >= count) ? count : acceptAfterClips;
        }

        /// <summary>取第 i 句语音对应的字幕，越界或缺失时返回 null。</summary>
        SubtitleLine[] LinesAt(int i)
        {
            if (buyLines == null || i < 0 || i >= buyLines.Length || buyLines[i] == null) return null;
            return buyLines[i].lines;
        }

        /// <summary>播一句并等它结束，同时按这句的时间轴显示字幕。</summary>
        IEnumerator PlayClip(AudioClip clip, SubtitleLine[] lines)
        {
            if (clip == null || voice == null) yield break;

            voice.Stop();
            voice.clip = clip;
            voice.time = 0f;
            voice.Play();
            if (subtitle != null) subtitle.Play(lines, voice);

            yield return null;                       // 等一帧让 isPlaying 生效
            while (voice != null && voice.isPlaying) yield return null;

            if (gap > 0f) yield return new WaitForSeconds(gap);
        }

        void ShowButton(bool buy)
        {
            if (panel != null) panel.SetActive(true);

            if (buyButton != null)
            {
                buyButton.gameObject.SetActive(buy);
                buyButton.SetInteractable(buy);
            }
            if (acceptButton != null)
            {
                acceptButton.gameObject.SetActive(!buy);
                acceptButton.SetInteractable(!buy);
            }
        }

        void HidePanel()
        {
            if (buyButton != null)
            {
                buyButton.gameObject.SetActive(false);
                buyButton.SetInteractable(false);
            }
            if (acceptButton != null)
            {
                acceptButton.gameObject.SetActive(false);
                acceptButton.SetInteractable(false);
            }
            if (panel != null) panel.SetActive(false);
        }

        void StopRoutine()
        {
            if (running != null)
            {
                StopCoroutine(running);
                running = null;
            }
        }

        // ---------------- 调试 ----------------

        [ContextMenu("Debug 触发事件")]
        void DebugBegin()
        {
            if (talk != null) talk.Begin();
        }

        [ContextMenu("Debug 跳到购买")]
        void DebugSkipToBuy()
        {
            State = FlowState.WaitBuy;
            ShowButton(true);
        }

        [ContextMenu("Debug 跳到接受")]
        void DebugSkipToAccept()
        {
            State = FlowState.WaitAccept;
            ShowButton(false);
        }

        [ContextMenu("Debug 发一个葫芦并挂到腰间")]
        void DebugGiveGourd()
        {
            GiveGourd();
        }

        [ContextMenu("Debug 把葫芦吸回腰间")]
        void DebugReholsterGourd()
        {
            ReturnGourdToWaist();
        }
    }
}
