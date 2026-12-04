using UnityEngine;
using UnityEngine.Events;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace CustomXR.Interactions
{
    public enum TalkEventState
    {
        Ready,   // 待触发：任务图标可见，可被点击
        Intro,   // 进入语音 / 字幕
        Event,   // 事件主体（摇签、抽签、解签……）
        Outro,   // 结束语音 / 字幕
        Done     // 已结束，等待复位或重复
    }

    /// <summary>
    /// 点击触发的对话事件流程控制器。
    ///
    /// 为什么不用碰撞体自动触发：XR Origin 用 CharacterController 移动，玩家在区域边缘
    /// 来回移动会反复进出触发区，语音和字幕会不断打断重播。改成"点击一次 → 走完整流程 →
    /// 结束"，由状态机保证同一时刻只有一个流程在跑。
    ///
    /// 流程：点击 → Intro（进入语音+字幕）→ Event（事件主体）→ Outro（结束语音+字幕）→ Done。
    /// 事件主体目前是个可配置时长的占位，真实流程做出来后由外部调用 <see cref="EndEvent"/> 收尾，
    /// 或把 eventDuration 设为 0 让本控制器一直等外部调用。
    /// </summary>
    [DisallowMultipleComponent]
    public class TalkEventController : MonoBehaviour
    {
        [Header("交互")]
        [Tooltip("挂在胶囊体（点击目标）上的交互组件")]
        [SerializeField] XRBaseInteractable interactable;
        [Tooltip("点击目标上方漂浮的任务图标，进入流程后隐藏")]
        [SerializeField] QuestMarker marker;

        [Header("语音")]
        [SerializeField] AudioSource voice;
        [SerializeField] AudioClip enterClip;
        [SerializeField] AudioClip exitClip;

        [Header("字幕")]
        [SerializeField] SubtitlePlayer subtitle;
        [SerializeField] SubtitleLine[] enterLines;
        [SerializeField] SubtitleLine[] exitLines;

        [Header("节奏")]
        [Tooltip("进入语音结束后到事件主体开始的停顿（秒）")]
        [SerializeField] float introTail = 0.35f;
        [Tooltip("事件主体时长（秒）。填 0 表示不自动结束，等外部调用 EndEvent()")]
        [SerializeField] float eventDuration = 10f;
        [Tooltip("流程进行中把交互关掉，防止重复点击")]
        [SerializeField] bool lockInteractionWhileBusy = true;
        [Tooltip("结束后是否允许再次点击重播")]
        [SerializeField] bool allowRepeat = true;

        [Header("事件")]
        public UnityEvent onEnterStarted;
        public UnityEvent onEventStarted;
        public UnityEvent onExitStarted;
        public UnityEvent onFinished;

        TalkEventState state = TalkEventState.Ready;
        float phaseTime;
        float phaseStartedAt;
        bool wired;

        public TalkEventState State => state;

        /// <summary>事件主体（如 MaijiuFlow）要接着用同一个 AudioSource 播后续语音。</summary>
        public AudioSource Voice => voice;

        void Awake()
        {
            if (voice == null) voice = GetComponent<AudioSource>();
        }

        void OnEnable()
        {
            Wire(true);
            if (state == TalkEventState.Ready && marker != null) marker.Show();
        }

        void OnDisable() => Wire(false);

        void Wire(bool on)
        {
            if (interactable == null) return;
            if (on == wired) return;
            wired = on;

            if (on)
            {
                interactable.activated.AddListener(OnActivated);
                interactable.selectEntered.AddListener(OnSelected);
                interactable.hoverEntered.AddListener(OnHoverEntered);
                interactable.hoverExited.AddListener(OnHoverExited);
                interactable.selectExited.AddListener(OnSelectExited);
            }
            else
            {
                interactable.activated.RemoveListener(OnActivated);
                interactable.selectEntered.RemoveListener(OnSelected);
                interactable.hoverEntered.RemoveListener(OnHoverEntered);
                interactable.hoverExited.RemoveListener(OnHoverExited);
                interactable.selectExited.RemoveListener(OnSelectExited);
            }
        }

        void OnActivated(ActivateEventArgs args) => Begin();

        /// <summary>
        /// 抓着 / 点按时也当作开始。
        /// 本项目 Starter Assets 的按键映射是 Select=握把、Activate=扳机，
        /// 扳机关联的是 Activate；若交互器的 Allow Hovered Activate 没开，
        /// 悬停时按扳机不会走到 activated，所以再加一条 selectEntered 兜底。
        /// 两条路都进 Begin()，由状态机保证只跑一次。
        /// </summary>
        void OnSelected(SelectEnterEventArgs args) => Begin();

        void OnSelectExited(SelectExitEventArgs args) { if (marker != null) marker.SetHighlight(false); }

        void OnHoverEntered(HoverEnterEventArgs args) { if (marker != null) marker.SetHighlight(true); }
        void OnHoverExited(HoverExitEventArgs args) { if (marker != null) marker.SetHighlight(false); }

        // ---------------- 对外流程接口 ----------------

        /// <summary>开始一次完整的对话事件。进行中重复调用会被忽略。</summary>
        public void Begin()
        {
            if (state == TalkEventState.Intro || state == TalkEventState.Event || state == TalkEventState.Outro)
                return;
            if (state == TalkEventState.Done && !allowRepeat)
                return;

            state = TalkEventState.Intro;
            phaseStartedAt = Time.time;

            if (marker != null) marker.Hide();
            SetInteractableLocked(true);

            if (voice != null && enterClip != null)
            {
                voice.Stop();
                voice.clip = enterClip;
                voice.time = 0f;
                voice.Play();
            }

            if (subtitle != null) subtitle.Play(enterLines, voice);
            onEnterStarted?.Invoke();
        }

        /// <summary>事件主体结束，进入结束语音。没在 Event 阶段时调用无效。</summary>
        public void EndEvent()
        {
            if (state != TalkEventState.Event) return;

            state = TalkEventState.Outro;
            phaseStartedAt = Time.time;

            if (subtitle != null) subtitle.Stop();
            if (voice != null) voice.Stop();

            if (voice != null && exitClip != null)
            {
                voice.clip = exitClip;
                voice.time = 0f;
                voice.Play();
                if (subtitle != null) subtitle.Play(exitLines, voice);
            }

            onExitStarted?.Invoke();
        }

        /// <summary>把流程复位到待触发状态（图标恢复、交互解锁）。</summary>
        public void ResetEvent()
        {
            state = TalkEventState.Ready;
            if (subtitle != null) subtitle.Stop();
            if (voice != null) voice.Stop();
            SetInteractableLocked(false);
            if (marker != null)
            {
                marker.SetHighlight(false);
                marker.Show();
            }
        }

        void Update()
        {
            float elapsed = Time.time - phaseStartedAt;

            switch (state)
            {
                case TalkEventState.Intro:
                    if (PhaseAudioDone(elapsed))
                    {
                        state = TalkEventState.Event;
                        phaseStartedAt = Time.time;
                        onEventStarted?.Invoke();
                    }
                    break;

                case TalkEventState.Event:
                    if (eventDuration > 0f && elapsed >= eventDuration)
                        EndEvent();
                    break;

                case TalkEventState.Outro:
                    if (PhaseAudioDone(elapsed))
                    {
                        state = TalkEventState.Done;
                        onFinished?.Invoke();
                        if (allowRepeat) SetInteractableLocked(false);
                        if (marker != null && allowRepeat) marker.Show();
                    }
                    break;
            }
        }

        /// <summary>本阶段音频是否播完（没有音频片段时按固定时长兜底）。</summary>
        bool PhaseAudioDone(float elapsed)
        {
            if (voice == null || voice.clip == null) return elapsed >= 1f;
            if (voice.isPlaying) return false;
            return elapsed >= Mathf.Max(0.2f, introTail);
        }

        void SetInteractableLocked(bool locked)
        {
            if (interactable != null && lockInteractionWhileBusy)
                interactable.enabled = !locked;
        }

        // ---------------- 调试 ----------------

        [ContextMenu("Debug Begin")]
        void DebugBegin() => Begin();

        [ContextMenu("Debug EndEvent")]
        void DebugEndEvent() => EndEvent();

        [ContextMenu("Debug Reset")]
        void DebugReset() => ResetEvent();
    }
}
