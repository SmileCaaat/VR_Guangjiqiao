using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 清朝剧情里的单个角色：待机循环 + 说话时在若干动作之间随机切换。
    /// 控制器里没有过渡连边，全靠 CrossFadeInFixedTime 切状态（和 ChaguanBossAnimator 同一套路）。
    /// </summary>
    [DisallowMultipleComponent]
    public class QcCharacterActor : MonoBehaviour
    {
        [Header("引用（留空自动找）")]
        [SerializeField] Animator animator;
        [SerializeField] AudioSource voice;

        [Header("状态名")]
        [SerializeField] string idleState = "Idle";
        [Tooltip("说话期间随机出现的动作状态")]
        [SerializeField] string[] speakStates = { "HandGesture", "HeadNod" };

        [Header("节奏")]
        [Tooltip("每个随机动作持续多久（秒）")]
        [SerializeField] Vector2 speakInterval = new Vector2(1.8f, 3.0f);
        [SerializeField] float fadeTime = 0.25f;

        string current;
        bool speaking;
        float timer;

        public AudioSource Voice => voice;
        public bool IsSpeaking => speaking;
        public string CurrentState => current;

        void Awake()
        {
            if (animator == null) animator = GetComponentInChildren<Animator>(true);
            if (voice == null) voice = GetComponent<AudioSource>();
            Sanitize();
        }

        void Start() => PlayIdle();

        void OnEnable() => PlayIdle();

        /// <summary>
        /// 演出角色不需要物理：清掉身上任何碰撞体（有人在 Prefab 里加了 CapsuleCollider / BoxCollider 的话，
        /// 两个角色贴在一起时物理会互相顶，表现出来就是「人站不稳、轻微抖动」），
        /// 同时把两个每帧开销最大的开关关小：Animator 离屏不更新、蒙皮不强制离屏更新。
        /// </summary>
        void Sanitize()
        {
            foreach (var c in GetComponentsInChildren<Collider>(true))
                if (c != null && c.enabled && !c.isTrigger) c.enabled = false;

            if (animator != null && animator.cullingMode == AnimatorCullingMode.AlwaysAnimate)
                animator.cullingMode = AnimatorCullingMode.CullUpdateTransforms;

            foreach (var s in GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (s != null && s.updateWhenOffscreen) s.updateWhenOffscreen = false;
        }

        /// <summary>回到待机循环。</summary>
        public void PlayIdle()
        {
            speaking = false;
            Play(idleState);
        }

        /// <summary>开始「边说边比划」。</summary>
        public void StartSpeaking()
        {
            if (speakStates == null || speakStates.Length == 0) { PlayIdle(); return; }
            speaking = true;
            timer = 0f;
            Play(RandomState());
        }

        void Update()
        {
            if (!speaking || animator == null) return;
            timer -= Time.deltaTime;
            if (timer <= 0f) Play(RandomState());
        }

        string RandomState()
        {
            float min = Mathf.Max(0.6f, speakInterval.x);
            float max = Mathf.Max(min, speakInterval.y);
            timer = Random.Range(min, max);

            if (speakStates.Length == 1) return speakStates[0];

            int i = Random.Range(0, speakStates.Length);
            // 别连着同一个
            if (speakStates[i] == current) i = (i + 1) % speakStates.Length;
            return speakStates[i];
        }

        void Play(string stateName)
        {
            if (animator == null || string.IsNullOrEmpty(stateName)) return;
            if (current == stateName)
            {
                // 同一个状态不要每换一次就 Play(0) 重来一遍 —— 那会让手突然弹回起始姿势，看起来像抽一下。
                // 说话时随机到同一个动作，续着播就行。
                return;
            }

            bool had = !string.IsNullOrEmpty(current);
            current = stateName;

            if (had && fadeTime > 0f) animator.CrossFadeInFixedTime(stateName, fadeTime, 0);
            else animator.Play(stateName, 0, 0f);
        }
    }
}
