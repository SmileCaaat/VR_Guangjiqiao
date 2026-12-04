using System;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;

namespace CustomXR.Interactions
{
    public enum RitualPhase
    {
        Idle,       // 未开始
        Present,    // 筒已在手，等玩家摇
        Shaking,    // 摇筒语音正在播
        Reveal,     // 签文已出，签类语音正在播
        Asking,     // 「所问何事」，等玩家选事项
        Reading,    // 解读语音正在播
        WaitExit,   // 等玩家按 B 结束
        Exiting     // 结束语音正在播
    }

    /// <summary>
    /// 求签流程：手握竹筒 → 摇晃 → 出签 → 选事项 → 解读 → 按 B 结束。
    ///
    /// 由 <see cref="TalkEventController"/> 的 onEventStarted 启动（开场白播完才算进入求签），
    /// 结束时不自己播退出语音，而是回调 TalkEventController.EndEvent()，让开场/结尾语音统一由它管。
    /// </summary>
    [DisallowMultipleComponent]
    public class SuanmingRitual : MonoBehaviour
    {
        [Header("流程")]
        [SerializeField] TalkEventController talk;
        [Tooltip("留在手上时挂到哪个 Transform（右手柄）")]
        [SerializeField] Transform handAnchor;
        [SerializeField] HeldLotTube tubePrefab;
        [SerializeField] LotPanelUI panel;
        [SerializeField] SubtitlePlayer subtitle;

        [Header("语音")]
        [SerializeField] AudioSource voice;
        [SerializeField] AudioClip shakeClip;
        [SerializeField] AudioClip askClip;
        [Tooltip("上上 / 上 / 中，序与签牌一致")]
        [SerializeField] AudioClip[] lotClips = new AudioClip[3];
        [Tooltip("按 签类*3+事项 排布：Best_Wealth, Best_Travel, Best_Family, Good_…, Fair_…")]
        [SerializeField] AudioClip[] readClips = new AudioClip[9];

        [Header("签文图")]
        [SerializeField] Sprite[] lotSheets = new Sprite[3];

        [Header("提示文案")]
        [SerializeField] string hintShake = "双手握筒，轻轻摇晃求签";
        [SerializeField] string hintExit = "按手柄 B 键结束";

        [Header("摇晃判定")]
        [Tooltip("水平速度超过该值才算一次有效挥动（米/秒）")]
        [SerializeField] float swingSpeed = 0.55f;
        [Tooltip("方向反转多少次算摇筒")]
        [SerializeField] int reversalsToStart = 3;
        [Tooltip("反转计数的有效时间窗（秒）")]
        [SerializeField] float reverseWindow = 1.6f;

        [Header("退出按键")]
        [SerializeField] string[] exitBindings = { "<XRController>{RightHand}/secondaryButton", "<Keyboard>/b" };

        [Header("事件")]
        public UnityEvent onShakeStarted;
        public UnityEvent onLotRolled;
        public UnityEvent onOptionChosen;
        public UnityEvent onRitualEnded;

        public RitualPhase Phase { get; private set; } = RitualPhase.Idle;
        public int CurrentLot { get; private set; } = -1;
        public int CurrentTopic { get; private set; } = -1;

        HeldLotTube tube;
        InputAction exitAction;
        float phaseTime;
        int reversals;
        Vector3 lastHandPos;
        Vector3 lastDir;
        float lastReverseAt = -99f;
        bool talkHooked;

        void Awake()
        {
            if (voice == null) voice = GetComponent<AudioSource>();
            BuildExitAction();
        }

        void OnEnable()
        {
            HookTalk(true);
            if (panel != null) panel.OptionChosen += ChooseOption;
            if (exitAction != null && !exitAction.enabled) exitAction.Enable();
        }

        void OnDisable()
        {
            HookTalk(false);
            if (panel != null) panel.OptionChosen -= ChooseOption;
            exitAction?.Disable();
        }

        void HookTalk(bool on)
        {
            if (talk == null || talkHooked == on) return;
            talkHooked = on;
            if (on)
            {
                talk.onEventStarted.AddListener(OnTalkEventStarted);
                talk.onFinished.AddListener(OnTalkFinished);
            }
            else
            {
                talk.onEventStarted.RemoveListener(OnTalkEventStarted);
                talk.onFinished.RemoveListener(OnTalkFinished);
            }
        }

        void BuildExitAction()
        {
            exitAction = new InputAction("SuanmingExit", InputActionType.Button);
            if (exitBindings != null)
                foreach (var b in exitBindings)
                    if (!string.IsNullOrWhiteSpace(b)) exitAction.AddBinding(b);
            exitAction.performed += OnExitPressed;
            exitAction.Enable();
        }

        void OnExitPressed(InputAction.CallbackContext ctx) => RequestExit();

        void OnTalkEventStarted()
        {
            BeginRitual();
        }

        void OnTalkFinished()
        {
            // 退出语音播完，收尾
            Cleanup();
            Phase = RitualPhase.Idle;
            onRitualEnded?.Invoke();
        }

        // ---------------- 对外接口 ----------------

        /// <summary>开始求签（开场白播完后由 TalkEventController 触发）。</summary>
        public void BeginRitual()
        {
            if (Phase != RitualPhase.Idle) return;

            if (tube == null && tubePrefab != null)
            {
                tube = Instantiate(tubePrefab);
                tube.name = "HeldLotTube (runtime)";
            }
            if (tube != null)
            {
                tube.Follow(handAnchor);
                tube.ResetRitual();
                tube.SetVisible(true);
                tube.transform.position = handAnchor != null ? handAnchor.position : transform.position;
            }

            if (panel != null) panel.HideAll();

            Phase = RitualPhase.Present;
            phaseTime = Time.time;
            lastHandPos = HandPos();
            reversals = 0;
            lastDir = Vector3.zero;

            Hint(hintShake);
        }

        /// <summary>按 B / 主动请求结束：收起道具和面板，交给 TalkEventController 播退出语音。</summary>
        public void RequestExit()
        {
            if (Phase == RitualPhase.Idle || Phase == RitualPhase.Exiting) return;

            if (voice != null) voice.Stop();
            if (subtitle != null) subtitle.Stop();
            Cleanup();

            Phase = RitualPhase.Exiting;
            phaseTime = Time.time;

            if (talk != null) talk.EndEvent();
            else
            {
                Phase = RitualPhase.Idle;
                onRitualEnded?.Invoke();
            }
        }

        void Cleanup()
        {
            DestroyTube();
            if (panel != null) panel.HideAll();
        }

        /// <summary>签筒用完即销毁：摇完就不再跟着手了，省得挂一只筒子在手上挡视线。</summary>
        void DestroyTube()
        {
            if (tube == null) return;
            var go = tube.gameObject;
            tube = null;
            if (Application.isPlaying) Destroy(go);
            else DestroyImmediate(go);
        }

        // ---------------- 各阶段 ----------------

        void Update()
        {
            switch (Phase)
            {
                case RitualPhase.Present:  TickPresent();  break;
                case RitualPhase.Shaking:  TickShaking();  break;
                case RitualPhase.Reveal:   TickReveal();   break;
                case RitualPhase.Asking:   TickAsking();   break;
                case RitualPhase.Reading:  TickReading();  break;
            }
        }

        void TickPresent()
        {
            DetectShake();
            if (Phase == RitualPhase.Present && tube != null) tube.SetRattling(false);
        }

        void DetectShake()
        {
            Vector3 pos = HandPos();
            float dt = Mathf.Max(0.008f, Time.deltaTime);
            Vector3 v = (pos - lastHandPos) / dt;
            lastHandPos = pos;

            Vector3 flat = new Vector3(v.x, 0f, v.z);
            if (flat.magnitude < swingSpeed) return;

            Vector3 dir = flat.normalized;
            if (lastDir != Vector3.zero && Vector3.Dot(dir, lastDir) < -0.45f)
            {
                reversals++;
                lastReverseAt = Time.time;
            }
            lastDir = dir;

            if (Time.time - lastReverseAt > reverseWindow) reversals = 0;

            if (reversals >= reversalsToStart) StartShake();
        }

        void StartShake()
        {
            Phase = RitualPhase.Shaking;
            phaseTime = Time.time;
            reversals = 0;

            if (tube != null) tube.SetRattling(true);
            Play(shakeClip);
            if (subtitle != null) subtitle.Stop();
            onShakeStarted?.Invoke();
        }

        void TickShaking()
        {
            // 语音期间继续摇，手上没动也会有余震，看起来才连贯
            if (tube != null) tube.SetRattling(true);
            if (AudioDone()) RollLot();
        }

        void RollLot()
        {
            // 摇完签筒就退场：不再绑定在右手上，也不留在场景里
            DestroyTube();

            CurrentLot = UnityEngine.Random.Range(0, 3);

            Phase = RitualPhase.Reveal;
            phaseTime = Time.time;

            if (panel != null)
            {
                var sprite = (lotSheets != null && lotSheets.Length > CurrentLot) ? lotSheets[CurrentLot] : null;
                panel.ShowSheet(sprite);
            }

            Play(ClipAt(lotClips, CurrentLot));
            onLotRolled?.Invoke();
        }

        void TickReveal()
        {
            if (AudioDone()) AskQuestion();
        }

        void AskQuestion()
        {
            Phase = RitualPhase.Asking;
            phaseTime = Time.time;

            if (panel != null) panel.ShowOptions(true);
            Play(askClip);
        }

        void TickAsking()
        {
            if (AudioDone() && panel != null && Phase == RitualPhase.Asking)
            {
                // 语音播完仍停留在选择状态，等玩家点按钮；这里不推进阶段
            }
        }

        void ChooseOption(int topic)
        {
            if (Phase != RitualPhase.Asking) return;

            CurrentTopic = topic;
            Phase = RitualPhase.Reading;
            phaseTime = Time.time;

            if (panel != null) panel.ShowOptions(false);
            Play(ClipAt(readClips, CurrentLot * 3 + topic));
            onOptionChosen?.Invoke();
        }

        void TickReading()
        {
            if (!AudioDone()) return;

            Phase = RitualPhase.WaitExit;
            phaseTime = Time.time;
            Hint(hintExit);
        }

        // ---------------- 工具 ----------------

        Vector3 HandPos() => handAnchor != null ? handAnchor.position : transform.position;

        bool AudioDone()
        {
            if (voice == null || voice.clip == null) return Time.time - phaseTime > 1f;
            if (voice.isPlaying) return false;
            return Time.time - phaseTime > 0.25f;
        }

        void Play(AudioClip clip)
        {
            if (voice == null) return;
            voice.Stop();
            if (clip == null) return;
            voice.clip = clip;
            voice.loop = false;
            voice.time = 0f;
            voice.Play();
        }

        static AudioClip ClipAt(AudioClip[] arr, int i)
        {
            if (arr == null || i < 0 || i >= arr.Length) return null;
            return arr[i];
        }

        void Hint(string text)
        {
            if (subtitle == null || string.IsNullOrEmpty(text)) return;
            subtitle.Play(new[] { new SubtitleLine { start = 0f, end = 0f, text = text } }, null);
        }

        // ---------------- 调试 ----------------

        [ContextMenu("Debug Begin Ritual")]
        void DebugBegin() => BeginRitual();

        [ContextMenu("Debug Skip To Result")]
        void DebugSkipToResult()
        {
            if (Phase == RitualPhase.Idle) BeginRitual();
            if (voice != null) voice.Stop();
            RollLot();
            AskQuestion();
        }

        [ContextMenu("Debug Exit")]
        void DebugExit() => RequestExit();

#if UNITY_EDITOR
        /// <summary>编辑器里没有手柄时，用代码把手部锚点左右晃，验证摇晃判定是否会被触发。</summary>
        public void DebugAutoShake() => StartCoroutine(DebugShakeRoutine());

        System.Collections.IEnumerator DebugShakeRoutine()
        {
            if (handAnchor == null) yield break;

            Vector3 origin = handAnchor.position;
            float t0 = Time.time;
            while (Time.time - t0 < 1.6f && Phase == RitualPhase.Present)
            {
                float t = Time.time - t0;
                handAnchor.position = origin + new Vector3(Mathf.Sin(t * 17f) * 0.16f, 0f, 0f);
                yield return null;
            }
            handAnchor.position = origin;
        }
#endif
    }
}
