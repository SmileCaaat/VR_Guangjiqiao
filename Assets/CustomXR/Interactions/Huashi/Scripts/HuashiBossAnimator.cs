using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 画师的动作状态机，由 <see cref="HuashiFlow"/> 推动：
    ///
    ///   Idle      → 待机，在 `Breathing Idle` / `Orc Idle` 两个里面随机换着来
    ///   Gesturing → 招呼客人，在 `HappyGesture` / `See` / `HeadNod` 三个里面随机换着来
    ///   Give      → 递画那一下（`Give`），播完一遍自动回待机
    ///
    /// 控制器 `AC_Huashi` 里没有过渡连边，全靠这里 `CrossFadeInFixedTime(状态名)`。
    /// 同一个状态要重播时必须 `Play(name, 0, 0)`：CrossFade 到它自己只会重置计时器，
    /// 动画仍停在上一次的尾声（试过，姿势会僵在最后一帧）。
    /// </summary>
    [DisallowMultipleComponent]
    public class HuashiBossAnimator : MonoBehaviour
    {
        [Header("引用")]
        [Tooltip("留空则自动找子物体上的 Animator")]
        [SerializeField] Animator animator;

        [Header("State 名称")]
        [Tooltip("待机动作，会随机轮换")]
        [SerializeField] string[] idleStates = { "Idle", "OrcIdle" };
        [Tooltip("招呼客人时的动作，会随机轮换")]
        [SerializeField] string[] gestureStates = { "HappyGesture", "See", "HeadNod" };
        [Tooltip("递画那一下")]
        [SerializeField] string giveState = "Give";

        [Header("节奏")]
        [Tooltip("一遍动作播完歇多久再换下一个（秒）")]
        [SerializeField] float restGap = 0.3f;
        [Tooltip("动作之间淡入淡出时长（秒）")]
        [SerializeField] float fadeTime = 0.25f;

        enum Mode { Idle, Gesturing, Give }

        Mode mode = Mode.Idle;
        string current;
        float timer;

        /// <summary>Give 动作一遍有多长（秒）。</summary>
        public float GiveSeconds { get; private set; } = 5.4f;

        /// <summary>当前模式名（调试用）</summary>
        public string ModeName => mode.ToString();

        /// <summary>当前状态名（调试用）</summary>
        public string CurrentState => current;

        void Awake()
        {
            if (animator == null) animator = GetComponentInChildren<Animator>(true);
            if (animator != null) animator.applyRootMotion = false;
            GiveSeconds = LookupLength(giveState, 5.4f);
        }

        // 第一次 Play 放 Start：Awake 里 Animator 还没绑定控制器，会被忽略（停在 A 姿势）
        void Start() => PlayIdle();

        void OnEnable() { if (current != null) Play(idleStates != null && idleStates.Length > 0 ? idleStates[0] : "Idle"); }

        /// <summary>回到待机（在待机动作里随机挑一个）。</summary>
        public void PlayIdle()
        {
            mode = Mode.Idle;
            Play(Next(idleStates, idleFallback: "Idle"));
        }

        /// <summary>开始「边说边比划」。</summary>
        public void StartGesturing()
        {
            mode = Mode.Gesturing;
            Play(Next(gestureStates, idleFallback: "HappyGesture"));
        }

        /// <summary>做一遍递画，播完自动回待机。</summary>
        public void PlayGive()
        {
            mode = Mode.Give;
            Play(giveState);
            timer = GiveSeconds;
        }

        void Update()
        {
            if (animator == null) return;

            timer -= Time.deltaTime;
            if (timer > 0f) return;

            switch (mode)
            {
                case Mode.Idle: Play(Next(idleStates, "Idle")); break;
                case Mode.Gesturing: Play(Next(gestureStates, "HappyGesture")); break;
                case Mode.Give: PlayIdle(); break;
            }
        }

        /// <summary>从一组动作里随机挑一个（尽量不连着同一个），并按片段长度设好计时器。</summary>
        string Next(string[] pool, string idleFallback)
        {
            if (pool == null || pool.Length == 0) return idleFallback;

            string pick;
            if (pool.Length == 1) pick = pool[0];
            else
            {
                int i = Random.Range(0, pool.Length);
                if (pool[i] == current) i = (i + 1) % pool.Length;
                pick = pool[i];
            }

            timer = LookupLength(pick, 3f) + Mathf.Max(0f, restGap);
            return pick;
        }

        void Play(string stateName)
        {
            if (animator == null || string.IsNullOrEmpty(stateName)) return;

            if (current == stateName)
            {
                // 同一个动作重播：必须 Play(name, 0, 0) 才会真正回到第一帧
                animator.Play(stateName, 0, 0f);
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

        /// <summary>调试用：强制切到某个状态名。</summary>
        public void DebugPlay(string stateName)
        {
            mode = Mode.Gesturing;
            Play(stateName);
            timer = LookupLength(stateName, 3f);
        }
    }
}
