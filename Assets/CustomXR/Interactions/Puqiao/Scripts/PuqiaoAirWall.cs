using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 浮桥铺板前的「空气墙」提示。
    ///
    /// 桥板还没铺稳时，这堵墙要挡住玩家；玩家一靠近/贴上墙面，就从 chuanfu 胶囊体上
    /// 播一句劝阻语音并出字幕（「莫急莫急！桥板还没铺稳，踏上去可要落水咯！」）。
    ///
    /// 判定不用 Trigger：挡人的墙体必须是实心碰撞体（isTrigger = false），
    /// 而 CharacterController 撞静态碰撞体不会走 OnCollisionEnter / OnTriggerEnter。
    /// 所以这里每帧比较「墙的世界包围盒（外扩一点提前量）」和「玩家 CharacterController 的包围盒」，
    /// 相交即视为贴近，既能贴墙时立刻响，也不会漏掉贴边走的情况。
    ///
    /// 桥板全部铺到位（<see cref="PlankGhostRegistry.MissingCount"/> 归零）后墙自动撤掉，
    /// 玩家可以直接走过浮桥。
    /// </summary>
    [DisallowMultipleComponent]
    public class PuqiaoAirWall : MonoBehaviour
    {
        [Header("阻挡体")]
        [Tooltip("挡人的碰撞体，留空取本物体上的 Collider")]
        [SerializeField] Collider wall;
        [Tooltip("玩家碰撞体（XR Origin 上的 CharacterController），留空自动查找")]
        [SerializeField] CharacterController player;

        [Header("提示语音 / 字幕")]
        [Tooltip("播放语音的音源（挂在 chuanfu 胶囊体上）")]
        [SerializeField] AudioSource voice;
        [SerializeField] AudioClip clip;
        [Tooltip("留空自动找场景里的字幕播放器")]
        [SerializeField] SubtitlePlayer subtitle;
        [TextArea(1, 3)]
        [SerializeField] string subtitleText = "莫急莫急！桥板还没铺稳，踏上去可要落水咯！";

        [Header("判定")]
        [Tooltip("玩家离墙面还有这么远就开始提示（米）。CharacterController 半径 0.15，给 0.3~0.5 比较跟手")]
        [SerializeField] float padding = 0.35f;
        [Tooltip("本次语音播完后再等这么久才允许下一次提示（秒）")]
        [SerializeField] float cooldown = 1.5f;
        [Tooltip("钩上：必须离开墙面再靠近才会重播（防止贴着墙走一直重复）")]
        [SerializeField] bool requireExit = true;

        [Header("联动")]
        [Tooltip("桥板铺满判定的入口，留空自动查找")]
        [SerializeField] PlankGhostRegistry registry;
        [Tooltip("桥板全部铺好后自动撤掉空气墙")]
        [SerializeField] bool openWhenBridgeReady = true;
        [Tooltip("找不到铺满判定（提示体为 0 个）时兜底放行，别把玩家永久挡在桥头。默认开，但会先等过宽限期")]
        [SerializeField] bool failOpenWhenNoRegistry = true;
        [Tooltip("兜底的宽限期（秒）：开局这几秒内提示体还没收集完属于正常，不能据此撤墙")]
        [SerializeField] float noRegistryGrace = 12f;
        [Tooltip("撤墙时把这个物体整块关掉（一般不勾：脚本还要留着播提示语音的引用）")]
        [SerializeField] bool disableObjectOnOpen = false;

        bool near;
        bool opened;
        bool warnedNoRegistry;
        bool suppressed;
        float nextAllowedTime;
        float playerSearchTimer;

        /// <summary>玩家此刻是否贴/靠近墙面（调试用）</summary>
        public bool IsNear => near;

        /// <summary>语音 + 字幕的提示是否正在播放</summary>
        public bool IsWarming => voice != null && voice.isPlaying;

        void Awake()
        {
            if (wall == null) wall = GetComponent<Collider>();
            if (registry == null) registry = FindFirstObjectByType<PlankGhostRegistry>(FindObjectsInactive.Include);
            if (subtitle == null) subtitle = FindFirstObjectByType<SubtitlePlayer>(FindObjectsInactive.Include);
            if (player == null) player = FindFirstObjectByType<CharacterController>(FindObjectsInactive.Include);

            if (voice == null)
            {
                // 音源指定在 chuanfu 上，没绑定时别乱拿别人的，只提示一次
                var cf = GameObject.Find("InteractEvents/Interact_Puqiao/chuanfu");
                if (cf != null) voice = cf.GetComponent<AudioSource>();
            }
        }

        void Start()
        {
            if (voice != null && clip != null && voice.clip == null) voice.clip = clip;
            // 面板一开局就铺满（调试存档）才撤；正常情况下桥板还散在两岸，这里不会成立
            if (openWhenBridgeReady && BridgeReady()) Open();
        }

        /// <summary>铺满判定链是否可用（提示体被整个容器藏起来时这里会是 0 个）。</summary>
        bool Usable()
        {
            if (registry == null) return false;
            var arr = registry.Ghosts;
            return arr != null && arr.Length > 0;
        }

        void WarnOnceNoRegistry()
        {
            if (warnedNoRegistry) return;
            warnedNoRegistry = true;
            Debug.LogWarning("[Puqiao] 找不到桥板落位提示（PlankGhostRegistry / PlankGhost），"
                             + "无法判定是否铺满，空气墙直接放行以免把玩家挡死在桥头。", this);        }

        void Update()
        {
            if (opened) return;

            // 铺满判定链整个不可用时兜底放行（否则玩家永远铺不完、永远撤不掉）。
            // 但要过宽限期：开局那几秒提示体可能还没收集完，不能当成"没有判定"。
            if (failOpenWhenNoRegistry && !Usable() && Time.time > noRegistryGrace)
            {
                WarnOnceNoRegistry();
                Open();
                return;
            }

            // 桥板铺满 → 撤墙，玩家可以上桥
            if (openWhenBridgeReady && BridgeReady())
            {
                Open();
                return;
            }

            // 开场流程（船夫喊话）期间由对方接管语音，这里只保持墙体的物理阻挡
            if (suppressed)
            {
                near = false;
                return;
            }

            if (player == null || !player.enabled)
            {
                playerSearchTimer -= Time.deltaTime;
                if (playerSearchTimer <= 0f)
                {
                    playerSearchTimer = 1f;
                    player = FindFirstObjectByType<CharacterController>(FindObjectsInactive.Include);
                }
            }

            bool nowNear = PlayerNearWall();

            // requireExit：从「够不着」变成「够得着」才响一次；关掉则贴着墙也会按冷却周期重播
            if (nowNear && CanWarn() && (!requireExit || !near))
                Warn();

            near = nowNear;
        }

        /// <summary>玩家包围盒是否够到（外扩后的）墙面。</summary>
        bool PlayerNearWall()
        {
            if (wall == null || !wall.enabled) return false;

            Bounds b = wall.bounds;
            b.Expand(padding * 2f);
            return b.Intersects(PlayerBounds());
        }

        /// <summary>玩家碰撞体的世界包围盒；没有 CharacterController 时退回相机近似。</summary>
        Bounds PlayerBounds()
        {
            if (player != null && player.enabled && player.gameObject.activeInHierarchy)
                return player.bounds;

            var cam = Camera.main;
            if (cam == null) return new Bounds(Vector3.zero, Vector3.zero);

            Vector3 center = cam.transform.position - cam.transform.up * 0.85f;
            return new Bounds(center, new Vector3(0.7f, 1.7f, 0.7f));
        }

        bool CanWarn()
        {
            if (voice == null || (clip == null && voice.clip == null)) return false;
            if (voice.isPlaying) return false;
            return Time.time >= nextAllowedTime;
        }

        /// <summary>播一次劝阻语音 + 字幕。</summary>
        public void Warn()
        {
            if (voice == null) return;

            AudioClip c = clip != null ? clip : voice.clip;
            if (c != null) voice.clip = c;

            voice.Stop();
            voice.time = 0f;
            voice.Play();

            if (subtitle != null && !string.IsNullOrEmpty(subtitleText))
                subtitle.Play(new[] { new SubtitleLine { start = 0f, end = 0f, text = subtitleText } }, voice);

            float length = c != null ? c.length : 2f;
            nextAllowedTime = Time.time + length + cooldown;

            Debug.Log("[Puqiao] 空气墙提示已播放", this);
        }

        /// <summary>桥板是否已全部铺到位。</summary>
        bool BridgeReady()
        {
            if (registry == null) return false;
            if (registry.Ghosts == null || registry.Ghosts.Length == 0) return false;
            return registry.MissingCount == 0;
        }

        /// <summary>
        /// 临时压掉靠近提示（开场船夫喊话期间用）。墙体照旧挡人，只是不再自动出语音/字幕。
        /// </summary>
        public void SetSuppressed(bool on)
        {
            suppressed = on;
            if (on) near = false;
        }

        /// <summary>
        /// 撤掉空气墙（桥可通行）。
        ///
        /// 这里关的是**这一坨物体上所有碰撞体**，而不只是 Inspector 里那一个引用：
        /// 场景里 `Kongqiqiang` 身上只要还留着一个没关的 BoxCollider，玩家照样过不去，
        /// 表现就是「对话都播完了，人还卡在桥头」。
        /// </summary>
        public void Open()
        {
            if (opened) return;
            opened = true;
            near = false;

            int off = 0;
            foreach (var c in GetComponentsInChildren<Collider>(true))
            {
                if (c == null || c == wall) continue;   // wall 下面单独关，方便计数
                c.enabled = false;
                off++;
            }
            if (wall != null) { wall.enabled = false; off++; }

            // 引用指向别的物体上的碰撞体时也要关掉
            if (wall != null && wall.gameObject != gameObject) { wall.enabled = false; }

            if (disableObjectOnOpen) gameObject.SetActive(false);

            // 正在念的劝阻语音让它自然收尾：铺满后的感谢播报共用同一个音源，
            // 这里 Stop 会把刚开口的感谢语音一并掐掉。
            Debug.Log("[Puqiao] 空气墙已撤除（关掉 " + off + " 个碰撞体），浮桥方向可以通行了", this);
        }

        [ContextMenu("Debug 播一次提示")]
        void DebugWarn() => Warn();

        [ContextMenu("Debug 撤墙")]
        void DebugOpen() => Open();
    }
}
