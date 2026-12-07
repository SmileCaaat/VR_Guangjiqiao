using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 玩家进入桥头老人范围后，顺序播放 qt_1~qt_4。
    /// 每段语音播放时随机选择呼吸待机或招手，招手片段结束后回到待机。
    /// 全部语音结束后显示前进指引。
    /// </summary>
    [DefaultExecutionOrder(100)]
    [DisallowMultipleComponent]
    public class BridgeElderNarrationController : MonoBehaviour
    {
        [Header("触发")]
        [SerializeField, Min(0.5f)] private float triggerRadius = 3f;
        [SerializeField] private bool playOnce = true;

        [Header("语音")]
        [SerializeField] private AudioClip[] narrationClips;
        [SerializeField, Range(0f, 1f)] private float voiceVolume = 1f;
        [SerializeField] private AudioSource voice;

        [Header("字幕")]
        [Tooltip("留空自动找相机上的 SubtitlePlayer")]
        [SerializeField] private SubtitlePlayer subtitle;
        [Tooltip("与 narrationClips 一一对应；某一项留空则那一段不显示字幕")]
        [SerializeField] private string[] narrationTexts;

        [Header("动画")]
        [SerializeField] private Animator animator;
        [Tooltip("模型自带的控制器里没有这两个状态时，自动挂上这个控制器")]
        [SerializeField] private RuntimeAnimatorController elderAnimatorController;
        [SerializeField] private AnimationClip breathingIdleClip;
        [SerializeField] private AnimationClip wavingClip;
        [SerializeField, Min(0.01f)] private float actionFade = 0.25f;
        [SerializeField] private string idleStateName = "BreathingIdle";
        [SerializeField] private string waveStateName = "Waving";

        [Header("任务标记")]
        [Tooltip("头顶任务图标：待触发时常驻显示提示玩家，语音开始后隐藏")]
        [SerializeField] private QuestMarker marker;

        [Header("避免与其他对话冲突")]
        [SerializeField] private NpcIdleAnimator npcIdleAnimator;
        [SerializeField] private TalkEventController talkEvent;
        [SerializeField] private XRBaseInteractable interactable;

        [Header("语音结束后的指引")]
        [SerializeField] private GameObject guidePanel;
        [Tooltip("指引停留时长（秒），招手动作为同步播放")]
        [SerializeField, Min(0f)] private float guideDuration = 2.5f;

        private CharacterController player;
        private Coroutine playRoutine;
        private bool hasPlayed;
        private bool isPlaying;
        private bool idleAnimatorWasEnabled;
        private bool talkWasEnabled;
        private bool interactableWasEnabled;
        private bool interactionsSuspended;
        private int idleStateHash;
        private int waveStateHash;
        private bool gateOpened;   // 开场旁白让位后置位，之后不再收图标

        public bool IsPlaying => isPlaying;
        public bool HasPlayed => hasPlayed;

        private void Awake()
        {
            idleStateHash = Animator.StringToHash(idleStateName);
            waveStateHash = Animator.StringToHash(waveStateName);

            if (voice == null) voice = GetComponent<AudioSource>();
            if (animator == null) animator = GetComponentInChildren<Animator>();
            if (npcIdleAnimator == null) npcIdleAnimator = GetComponentInChildren<NpcIdleAnimator>();
            if (talkEvent == null) talkEvent = GetComponent<TalkEventController>();
            if (marker == null) marker = GetComponentInChildren<QuestMarker>(true);
            if (interactable == null) interactable = GetComponentInChildren<XRBaseInteractable>(true);
            player = FindFirstObjectByType<CharacterController>(FindObjectsInactive.Include);

            if (voice != null)
            {
                voice.playOnAwake = false;
                voice.loop = false;
                voice.spatialBlend = 0f;
                voice.dopplerLevel = 0f;
                voice.volume = voiceVolume;
            }

            if (guidePanel != null)
                guidePanel.SetActive(false);
        }

        private void Start()
        {
            // Awake 全部跑完后再判断开场旁白，避免同帧顺序不确定。
            LoginNarrationController login = LoginNarrationController.Instance;
            if (login == null || login.IsFinished) OpenGate();
        }

        private void OpenGate()
        {
            if (gateOpened) return;
            gateOpened = true;
            // 待触发时头顶挂任务图标，玩家远远就能看到这里有事件。
            if (marker != null) marker.Show();
        }

        private void Update()
        {
            if (isPlaying || (hasPlayed && playOnce)) return;

            // 开场旁白优先级最高：它没播完之前，老人既不抢语音，也不挂任务图标。
            // 用 IsFinished 而不是 IsPlaying，是为了把「开场白还没开始的那 0.35 秒」也挡住。
            LoginNarrationController login = LoginNarrationController.Instance;
            if (login != null && !login.IsFinished) return;

            OpenGate();

            if (PlayerInRange()) Begin();
        }

        private bool PlayerInRange()
        {
            Transform target = player != null ? player.transform : Camera.main != null ? Camera.main.transform : null;
            if (target == null) return false;
            return (target.position - transform.position).sqrMagnitude <= triggerRadius * triggerRadius;
        }

        /// <summary>开始桥头老人语音流程；播放中重复调用会被忽略。</summary>
        public void Begin()
        {
            if (isPlaying || (hasPlayed && playOnce)) return;

            // 开场旁白期间不允许被外部直接拉起，保证「开场白 > 老人语音」的先后顺序。
            LoginNarrationController login = LoginNarrationController.Instance;
            if (login != null && !login.IsFinished) return;

            hasPlayed = true;
            if (playRoutine != null)
                StopCoroutine(playRoutine);

            playRoutine = StartCoroutine(PlayRoutine());
        }

        private IEnumerator PlayRoutine()
        {
            isPlaying = true;
            SuspendOtherInteractions();
            HideGuide();
            if (marker != null) marker.Hide();

            if (voice == null || narrationClips == null || narrationClips.Length == 0)
            {
                Debug.LogWarning("桥头老人旁白未配置音频，已结束流程。", this);
                FinishPlayback();
                yield break;
            }

            if (subtitle == null) subtitle = FindSubtitlePlayer();

            // 念白期间保持呼吸待机，四段全部念完才招手。
            CrossFadeAction(false);
            voice.Stop();

            // 一段一段播：AudioSource 只能调度「当前 clip」，多段要逐段赋值再 PlayScheduled，
            // 否则调度的是空 clip（有设备也听不到声）。
            for (int i = 0; i < narrationClips.Length; i++)
            {
                AudioClip clip = narrationClips[i];
                if (clip == null) continue;

                voice.clip = clip;
                voice.time = 0f;
                double startTime = AudioSettings.dspTime + 0.05;
                voice.PlayScheduled(startTime);

                ShowSubtitle(TextAt(i));

                // 正常音频设备按 dsp 时钟等；无设备时按片段时长兜底，字幕不会一闪而过。
                float elapsed = 0f;
                float guard = clip.length + 0.15f;
                while (elapsed < guard ||
                       (AudioSettings.dspTime < startTime + clip.length && voice.isPlaying))
                {
                    elapsed += Time.unscaledDeltaTime;
                    yield return null;
                }

                HideSubtitle();
            }

            voice.Stop();

            // 语音播完 → 招手 + 弹出前进指引（停留 guideDuration）
            yield return WaveAndGuide();

            FinishPlayback();
        }

        /// <summary>招手一次，同时弹出前进指引；指引收走后等招手动作为完再回呼吸待机。</summary>
        private IEnumerator WaveAndGuide()
        {
            CrossFadeAction(true);
            ShowGuide();

            float elapsed = 0f;
            while (elapsed < guideDuration)
            {
                elapsed += Time.unscaledDeltaTime;
                yield return null;
            }

            HideGuide();

            float waveLength = wavingClip != null ? wavingClip.length : guideDuration;
            while (elapsed < waveLength)
            {
                elapsed += Time.unscaledDeltaTime;
                yield return null;
            }

            CrossFadeAction(false);
        }

        private string TextAt(int index)
        {
            if (narrationTexts == null || index < 0 || index >= narrationTexts.Length) return null;
            return narrationTexts[index];
        }

        private SubtitlePlayer FindSubtitlePlayer()
        {
            var cam = Camera.main;
            if (cam != null)
            {
                var onCam = cam.GetComponentInChildren<SubtitlePlayer>(true);
                if (onCam != null) return onCam;
            }

            return FindFirstObjectByType<SubtitlePlayer>(FindObjectsInactive.Include);
        }

        private void ShowSubtitle(string text)
        {
            if (subtitle == null || string.IsNullOrEmpty(text)) return;
            subtitle.ShowLine(text);
        }

        private void HideSubtitle()
        {
            if (subtitle != null) subtitle.HideLine();
        }

        private void CrossFadeAction(bool waving)
        {
            if (!EnsureAnimatorReady()) return;

            string stateName = waving ? waveStateName : idleStateName;
            animator.CrossFadeInFixedTime(stateName, actionFade, 0, 0f);
        }

        /// <summary>
        /// 保证 animator 存在且控制器里有待机/招手两个状态。
        /// 模型可能被换过后加，每次播放前补查一次；控制器不对就换成 <see cref="elderAnimatorController"/>。
        /// </summary>
        private bool EnsureAnimatorReady()
        {
            if (animator == null) animator = GetComponentInChildren<Animator>(true);
            if (animator == null) return false;

            RuntimeAnimatorController controller = animator.runtimeAnimatorController;
            bool hasStates = controller != null && animator.HasState(0, idleStateHash);

            if (elderAnimatorController != null && (!hasStates || controller != elderAnimatorController))
            {
                // 只在缺状态时换，避免覆盖美术已经配好的、同样带这两个状态的控制器。
                if (!hasStates)
                {
                    animator.runtimeAnimatorController = elderAnimatorController;
                    animator.Rebind();
                }
            }

            return animator.isActiveAndEnabled;
        }

        private void SuspendOtherInteractions()
        {
            if (interactionsSuspended) return;
            interactionsSuspended = true;

            if (npcIdleAnimator != null)
            {
                idleAnimatorWasEnabled = npcIdleAnimator.enabled;
                npcIdleAnimator.enabled = false;
            }

            if (talkEvent != null)
            {
                talkWasEnabled = talkEvent.enabled;
                talkEvent.enabled = false;
            }

            if (interactable != null)
            {
                interactableWasEnabled = interactable.enabled;
                interactable.enabled = false;
            }
        }

        private void RestoreOtherInteractions()
        {
            if (!interactionsSuspended) return;

            if (npcIdleAnimator != null && idleAnimatorWasEnabled)
                npcIdleAnimator.enabled = true;
            if (talkEvent != null && talkWasEnabled)
                talkEvent.enabled = true;
            if (interactable != null && interactableWasEnabled)
                interactable.enabled = true;

            interactionsSuspended = false;
        }

        private void FinishPlayback()
        {
            isPlaying = false;
            playRoutine = null;
            RestoreOtherInteractions();
            // playOnce 表示一次性事件：播完就当任务完成，图标不再出现。
            if (marker != null && !playOnce) marker.Show();
            // 指引已在 WaveAndGuide 里按时长收起，这里不要再弹一次。
            Debug.Log("桥头老人四段语音播放完成，已招手致意。", this);
        }

        private void ShowGuide()
        {
            if (guidePanel == null) return;

            // 停留时长由 WaveAndGuide 控制（与招手动作同步），这里只负责显示。
            guidePanel.SetActive(true);
        }

        public void HideGuide()
        {
            if (guidePanel != null)
                guidePanel.SetActive(false);
        }

        private void OnDisable()
        {
            if (playRoutine != null)
            {
                StopCoroutine(playRoutine);
                playRoutine = null;
            }

            if (voice != null) voice.Stop();
            HideSubtitle();
            isPlaying = false;
            RestoreOtherInteractions();
            HideGuide();
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(1f, 0.75f, 0.1f, 0.35f);
            Gizmos.DrawWireSphere(transform.position, triggerRadius);
        }

        [ContextMenu("Debug 播放桥头老人语音")]
        private void DebugPlay()
        {
            hasPlayed = false;
            Begin();
        }

        /// <summary>换过模型之后点一下：重新抓取子物体上的 Animator / 互动组件引用。</summary>
        [ContextMenu("重新接子物体引用")]
        private void RelinkChildren()
        {
            animator = GetComponentInChildren<Animator>(true);
            npcIdleAnimator = GetComponentInChildren<NpcIdleAnimator>(true);
            interactable = GetComponentInChildren<XRBaseInteractable>(true);

            if (animator != null && animator.runtimeAnimatorController == null && elderAnimatorController != null)
                animator.runtimeAnimatorController = elderAnimatorController;

            Debug.Log("桥头老人：已重新接子物体引用（animator=" + (animator != null) +
                      ", npcIdle=" + (npcIdleAnimator != null) +
                      ", interactable=" + (interactable != null) + "）", this);
        }
    }
}
