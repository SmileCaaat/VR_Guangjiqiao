using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 对话期间的「空气墙」：运行时用 4 块不可见的 BoxCollider 围出一个方框，
    /// 把玩家圈在听得到对话的范围里，听完再整块销毁。
    ///
    /// 为什么是方框（而不是一堵墙）：两个居民只是站在路边聊天，玩家从任何方向都能绕走，
    /// 单面墙挡不住；围一圈才真的「必须听完」。
    ///
    /// 为什么自己造碰撞体、不摆场景物件：
    /// ① 墙的大小要按玩家**进来那一刻**的位置算（离得远就围大一点，别贴着人刷在脸上）；
    /// ② 墙体只在这一段对话里有意义，事后必须彻底消失，运行时造/销毁最干净，
    ///    也不会像禁用碰撞体那样留下一堆看不见但有物理的残骸。
    ///
    /// 注意：墙体是**静态碰撞体**（不带 Rigidbody、不是 Trigger），
    /// CharacterController 才能被它挡住；Trigger 对 CharacterController 不产生阻挡。
    /// </summary>
    [DisallowMultipleComponent]
    public class TalkingAirWall : MonoBehaviour
    {
        [Header("墙体尺寸")]
        [Tooltip("墙的厚度（米），够薄就行，太薄高速穿模才需要在意")]
        [SerializeField] float thickness = 0.4f;
        [Tooltip("方框比玩家当前位置再往外留这么多（米），避免墙刷在玩家身上把人卡住")]
        [SerializeField] float margin = 2f;
        [Tooltip("方框最小半径（米）。玩家刚踩进触发范围时可能离得很近，别围成一个小笼子")]
        [SerializeField] float minRadius = 6f;
        [Tooltip("墙体上下各多留的高度（米）：脚下 0.5 防止从缝隙钻、头顶 2.5 防止跳/站高")]
        [SerializeField] float belowFeet = 0.5f;
        [SerializeField] float aboveHead = 2.5f;

        [Tooltip("每帧检查玩家是否真的没跑出去（兜底：万一墙漏了，别把流程卡死）")]
        [SerializeField] bool safetyCheck = true;

        GameObject root;
        float radius;
        Vector3 center;

        /// <summary>墙是否还在（对话进行中）</summary>
        public bool IsClosed => root != null;

        /// <summary>当前方框半径（调试用）</summary>
        public float Radius => radius;

        /// <summary>
        /// 以 <paramref name="player"/> 现在的位置为准，在 <paramref name="pivot"/> 周围围一圈墙。
        /// </summary>
        public void CloseAround(Vector3 pivot, Transform player)
        {
            if (player == null) return;

            Bounds b = PlayerBounds(player);
            float d = HorizontalDistance(player.position, pivot);
            float r = Mathf.Max(minRadius, d + margin);

            Close(pivot, r, b.min.y - belowFeet, b.max.y + aboveHead);
        }

        /// <summary>照指定半径/高度围墙（一般走 <see cref="CloseAround"/>）。</summary>
        public void Close(Vector3 pivot, float r, float bottomY, float topY)
        {
            Open();     // 先拆掉旧的，避免重复围

            center = new Vector3(pivot.x, 0f, pivot.z);
            radius = Mathf.Max(1f, r);

            float h = Mathf.Max(1.5f, topY - bottomY);
            float cy = (bottomY + topY) * 0.5f;
            float t = Mathf.Max(0.05f, thickness);
            float span = radius * 2f + t;

            root = new GameObject("TalkingAirWall(Runtime)");
            root.transform.position = center;

            Make("N", new Vector3(0f, 0f, radius), new Vector3(span, h, t), cy);
            Make("S", new Vector3(0f, 0f, -radius), new Vector3(span, h, t), cy);
            Make("E", new Vector3(radius, 0f, 0f), new Vector3(t, h, span), cy);
            Make("W", new Vector3(-radius, 0f, 0f), new Vector3(t, h, span), cy);

            Debug.Log("[Talking] 空气墙已设：半径 " + radius.ToString("F2") + " m，高 " + h.ToString("F1")
                      + " m，中心 " + center.ToString("F2"), this);
        }

        void Make(string name, Vector3 offset, Vector3 size, float worldCenterY)
        {
            var go = new GameObject(name);
            go.transform.SetParent(root.transform, false);
            go.transform.localPosition = new Vector3(offset.x, worldCenterY, offset.z);
            var box = go.AddComponent<BoxCollider>();
            box.size = size;
            box.isTrigger = false;
        }

        /// <summary>拆墙。对话结束/被打断时调用。</summary>
        public void Open()
        {
            if (root == null) return;

            if (Application.isPlaying) Destroy(root);
            else DestroyImmediate(root);

            root = null;
            Debug.Log("[Talking] 空气墙已销毁", this);
        }

        void Update()
        {
            if (!safetyCheck || root == null) return;

            var cam = Camera.main;
            if (cam == null) return;

            // 兜底：玩家靠位移/传送跑到了框外，就别再假装关着（否则对话会被判「走远」而掐断，
            // 墙却还在原地），直接把墙拆掉。
            if (HorizontalDistance(cam.transform.position, center) > radius + 1f)
            {
                Debug.LogWarning("[Talking] 玩家已在空气墙外，自动拆墙", this);
                Open();
            }
        }

        // 组件被关掉（切场景/退出播放）时把墙收掉，别把静态碰撞体留在场景里。
        // 不写 OnDestroy：退出播放时 Unity 已经在拆场景，那时候再 Destroy 会刷警告。
        void OnDisable()
        {
            if (root != null && Application.isPlaying) Open();
        }

        static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            a.y = 0f; b.y = 0f;
            return Vector3.Distance(a, b);
        }

        static Bounds PlayerBounds(Transform player)
        {
            var cc = player.GetComponentInParent<CharacterController>();
            if (cc != null && cc.enabled) return cc.bounds;

            Vector3 c = player.position - Vector3.up * 0.85f;
            return new Bounds(c, new Vector3(0.7f, 1.7f, 0.7f));
        }
    }
}
