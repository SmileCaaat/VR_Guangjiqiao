using System.Collections;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 会说话的居民：语音由外部（<see cref="TalkingConversation"/>）按顺序投喂，
    /// 说话期间从 <see cref="talkStates"/> 里随机挑一个动作，说完退回 Idle；
    /// 空闲时也会隔一段时间随机播一个小动作，让人看着不像木头。
    ///
    /// 注意：动作状态名必须与 AnimatorController 里的状态一一对应，
    /// 本工程里状态名和 clip 名同名（Idle / Talking1 / Talking2 / Secret / HeadGesture / Nod）。
    /// </summary>
    [DisallowMultipleComponent]
    public class TalkingNpc : MonoBehaviour
    {
        [Header("引用")]
        [Tooltip("留空时自动取子物体上的 Animator")]
        [SerializeField] Animator animator;
        [Tooltip("留空时自动取本物体或子物体上的 AudioSource")]
        [SerializeField] AudioSource voice;

        [Header("动画状态")]
        [Tooltip("平时待机的状态名")]
        [SerializeField] string idleState = "Idle";
        [Tooltip("说话时随机播放的状态名（不含 Idle）")]
        [SerializeField] string[] talkStates = new string[0];
        [Tooltip("切到说话动作的过渡时长")]
        [SerializeField] float talkFadeIn = 0.25f;
        [Tooltip("说完切回待机的过渡时长")]
        [SerializeField] float talkFadeOut = 0.4f;

        [Header("空闲小动作")]
        [Tooltip("没人说话时是否自己随机做动作")]
        [SerializeField] bool ambient = true;
        [Tooltip("两次空闲小动作之间的随机间隔（秒）")]
        [SerializeField] Vector2 ambientInterval = new Vector2(6f, 13f);
        [Tooltip("小动作播完后多站一会儿再回待机")]
        [SerializeField] float ambientHold = 0.3f;

        [Header("语音")]
        [Tooltip("语音放完后再站这么久才切回待机")]
        [SerializeField] float tailHold = 0.35f;

        Coroutine speakRoutine;
        Coroutine ambientRoutine;
        int lastTalkIndex = -1;

        public bool IsSpeaking { get; private set; }
        public Animator Animator => animator;

        void Reset()
        {
            animator = GetComponentInChildren<Animator>();
            voice = GetComponent<AudioSource>();
        }

        void Awake()
        {
            if (animator == null) animator = GetComponentInChildren<Animator>();
            if (voice == null) voice = GetComponent<AudioSource>();
            if (voice == null) voice = GetComponentInChildren<AudioSource>();
        }

        // 放在 Start 而不是 OnEnable：Animator 在 Awake 之后才完成绑定，
        // 太早 Play 可能被忽略，模型会停在绑定姿势（A 字手）。
        void Start()
        {
            Play(idleState, 0f);
            if (ambient && talkStates != null && talkStates.Length > 0)
                ambientRoutine = StartCoroutine(AmbientRoutine());
        }

        void OnDisable()
        {
            StopAllCoroutines();
            speakRoutine = null;
            ambientRoutine = null;
            IsSpeaking = false;
        }

        /// <summary>说一句话：播语音，同时随机切一个说话动作，结束后回待机。</summary>
        public void Speak(AudioClip clip)
        {
            if (clip == null) return;
            if (speakRoutine != null) StopCoroutine(speakRoutine);
            speakRoutine = StartCoroutine(SpeakRoutine(clip));
        }

        /// <summary>立刻闭嘴回待机（流程打断时用）。</summary>
        public void ShutUp()
        {
            if (speakRoutine != null) { StopCoroutine(speakRoutine); speakRoutine = null; }
            if (voice != null && voice.isPlaying) voice.Stop();
            IsSpeaking = false;
            Play(idleState, talkFadeOut);
        }

        IEnumerator SpeakRoutine(AudioClip clip)
        {
            IsSpeaking = true;

            // 空闲小动作正在播的话让位给正式说话
            if (ambientRoutine != null) { StopCoroutine(ambientRoutine); ambientRoutine = null; }

            Play(PickTalkState(), talkFadeIn);

            if (voice != null)
            {
                voice.clip = clip;
                voice.loop = false;
                voice.Play();
            }

            // 以片段时长为准（编辑器无声卡时 isPlaying 会立刻变 false）
            float wait = clip.length + tailHold;
            yield return new WaitForSeconds(wait);

            if (voice != null && voice.isPlaying) voice.Stop();

            Play(idleState, talkFadeOut);
            IsSpeaking = false;
            speakRoutine = null;

            if (ambient && talkStates != null && talkStates.Length > 0)
                ambientRoutine = StartCoroutine(AmbientRoutine());
        }

        IEnumerator AmbientRoutine()
        {
            while (true)
            {
                float wait = Random.Range(ambientInterval.x, ambientInterval.y);
                yield return new WaitForSeconds(wait);

                if (IsSpeaking) continue;

                string state = PickTalkState();
                Play(state, talkFadeIn);
                yield return new WaitForSeconds(StateLength(state) + ambientHold);

                if (IsSpeaking) continue;   // 这期间被打断就别切待机了
                Play(idleState, talkFadeOut);
            }
        }

        string PickTalkState()
        {
            if (talkStates == null || talkStates.Length == 0) return idleState;
            if (talkStates.Length == 1) return talkStates[0];

            int idx = Random.Range(0, talkStates.Length);
            if (idx == lastTalkIndex) idx = (idx + 1) % talkStates.Length;
            lastTalkIndex = idx;
            return talkStates[idx];
        }

        void Play(string stateName, float fade)
        {
            if (animator == null || string.IsNullOrEmpty(stateName)) return;
            if (!animator.isActiveAndEnabled) return;

            if (fade <= 0.001f) animator.Play(stateName, 0, 0f);
            else animator.CrossFadeInFixedTime(stateName, fade, 0, 0f);
        }

        /// <summary>按状态名找 clip 时长（状态名与 clip 同名）。</summary>
        float StateLength(string stateName)
        {
            if (animator == null || animator.runtimeAnimatorController == null) return 2f;
            var clips = animator.runtimeAnimatorController.animationClips;
            for (int i = 0; i < clips.Length; i++)
                if (clips[i] != null && clips[i].name == stateName) return clips[i].length;
            return 2f;
        }
    }
}
