using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// NPC 待机姿态切换：平时播 Idle（自顾自站着），对话事件开始后切到 LookPlayer（转向并看向玩家）。
    ///
    /// 两个动画来自同一个骨架的两个 FBX（Standing W_Briefcase Idle / Idle），由 Animator
    /// 控制器的 Idle、LookPlayer 两个状态承载，这里只负责在正确时机 CrossFade，
    /// 不改角色朝向——转向由动画本身表达。
    /// </summary>
    [DisallowMultipleComponent]
    public class NpcIdleAnimator : MonoBehaviour
    {
        [Header("引用")]
        [Tooltip("留空时自动取子物体上的 Animator")]
        [SerializeField] Animator animator;
        [Tooltip("留空时自动取父物体上的 TalkEventController")]
        [SerializeField] TalkEventController talk;

        [Header("状态名")]
        [SerializeField] string idleState = "Idle";
        [SerializeField] string lookState = "LookPlayer";
        [Tooltip("两个姿态之间的过渡时长（秒）")]
        [SerializeField] float fade = 0.45f;

        bool looking;

        public bool IsLooking => looking;

        void Reset()
        {
            animator = GetComponentInChildren<Animator>();
            talk = GetComponentInParent<TalkEventController>();
        }

        void Awake()
        {
            if (animator == null) animator = GetComponentInChildren<Animator>();
            if (talk == null) talk = GetComponentInParent<TalkEventController>();
        }

        void OnEnable()
        {
            if (talk != null)
            {
                talk.onEnterStarted.AddListener(OnTalkStarted);
                talk.onFinished.AddListener(OnTalkFinished);
            }

            // 中途启用时按当前流程状态对齐，避免对话中突然回到待机
            bool inTalk = talk != null &&
                          (talk.State == TalkEventState.Intro ||
                           talk.State == TalkEventState.Event ||
                           talk.State == TalkEventState.Outro);
            Play(inTalk ? lookState : idleState, 0f);
        }

        void OnDisable()
        {
            if (talk != null)
            {
                talk.onEnterStarted.RemoveListener(OnTalkStarted);
                talk.onFinished.RemoveListener(OnTalkFinished);
            }
        }

        void OnTalkStarted() => SetLooking(true);
        void OnTalkFinished() => SetLooking(false);

        /// <summary>手动切换姿态。true = 看向玩家，false = 平时待机。</summary>
        public void SetLooking(bool value)
        {
            if (looking == value) return;
            looking = value;
            Play(value ? lookState : idleState, fade);
        }

        void Play(string stateName, float fadeTime)
        {
            if (animator == null || string.IsNullOrEmpty(stateName)) return;
            if (!animator.isActiveAndEnabled) return;

            if (fadeTime <= 0.001f) animator.Play(stateName, 0, 0f);
            else animator.CrossFadeInFixedTime(stateName, fadeTime, 0, 0f);
        }

        [ContextMenu("Debug Look")]
        void DebugLook() => SetLooking(true);

        [ContextMenu("Debug Idle")]
        void DebugIdle() => SetLooking(false);
    }
}
