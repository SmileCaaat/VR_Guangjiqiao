using System.Collections;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 桥板铺满后的收尾播报：等 <see cref="PlankGhostRegistry"/> 判定全部到位，
    /// 从船夫（chuanfu）的音源播一句感谢，同时把空气墙撤掉，让玩家真正能走过浮桥。
    ///
    /// 与 <see cref="PuqiaoAirWall"/> 的分工：
    /// 空气墙自己也会在铺满时撤墙（openWhenBridgeReady），这里再调一次是无害的幂等操作，
    /// 主要是把「铺满」当成一个事件点，方便以后挂镜头、特效等其他收尾反馈。
    /// </summary>
    [DisallowMultipleComponent]
    public class PuqiaoBridgeCompleteVoice : MonoBehaviour
    {
        [Header("铺满判定")]
        [Tooltip("桥板提示集合，留空自动查找")]
        [SerializeField] PlankGhostRegistry registry;

        [Header("语音 / 字幕")]
        [Tooltip("播放音源（挂在 chuanfu 胶囊体上）")]
        [SerializeField] AudioSource voice;
        [SerializeField] AudioClip clip;
        [Tooltip("留空自动找场景里的字幕播放器")]
        [SerializeField] SubtitlePlayer subtitle;
        [Tooltip("要配字幕就填，留空只出声音不出字幕")]
        [TextArea(1, 3)]
        [SerializeField] string subtitleText = "";

        [Header("联动")]
        [Tooltip("铺满后一起撤掉的空气墙，留空自动查找")]
        [SerializeField] PuqiaoAirWall airWall;
        [Tooltip("开场流程，用它的 BusyUntil 判断船夫是不是还在说话")]
        [SerializeField] PuqiaoIntroFlow intro;
        [Tooltip("最后一块板落位到开口播报之间的间隔（秒），留一点余韵")]
        [SerializeField] float delay = 0.5f;
        [Tooltip("多谢一句只播一次")]
        [SerializeField] bool playOnce = true;

        bool played;
        Coroutine routine;

        void Awake()
        {
            if (registry == null) registry = FindFirstObjectByType<PlankGhostRegistry>(FindObjectsInactive.Include);
            if (subtitle == null) subtitle = FindFirstObjectByType<SubtitlePlayer>(FindObjectsInactive.Include);
            if (airWall == null) airWall = FindFirstObjectByType<PuqiaoAirWall>(FindObjectsInactive.Include);
            if (intro == null) intro = FindFirstObjectByType<PuqiaoIntroFlow>(FindObjectsInactive.Include);

            if (voice == null)
            {
                var cf = GameObject.Find("InteractEvents/Interact_Puqiao/chuanfu");
                if (cf != null) voice = cf.GetComponent<AudioSource>();
            }
        }

        void OnEnable()
        {
            if (registry != null) registry.AllPlacedReached += HandleAllPlaced;
        }

        void OnDisable()
        {
            if (registry != null) registry.AllPlacedReached -= HandleAllPlaced;
            if (routine != null) { StopCoroutine(routine); routine = null; }
        }

        void HandleAllPlaced()
        {
            if (playOnce && played) return;
            played = true;

            if (routine != null) StopCoroutine(routine);
            routine = StartCoroutine(PlayAfterDelay());
        }

        IEnumerator PlayAfterDelay()
        {
            if (delay > 0f) yield return new WaitForSeconds(delay);

            // 先撤墙：语音还在念的时候玩家就能上桥
            if (airWall != null) airWall.Open();

            // 船夫可能还在念最后一句（CF_12「再搭上一块便成了」），等他说完再道谢，
            // 否则共用同一个音源，一 Stop 就把那句话掐掉了。
            // 用 IntroFlow 记的"这句说到几点"来等，不依赖 isPlaying（编辑器没声卡时它会立刻变 false）。
            float guard = 0f;
            while (guard < 20f && ((intro != null && Time.time < intro.BusyUntil) || (voice != null && voice.isPlaying)))
            {
                guard += Time.deltaTime;
                yield return null;
            }

            Play();

            routine = null;
        }

        /// <summary>播一次收尾语音（含可选字幕）。</summary>
        public void Play()
        {
            if (voice == null) return;

            AudioClip c = clip != null ? clip : voice.clip;
            if (c == null) return;

            voice.Stop();
            voice.clip = c;
            voice.time = 0f;
            voice.Play();

            if (subtitle != null && !string.IsNullOrEmpty(subtitleText))
                subtitle.Play(new[] { new SubtitleLine { start = 0f, end = 0f, text = subtitleText } }, voice);

            Debug.Log("[Puqiao] 铺板完成，播放收尾语音", this);
        }

        [ContextMenu("Debug 播一次")]
        void DebugPlay() => Play();
    }
}
