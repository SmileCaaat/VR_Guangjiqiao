using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 酒馆老板的动作状态机：读 <see cref="MaijiuFlow"/> 的流程状态来切动画。
    ///
    /// 对应关系：
    ///   还没触发事件（Idle / Done）→ 在「站立待机」和「拍打（Patting）」之间随机切换
    ///   触发事件、聊到弹出「购买酒水」（Greeting / WaitBuy）→ Talking
    ///   点了「购买酒水」（Buying）→ 举火把（Standing Torch Light Torch）播 pouringHold 秒，然后回随机待机
    ///   点了「接受任务」（Accepting）→ Opening，播完由控制器自动接 Talking
    ///
    /// 状态名要和 AnimatorController 里的 state 名一致（默认 Idle / Patting / Talking / Pouring / Opening）。
    /// </summary>
    [DisallowMultipleComponent]
    public class BossAnimator : MonoBehaviour
    {
        [Header("引用")]
        [SerializeField] Animator animator;
        [Tooltip("留空则自动找场景里的 MaijiuFlow")]
        [SerializeField] MaijiuFlow flow;

        [Header("State 名称")]
        [SerializeField] string idleA = "Idle";
        [SerializeField] string idleB = "Patting";
        [SerializeField] string talking = "Talking";
        [SerializeField] string pouring = "Pouring";
        [SerializeField] string opening = "Opening";

        [Header("节奏")]
        [Tooltip("两次待机切换之间的随机间隔（秒）：x = 最短，y = 最长")]
        [SerializeField] Vector2 idleSwitchInterval = new Vector2(4f, 9f);
        [Tooltip("动作之间淡入淡出的时长（秒）")]
        [SerializeField] float fadeTime = 0.25f;
        [Tooltip("点「购买酒水」后举火把持续多久（秒），到时间自动回随机待机")]
        [SerializeField] float pouringHold = 2f;

        string current;
        float idleTimer;
        bool showingA = true;
        float pourTimer;
        MaijiuFlow.FlowState prevState = (MaijiuFlow.FlowState)(-1);

        void Awake()
        {
            if (animator == null) animator = GetComponentInChildren<Animator>();
            if (flow == null) flow = FindFirstObjectByType<MaijiuFlow>();
        }

        void Start()
        {
            if (animator == null) return;
            showingA = true;
            Play(idleA);
            ResetIdleTimer();
        }

        void Update()
        {
            if (animator == null) return;

            var state = flow != null ? flow.State : MaijiuFlow.FlowState.Idle;

            // 流程状态一变就重置举火把的计时：只有刚点完「购买酒水」那一下才举
            if (state != prevState)
            {
                prevState = state;
                pourTimer = state == MaijiuFlow.FlowState.Buying ? Mathf.Max(0.01f, pouringHold) : 0f;
            }

            if (pourTimer > 0f)
            {
                pourTimer -= Time.deltaTime;
                Play(pouring);
                return;                        // 到点后下一帧落到待机分支
            }

            string target = ActionFor(state);

            if (target == null)
            {
                TickIdle();
                return;
            }

            Play(target);
        }

        /// <summary>流程状态 → 应该播的动作；返回 null 表示「处于待机，随机切换」。</summary>
        string ActionFor(MaijiuFlow.FlowState state)
        {
            switch (state)
            {
                case MaijiuFlow.FlowState.Idle:
                case MaijiuFlow.FlowState.Done:
                    return null;
                case MaijiuFlow.FlowState.Greeting:
                case MaijiuFlow.FlowState.WaitBuy:
                    return talking;
                case MaijiuFlow.FlowState.Buying:
                case MaijiuFlow.FlowState.WaitAccept:
                    // 举火把只在点完的那一小会儿（见 pouringHold），之后回随机待机
                    return null;
                case MaijiuFlow.FlowState.Accepting:
                    return opening;
                default:
                    return null;
            }
        }

        void TickIdle()
        {
            // 从非待机动作回到待机时，先把随机序列接上
            if (current != idleA && current != idleB)
            {
                showingA = Random.value < 0.5f;
                Play(showingA ? idleA : idleB);
                ResetIdleTimer();
                return;
            }

            idleTimer -= Time.deltaTime;
            if (idleTimer > 0f) return;

            showingA = !showingA;
            Play(showingA ? idleA : idleB);
            ResetIdleTimer();
        }

        void ResetIdleTimer()
        {
            float min = Mathf.Max(0.1f, idleSwitchInterval.x);
            float max = Mathf.Max(min, idleSwitchInterval.y);
            idleTimer = Random.Range(min, max);
        }

        void Play(string stateName)
        {
            if (string.IsNullOrEmpty(stateName) || current == stateName) return;

            bool hadState = !string.IsNullOrEmpty(current);
            current = stateName;

            if (hadState && fadeTime > 0f)
                animator.CrossFadeInFixedTime(stateName, fadeTime, 0);
            else
                animator.Play(stateName, 0, 0f);
        }

        /// <summary>外部想强制播某个动作（调试用）。</summary>
        [ContextMenu("Debug 播 Talking")]
        void DebugTalking()
        {
            current = null;
            Play(talking);
        }
    }
}
