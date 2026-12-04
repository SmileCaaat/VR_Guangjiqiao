using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 茶馆老板的动作状态机，由 <see cref="ChaguanFlow"/> 推动：
    ///
    ///   Idle      → 呼吸待机（默认，循环）
    ///   Opening   → 点「递酒」那一下做的动作，播完一遍就停在那儿（不循环）
    ///   Speaking  → 说话期间在 Wave / Nod 之间**随机**切换，每隔 2~4 秒换一个
    ///
    /// 控制器 `AC_ChaguanBoss` 里没有过渡连边，全靠这里 `CrossFadeInFixedTime(状态名)`。
    /// 注意：刚 `Awake` 完的 Animator 还没绑定控制器，`OnEnable` 里 Play 可能被忽略（停在 A 姿势），
    /// 所以第一次 Play 放在 `Start`。
    /// </summary>
    [DisallowMultipleComponent]
    public class ChaguanBossAnimator : MonoBehaviour
    {
        [Header("引用")]
        [Tooltip("留空则自动找子物体上的 Animator")]
        [SerializeField] Animator animator;

        [Header("State 名称")]
        [SerializeField] string idleState = "Idle";
        [SerializeField] string openingState = "Opening";
        [Tooltip("说话期间随机出现的动作")]
        [SerializeField] string[] speakStates = { "Wave", "Nod" };

        [Header("节奏")]
        [Tooltip("说话期间每个随机动作持续多久（秒）：x 最短，y 最长")]
        [SerializeField] Vector2 speakInterval = new Vector2(2.4f, 4.4f);
        [Tooltip("动作之间淡入淡出时长（秒）")]
        [SerializeField] float fadeTime = 0.25f;

        enum Mode { Idle, Opening, Speaking }

        Mode mode = Mode.Idle;
        string current;
        float timer;

        /// <summary>Opening 动作一遍有多长（秒），给流程脚本决定什么时候开口。</summary>
        public float OpeningSeconds { get; private set; } = 2.8f;

        /// <summary>当前模式名（调试用）</summary>
        public string ModeName => mode.ToString();

        void Awake()
        {
            if (animator == null) animator = GetComponentInChildren<Animator>(true);
            OpeningSeconds = LookupLength(openingState, 2.8f);
        }

        void Start() => PlayIdle();

        void OnEnable() { if (current != null) Play(idleState); }

        /// <summary>待机呼吸。</summary>
        public void PlayIdle()
        {
            mode = Mode.Idle;
            Play(idleState);
        }

        /// <summary>做一遍 Opening 动作。</summary>
        public void PlayOpening()
        {
            mode = Mode.Opening;
            Play(openingState);
        }

        /// <summary>开始「边说边比划」：随机在 speakStates 之间切。</summary>
        public void StartSpeaking()
        {
            mode = Mode.Speaking;
            timer = 0f;
            Play(RandomSpeak());
        }

        void Update()
        {
            if (mode != Mode.Speaking || animator == null) return;

            timer -= Time.deltaTime;
            if (timer <= 0f) Play(RandomSpeak());
        }

        string RandomSpeak()
        {
            if (speakStates == null || speakStates.Length == 0) return idleState;

            float min = Mathf.Max(0.5f, speakInterval.x);
            float max = Mathf.Max(min, speakInterval.y);
            timer = Random.Range(min, max);

            if (speakStates.Length == 1) return speakStates[0];

            // 别连着同一个（两三个动作时观感差别很大）
            int i = Random.Range(0, speakStates.Length);
            if (speakStates[i] == current) i = (i + 1) % speakStates.Length;
            return speakStates[i];
        }

        void Play(string stateName)
        {
            if (animator == null || string.IsNullOrEmpty(stateName)) return;
            if (current == stateName)
            {
                // Speaking 里可能会再次抽到同一个状态；既然要重新计时，就从头播
                if (mode == Mode.Speaking) animator.Play(stateName, 0, 0f);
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
