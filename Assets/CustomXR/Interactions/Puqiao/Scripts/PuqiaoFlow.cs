using System;
using System.Collections;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 浮桥启闭任务的流程主体，挂在 Interact_Puqiao 根节点上与 <see cref="TalkEventController"/> 配合：
    ///
    /// 点击胶囊 → TalkEventController 播第一句（Intro：VO_01「莫再往前走了」）
    ///   → onEventStarted 由本脚本接手，连播 VO_02 ~ VO_07（讲浮桥为何要开、开了又怎么合）
    ///   → 第七句讲完，弹出「观察广济桥浮桥的启闭方式」横幅（HintBanner）
    ///   → 玩家用手柄射线点一下横幅
    ///   → 播浮桥启闭动画（桥板掀起 + 船撑开，停一会儿再合上）→ EndEvent 收尾，图标复位
    ///
    /// 语音全部走 TalkEventController 的同一个 AudioSource，避免两路声音叠在一起；
    /// 每句之间留 gap 秒，靠 voice.isPlaying 轮询推进，被外部 Stop 也能安全结束。
    /// </summary>
    [DisallowMultipleComponent]
    public class PuqiaoFlow : MonoBehaviour
    {
        /// <summary>一句语音对应的一组字幕（SubtitleLine[] 不能直接做"数组的数组"）。</summary>
        [Serializable]
        public class SubtitleBlock
        {
            public SubtitleLine[] lines;
        }

        enum FlowState
        {
            Idle,           // 等待点击触发
            Explaining,     // 连播第二句到第七句
            WaitingClick,   // 第七句讲完，等玩家点提示横幅
            Watching,       // 正在播浮桥启闭动画
            Done            // 已收尾
        }

        [Header("引用")]
        [SerializeField] TalkEventController talk;
        [Tooltip("与 TalkEventController 共用同一个 AudioSource，留空则自动取")]
        [SerializeField] AudioSource voice;
        [Tooltip("跟随相机 Canvas 上的 SubtitlePlayer（与 TalkEventController 用同一个）")]
        [SerializeField] SubtitlePlayer subtitle;

        [Header("语音")]
        [Tooltip("点击胶囊后依次播放（第一句由 TalkEventController 的 enterClip 播）")]
        [SerializeField] AudioClip[] clips;
        [Tooltip("与 clips 一一对应的字幕，时间以该句音频为 0 点")]
        [SerializeField] SubtitleBlock[] lines;

        [Header("节奏")]
        [Tooltip("两句之间的停顿（秒）")]
        [SerializeField] float gap = 0.18f;

        [Header("观看启闭")]
        [Tooltip("第七句讲完后弹出的提示横幅（玩家点它才开始播动画）")]
        [SerializeField] HintBanner hint;
        [Tooltip("横幅上显示的图，留空则用预制体自带的图")]
        [SerializeField] Sprite hintSprite;
        [Tooltip("最后一句讲完后隔多久弹横幅（秒）")]
        [SerializeField] float hintDelay = 0.35f;
        [Tooltip("浮桥启闭动画")]
        [SerializeField] PuqiaoBridgeGate gate;
        [Tooltip("开桥到位后停留多久再合桥（秒），留给玩家看清水面上开了多宽")]
        [SerializeField] float holdOpen = 2f;
        [Tooltip("演示完是否自动合桥。关掉则停在开桥状态，等后续流程（放木板）推进")]
        [SerializeField] bool autoClose = true;

        public bool IsRunning => state == FlowState.Explaining;
        public bool IsFinished => state == FlowState.Done;
        public bool IsWaitingClick => state == FlowState.WaitingClick;

        Coroutine running;
        FlowState state;

        void Awake()
        {
            if (talk == null) talk = GetComponent<TalkEventController>();
            if (voice == null && talk != null) voice = talk.Voice;
            if (voice == null) voice = GetComponent<AudioSource>();
            if (subtitle == null) subtitle = FindFirstObjectByType<SubtitlePlayer>(FindObjectsInactive.Include);
        }

        void OnEnable()
        {
            if (talk != null)
            {
                talk.onEventStarted.AddListener(OnTalkEventStarted);
                talk.onFinished.AddListener(OnTalkFinished);
            }
        }

        void OnDisable()
        {
            if (talk != null)
            {
                talk.onEventStarted.RemoveListener(OnTalkEventStarted);
                talk.onFinished.RemoveListener(OnTalkFinished);
            }

            DetachHint();
            StopRoutine();
        }

        void OnTalkEventStarted()
        {
            if (state == FlowState.Explaining) return;
            state = FlowState.Explaining;
            StopRoutine();
            running = StartCoroutine(ExplainRoutine());
        }

        IEnumerator ExplainRoutine()
        {
            int count = clips != null ? clips.Length : 0;
            for (int i = 0; i < count; i++)
            {
                yield return PlayClip(clips[i], LinesAt(i));
                if (state != FlowState.Explaining) yield break;
            }

            // 最后一句讲完：有横幅就先弹出来，等玩家点头再演浮桥启闭
            if (hint != null)
            {
                state = FlowState.WaitingClick;
                if (hintDelay > 0f) yield return new WaitForSeconds(hintDelay);
                if (state != FlowState.WaitingClick) yield break;

                AttachHint();
                hint.Show(hintSprite);
                running = null;
                yield break;
            }

            FinishAll();
        }

        void AttachHint()
        {
            if (hint == null) return;
            hint.Clicked -= OnHintClicked;
            hint.Clicked += OnHintClicked;
        }

        void DetachHint()
        {
            if (hint == null) return;
            hint.Clicked -= OnHintClicked;
        }

        void OnHintClicked()
        {
            DetachHint();
            if (hint != null) hint.Hide(true);
            if (state != FlowState.WaitingClick) return;

            state = FlowState.Watching;
            StopRoutine();
            running = StartCoroutine(WatchRoutine());
        }

        /// <summary>点完横幅 → 开桥 → 停留 → （可选）合桥 → 收尾。</summary>
        IEnumerator WatchRoutine()
        {
            if (gate != null)
            {
                yield return gate.OpenRoutine();
                if (state != FlowState.Watching) yield break;

                if (holdOpen > 0f) yield return new WaitForSeconds(holdOpen);
                if (state != FlowState.Watching) yield break;

                if (autoClose)
                {
                    yield return gate.CloseRoutine();
                    if (state != FlowState.Watching) yield break;
                }
            }

            FinishAll();
        }

        void FinishAll()
        {
            state = FlowState.Done;
            running = null;

            // 交给 TalkEventController 播 Exit 语音、收尾（Exit 为空时按 introTail 的兜底时长结束）
            if (talk != null) talk.EndEvent();
        }

        void OnTalkFinished()
        {
            StopRoutine();
            state = FlowState.Idle;
        }

        /// <summary>
        /// TalkEventController 被外部复位（ResetEvent）时本流程也要跟着回 Idle，
        /// 否则 State 会卡在 Explaining，下次点击被准入判断挡掉，表现为"第二次点击没反应"。
        /// </summary>
        void Update()
        {
            if (talk != null && talk.State == TalkEventState.Ready && state != FlowState.Idle)
            {
                StopRoutine();
                DetachHint();
                if (hint != null) hint.Hide(true);
                if (gate != null && !gate.IsOpen) gate.SetInstant(false);
                state = FlowState.Idle;
            }
        }

        /// <summary>播一句并等它结束，同时按这句的时间轴显示字幕。</summary>
        IEnumerator PlayClip(AudioClip clip, SubtitleLine[] caption)
        {
            if (clip == null || voice == null) yield break;

            voice.Stop();
            voice.clip = clip;
            voice.time = 0f;
            voice.Play();
            if (subtitle != null) subtitle.Play(caption, voice);

            yield return null;                       // 等一帧让 isPlaying 生效
            while (voice != null && voice.isPlaying) yield return null;

            if (gap > 0f) yield return new WaitForSeconds(gap);
        }

        /// <summary>取第 i 句语音对应的字幕，越界或缺失时返回 null。</summary>
        SubtitleLine[] LinesAt(int i)
        {
            if (lines == null || i < 0 || i >= lines.Length || lines[i] == null) return null;
            return lines[i].lines;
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

        [ContextMenu("Debug 复位")]
        void DebugReset()
        {
            if (talk != null) talk.ResetEvent();
            if (hint != null)
            {
                DetachHint();
                hint.Hide(true);
            }
            if (gate != null) gate.SetInstant(false);
            state = FlowState.Idle;
        }
    }
}
