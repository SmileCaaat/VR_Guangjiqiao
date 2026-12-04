using UnityEngine;
using UnityEngine.Events;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 区域语音触发器：玩家头部进入/离开指定 BoxCollider 时播放语音并推字幕。
    ///
    /// 用逐帧包含判定而不是物理触发事件，原因有两个：
    /// 1. XR Origin 用的是 CharacterController，不保证生成稳定的 Trigger 回调；
    /// 2. 传送（Teleport）直接改变位置，不会触发 OnTriggerEnter。
    /// 逐帧判定对两者都成立，且不需要把判定体积设成 Trigger 去干扰现有碰撞。
    /// </summary>
    [DisallowMultipleComponent]
    public class VoiceZoneTrigger : MonoBehaviour
    {
        [Header("判定")]
        [SerializeField] BoxCollider zone;
        [Tooltip("用于判定的头部 Transform，留空则用 Camera.main")]
        [SerializeField] Transform head;
        [Tooltip("离开判定向外扩张的余量，避免站在边缘时反复进出")]
        [SerializeField] float exitMargin = 0.25f;
        [Tooltip("进入后不足该时长就离开，则不播放退出语音（避免快速路过时语音打架）")]
        [SerializeField] float minDwellForExitVoice = 0.6f;
        [Tooltip("场景加载时玩家已经在区域内，是否立即播放进入语音")]
        [SerializeField] bool playIfStartingInside = true;

        [Header("语音")]
        [SerializeField] AudioSource voice;
        [SerializeField] AudioClip enterClip;
        [SerializeField] AudioClip exitClip;

        [Header("字幕")]
        [SerializeField] SubtitlePlayer subtitle;
        [SerializeField] SubtitleLine[] enterLines;
        [SerializeField] SubtitleLine[] exitLines;

        [Header("事件")]
        public UnityEvent onEnter;
        public UnityEvent onExit;

        bool inside;
        float enteredAt = -1f;
        bool initialised;

        public bool IsPlayerInside => inside;

        void Reset()
        {
            zone = GetComponent<BoxCollider>();
            var cam = Camera.main;
            if (cam != null) head = cam.transform;
            voice = GetComponent<AudioSource>();
        }

        void Start()
        {
            if (head == null && Camera.main != null) head = Camera.main.transform;
            if (zone == null) zone = GetComponent<BoxCollider>();
            if (zone == null || head == null)
            {
                Debug.LogError("[VoiceZoneTrigger] 缺少 zone 或 head 引用，已禁用。", this);
                enabled = false;
                return;
            }

            inside = Contains(head.position, 0f);
            initialised = true;
            if (inside && playIfStartingInside) Enter(0f);
        }

        void Update()
        {
            if (!initialised) return;
            bool now = Contains(head.position, inside ? exitMargin : 0f);
            if (now && !inside) Enter(0f);
            else if (!now && inside) Exit();
        }

        /// <summary>点在判定盒内（margin 为向外扩张量，单位米，世界空间）。</summary>
        public bool Contains(Vector3 worldPos, float margin)
        {
            Vector3 local = zone.transform.InverseTransformPoint(worldPos);
            Vector3 half = zone.size * 0.5f + Vector3.one * margin;
            Vector3 d = local - zone.center;
            return Mathf.Abs(d.x) <= half.x && Mathf.Abs(d.y) <= half.y && Mathf.Abs(d.z) <= half.z;
        }

        void Enter(float seek)
        {
            inside = true;
            enteredAt = Time.time;

            if (voice != null && enterClip != null)
            {
                voice.Stop();
                voice.clip = enterClip;
                voice.time = 0f;
                voice.Play();
            }
            if (subtitle != null) subtitle.Play(enterLines, voice);
            onEnter?.Invoke();
        }

        void Exit()
        {
            inside = false;
            float dwell = enteredAt < 0f ? 999f : Time.time - enteredAt;

            if (subtitle != null) subtitle.Stop();
            if (voice != null) voice.Stop();

            if (dwell >= minDwellForExitVoice && voice != null && exitClip != null)
            {
                voice.clip = exitClip;
                voice.time = 0f;
                voice.Play();
                if (subtitle != null) subtitle.Play(exitLines, voice);
            }
            onExit?.Invoke();
        }

        // ---- 调试 / 其它系统调用 ----
        [ContextMenu("Debug Enter")]
        void DebugEnter() => Enter(0f);

        [ContextMenu("Debug Exit")]
        void DebugExit() => Exit();
    }
}
