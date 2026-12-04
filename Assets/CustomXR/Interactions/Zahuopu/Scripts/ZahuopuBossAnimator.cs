using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 杂货铺老板的动作状态机，由 <see cref="ZahuopuFlow"/> 推动：
    ///
    ///   Idle      → 待机（`Orc Idle`，循环）。玩家还没进店时就是这个
    ///   Gesturing → 招呼客人期间做 `Happy Hand Gesture`，播完一遍歇一下再重播
    ///   Door      → 从柜台下面掏东西那一下（`Opening Door Inwards`），播完一遍自动回 Idle
    ///
    /// 控制器 `AC_Zahuopu` 里没有过渡连边，全靠这里 `CrossFadeInFixedTime(状态名)`。
    /// 注意：刚 `Awake` 完的 Animator 还没绑定控制器，`OnEnable` 里 Play 可能被忽略（停在 A 姿势），
    /// 所以第一次 Play 放在 `Start`。
    /// </summary>
    [DisallowMultipleComponent]
    public class ZahuopuBossAnimator : MonoBehaviour
    {
        [Header("引用")]
        [Tooltip("留空则自动找子物体上的 Animator")]
        [SerializeField] Animator animator;

        [Header("State 名称")]
        [SerializeField] string idleState = "Idle";
        [Tooltip("掏东西 / 开门的动作")]
        [SerializeField] string doorState = "OpeningDoor";
        [Tooltip("招呼客人时做的动作（默认只留 HappyGesture，多填就会轮着播）")]
        [SerializeField] string[] gestureStates = { "HappyGesture" };

        [Header("节奏")]
        [Tooltip("招呼期间每个随机动作持续多久（秒）：x 最短，y 最长（只配一个动作时不生效）")]
        [SerializeField] Vector2 gestureInterval = new Vector2(2.2f, 3.6f);
        [Tooltip("只配一个动作时：那一段播完歇多久再重播（秒）")]
        [SerializeField] float singleGestureGap = 0.3f;
        [Tooltip("动作之间淡入淡出时长（秒）")]
        [SerializeField] float fadeTime = 0.25f;

        enum Mode { Idle, Gesturing, Door }

        Mode mode = Mode.Idle;
        string current;
        float timer;

        /// <summary>Door 动作一遍有多长（秒），给流程脚本决定什么时候开口。</summary>
        public float DoorSeconds { get; private set; } = 3.2f;

        /// <summary>当前模式名（调试用）</summary>
        public string ModeName => mode.ToString();

        void Awake()
        {
            if (animator == null) animator = GetComponentInChildren<Animator>(true);
            if (animator != null)
            {
                // 这些动作都是原地做的，别让根骨骼位移把老板带着走
                animator.applyRootMotion = false;
            }
            DoorSeconds = LookupLength(doorState, 3.2f);
        }

        void Start() => PlayIdle();

        void OnEnable() { if (current != null) Play(idleState); }

        /// <summary>待机（循环）。</summary>
        public void PlayIdle()
        {
            mode = Mode.Idle;
            Play(idleState);
        }

        /// <summary>开始「边说边比划」。</summary>
        public void StartGesturing()
        {
            mode = Mode.Gesturing;
            timer = 0f;
            Play(NextGesture());
        }

        /// <summary>做一遍掏东西 / 开门的动作，播完回待机。</summary>
        public void PlayDoor()
        {
            mode = Mode.Door;
            Play(doorState);
            timer = DoorSeconds;
        }

        void Update()
        {
            if (animator == null || mode == Mode.Idle) return;

            timer -= Time.deltaTime;
            if (timer > 0f) return;

            if (mode == Mode.Door) PlayIdle();
            else Play(NextGesture());
        }

        string NextGesture()
        {
            if (gestureStates == null || gestureStates.Length == 0) return idleState;

            if (gestureStates.Length == 1)
            {
                // 只有一个动作（HappyGesture）：按片段真实长度计时，播完歇一口气再重播，
                // 这样整段动作能完整做完，不会卡在最后一帧上
                string only = gestureStates[0];
                timer = LookupLength(only, gestureInterval.x) + Mathf.Max(0f, singleGestureGap);
                return only;
            }

            float min = Mathf.Max(0.5f, gestureInterval.x);
            float max = Mathf.Max(min, gestureInterval.y);
            timer = Random.Range(min, max);

            // 别连着同一个（两个动作时观感差别很大）
            int i = Random.Range(0, gestureStates.Length);
            if (gestureStates[i] == current) i = (i + 1) % gestureStates.Length;
            return gestureStates[i];
        }

        void Play(string stateName)
        {
            if (animator == null || string.IsNullOrEmpty(stateName)) return;
            if (current == stateName)
            {
                // Gesturing 里同一个动作要重播：必须 Play(name, 0, 0) 才会真正回到第一帧。
                // CrossFadeInFixedTime 到它自己只会重置计时器，动画仍停在上一次的尾声（姿势僵住）。
                if (mode != Mode.Idle) animator.Play(stateName, 0, 0f);
                return;
            }

            bool hadState = !string.IsNullOrEmpty(current);
            current = stateName;

            if (hadState && fadeTime > 0f) animator.CrossFadeInFixedTime(stateName, fadeTime, 0);
            else animator.Play(stateName, 0, 0f);
        }

        float LookupLength(string stateName, float fallback)
        {
            if (animator == null || animator.runtimeAnimatorController == null) return fallback;
            foreach (var c in animator.runtimeAnimatorController.animationClips)
                if (c != null && c.name == stateName) return c.length;
            return fallback;
        }
    }
}
