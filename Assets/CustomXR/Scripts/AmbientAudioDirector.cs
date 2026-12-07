using UnityEngine;

namespace CustomXR
{
    /// <summary>
    /// 场景环境音总控（挂在场景里一个空物体上即可，不需要手动摆 AudioSource）。
    ///
    /// 负责三件事：
    /// 1. 背景音（河水 + 商贩）循环播放，全局 2D，音量统一乘 <see cref="ambientVolumeScale"/>
    ///    —— 默认 0.7，即「在原始音量基础上减弱 30%」；
    /// 2. 走路声：根据玩家头盔的水平移动速度自动播放 / 暂停，静止时走 Pause（不是 Stop），
    ///    下次迈步从断点继续，不会每次从头开始；
    /// 3. 忽略瞬移造成的单帧大位移，避免瞬移瞬间「砰」一声脚步声。
    ///
    /// 注：全程 spatialBlend = 0（2D）。背景音不随距离衰减，走路声贴着听者，
    /// 省掉 3D 衰减和混响的计算，移动端更省。
    /// </summary>
    [DisallowMultipleComponent]
    public class AmbientAudioDirector : MonoBehaviour
    {
        [Header("背景音（循环播放）")]
        [SerializeField] private AudioClip riverClip;
        [SerializeField] private AudioClip vendorClip;

        [Tooltip("背景音总音量系数。0.7 = 在素材原始音量上减弱 30%。")]
        [Range(0f, 1f)]
        [SerializeField] private float ambientVolumeScale = 0.7f;

        [Tooltip("单条背景音的相对音量（再乘以上面的总系数）")]
        [Range(0f, 1f)]
        [SerializeField] private float riverVolume = 1f;

        [Range(0f, 1f)]
        [SerializeField] private float vendorVolume = 1f;

        [Tooltip("进场淡入时长（秒），避免开门就是满音量。")]
        [SerializeField] private float ambientFadeIn = 1.5f;

        [Header("走路声（随移动播放 / 暂停）")]
        [SerializeField] private AudioClip footstepClip;

        [Range(0f, 1f)]
        [SerializeField] private float footstepVolume = 0.85f;

        [Tooltip("判定为「在走」的水平速度阈值（米/秒）。低于它算静止。头显轻微晃动不会触发。")]
        [SerializeField] private float moveSpeedThreshold = 0.12f;

        [Tooltip("停下后延迟多久才暂停（秒）。留一点容差，避免步伐节奏里脚离地的瞬间被切断。")]
        [SerializeField] private float stopDelay = 0.18f;

        [Tooltip("起步淡入时长（秒）")]
        [SerializeField] private float footstepFadeIn = 0.08f;

        [Tooltip("停止淡出时长（秒），淡完再 Pause")]
        [SerializeField] private float footstepFadeOut = 0.18f;

        [Tooltip("单帧水平位移超过这个值就当作瞬移，不计入速度（米）。")]
        [SerializeField] private float teleportSkipDistance = 0.5f;

        [Tooltip("每次迈步的随机音高抖动，避免 8 秒循环听起来太机械。0 = 关闭。")]
        [Range(0f, 0.2f)]
        [SerializeField] private float pitchJitter = 0.04f;

        [Header("引用（留空自动取 Camera.main）")]
        [SerializeField] private Transform head;

        private AudioSource riverSource;
        private AudioSource vendorSource;
        private AudioSource footstepSource;

        private float ambientLevel;          // 0~1 淡入进度
        private bool ambientStarted;

        private bool hasPrevPos;
        private Vector3 prevPos;
        private float smoothedSpeed;         // 平滑后的水平速度（米/秒）
        private float stopTimer;
        private bool footstepRunning;        // 逻辑上的「正在走」
        private float footstepLevel;         // 当前走路声音量（0~footstepVolume）

        private void Awake()
        {
            ResolveHead();

            riverSource = CreateSource("Ambient_River", riverClip, true, riverVolume);
            vendorSource = CreateSource("Ambient_Vendor", vendorClip, true, vendorVolume);
            footstepSource = CreateSource("Footstep", footstepClip, true, footstepVolume);

            if (footstepSource != null)
            {
                footstepSource.volume = 0f;   // 等真正迈步再淡入
            }

            if (riverSource != null) riverSource.volume = 0f;
            if (vendorSource != null) vendorSource.volume = 0f;
        }

        private void ResolveHead()
        {
            if (head != null) return;
            var cam = Camera.main;
            if (cam != null) head = cam.transform;
        }

        private AudioSource CreateSource(string sourceName, AudioClip clip, bool loop, float volume)
        {
            if (clip == null) return null;

            var go = new GameObject(sourceName);
            go.transform.SetParent(transform, false);

            var src = go.AddComponent<AudioSource>();
            src.clip = clip;
            src.loop = loop;
            src.playOnAwake = false;
            src.spatialBlend = 0f;          // 2D，不做距离衰减
            src.volume = volume;
            src.dopplerLevel = 0f;
            return src;
        }

        private void Start()
        {
            // 背景音立刻起播，音量从 0 淡入
            StartAmbient(riverSource);
            StartAmbient(vendorSource);
            ambientStarted = true;

            if (head != null)
            {
                prevPos = head.position;
                hasPrevPos = true;
            }
        }

        private void StartAmbient(AudioSource src)
        {
            if (src == null || src.clip == null) return;
            src.volume = 0f;
            src.Play();
        }

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;
            if (dt <= 0f) return;

            UpdateAmbientFade(dt);
            UpdateFootsteps(dt);
        }

        private void UpdateAmbientFade(float dt)
        {
            if (!ambientStarted) return;

            float step = ambientFadeIn > 0.001f ? dt / ambientFadeIn : 1f;
            ambientLevel = Mathf.MoveTowards(ambientLevel, 1f, step);

            if (riverSource != null)
                riverSource.volume = riverVolume * ambientVolumeScale * ambientLevel;

            if (vendorSource != null)
                vendorSource.volume = vendorVolume * ambientVolumeScale * ambientLevel;
        }

        private void UpdateFootsteps(float dt)
        {
            if (footstepSource == null || footstepSource.clip == null) return;

            if (head == null)
            {
                ResolveHead();
                if (head == null) return;
            }

            // ---- 1. 估速度：用头盔世界坐标的水平位移，瞬移跳变直接丢弃 ----
            Vector3 pos = head.position;
            if (!hasPrevPos)
            {
                prevPos = pos;
                hasPrevPos = true;
                return;
            }

            Vector3 delta = pos - prevPos;
            prevPos = pos;
            delta.y = 0f;

            float dist = delta.magnitude;
            float instantSpeed;

            if (dist > teleportSkipDistance)
            {
                // 瞬移 / 大幅位移：不计速度，也不让平滑值残留
                instantSpeed = 0f;
                smoothedSpeed = 0f;
            }
            else
            {
                instantSpeed = dist / dt;
                // 指数平滑，抑制 VR 头部微颤造成的速度尖峰
                float k = 1f - Mathf.Exp(-14f * dt);
                smoothedSpeed = Mathf.Lerp(smoothedSpeed, instantSpeed, k);
            }

            bool moving = smoothedSpeed > moveSpeedThreshold;

            // ---- 2. 状态机：起步 UnPause / 停稳 Pause ----
            if (moving)
            {
                stopTimer = 0f;
                if (!footstepRunning)
                {
                    footstepRunning = true;
                    if (pitchJitter > 0f)
                        footstepSource.pitch = 1f + Random.Range(-pitchJitter, pitchJitter);

                    // 从未播过（或已被 Stop）时 Play，否则从暂停点继续
                    if (!footstepSource.isPlaying && footstepSource.time <= 0f)
                        footstepSource.Play();
                    else
                        footstepSource.UnPause();
                }
            }
            else if (footstepRunning)
            {
                stopTimer += dt;
                if (stopTimer >= stopDelay)
                {
                    footstepRunning = false;
                    // 淡出由下面的音量插值完成，这里只标记
                }
            }

            // ---- 3. 音量淡入淡出；彻底淡完才真正 Pause ----
            float target = footstepRunning ? footstepVolume : 0f;
            float fadeTime = footstepRunning ? footstepFadeIn : footstepFadeOut;
            float volStep = fadeTime > 0.001f ? (footstepVolume / fadeTime) * dt : footstepVolume;

            footstepLevel = Mathf.MoveTowards(footstepLevel, target, volStep);
            footstepSource.volume = footstepLevel;

            if (!footstepRunning && footstepLevel <= 0.0005f && footstepSource.isPlaying)
            {
                footstepSource.Pause();     // 用 Pause 不是 Stop：保留播放进度
            }
        }

        /// <summary>背景音是否已经在播（给外部脚本查询，比如开场 CG 想静音时可以调）。</summary>
        public bool AmbientPlaying =>
            (riverSource != null && riverSource.isPlaying) ||
            (vendorSource != null && vendorSource.isPlaying);

        /// <summary>运行时调背景音总音量（0~1），不用重启场景。</summary>
        public void SetAmbientVolumeScale(float scale)
        {
            ambientVolumeScale = Mathf.Clamp01(scale);
        }

        /// <summary>运行时调走路音量（0~1）。</summary>
        public void SetFootstepVolume(float volume)
        {
            footstepVolume = Mathf.Clamp01(volume);
        }

        private void OnDestroy()
        {
            // 场景重载时把动态创建的源清掉，避免编辑器里留在场景里
            if (riverSource != null) Destroy(riverSource.gameObject);
            if (vendorSource != null) Destroy(vendorSource.gameObject);
            if (footstepSource != null) Destroy(footstepSource.gameObject);
        }
    }
}
