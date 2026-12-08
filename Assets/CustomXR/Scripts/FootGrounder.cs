using UnityEngine;

namespace CustomXR
{
    /// <summary>
    /// 按动画状态把角色上下对齐到地面。
    ///
    /// 这批 Tripo/Mixamo 动作是各自独立生成的，Hips 的基准高度并不统一：同一个角色的若干状态里，
    /// 最低踝骨的世界高度能差出 7~8 cm（画师 Idle 4.454，HappyGesture 4.531，OrcIdle 4.528）——
    /// 播放时看起来就是「脚离地飘着」。这里给每个状态配一个垂直偏移，切状态时把整个身体平移回去。
    ///
    /// 偏移量的定义：`offsetY = 目标踝高 − 该状态实测最低踝高`（米，正数=抬高，负数=压低）。
    /// 数值在编辑器里实测后写进 prefab/场景，运行时不测骨骼，避免和走位脚本的高度插值打架。
    /// </summary>
    [DisallowMultipleComponent]
    public class FootGrounder : MonoBehaviour
    {
        [System.Serializable]
        public class StateOffset
        {
            public string state;
            [Tooltip("垂直偏移（米）：正=抬高，负=压低")]
            public float offsetY;
        }

        [Tooltip("留空则取自身或子物体的 Animator")]
        [SerializeField] Animator animator;
        [Tooltip("要上下移动的节点，留空则用 Animator 所在节点")]
        [SerializeField] Transform body;

        [Tooltip("各状态的垂直偏移；没列到的状态按 0 处理")]
        [SerializeField] StateOffset[] offsets = new StateOffset[0];

        [Tooltip("偏移切换的过渡时间（秒），太小会看到跳一下")]
        [SerializeField] float smoothTime = 0.18f;

        Vector3 baseLocal;
        float currentY;
        float velocityY;
        int lastHash;
        bool initialized;

        void Awake()
        {
            if (animator == null) animator = GetComponent<Animator>();
            if (animator == null) animator = GetComponentInChildren<Animator>(true);
            if (body == null) body = animator != null ? animator.transform : transform;
            if (body != null) baseLocal = body.localPosition;
        }

        void OnEnable()
        {
            if (body != null) baseLocal = body.localPosition;
            currentY = 0f;
            velocityY = 0f;
            lastHash = 0;
            initialized = false;
            Apply();
        }

        void LateUpdate()
        {
            if (animator == null || body == null || offsets == null || offsets.Length == 0) return;

            var info = animator.GetCurrentAnimatorStateInfo(0);
            if (info.shortNameHash != lastHash)
            {
                lastHash = info.shortNameHash;
                initialized = true;
            }
            if (!initialized) return;

            float target = OffsetFor(lastHash);
            if (Mathf.Abs(target - currentY) < 0.0005f && Mathf.Abs(velocityY) < 0.0005f)
            {
                if (currentY != target) { currentY = target; Apply(); }
                return;
            }

            currentY = Mathf.SmoothDamp(currentY, target, ref velocityY, Mathf.Max(0.01f, smoothTime));
            Apply();
        }

        float OffsetFor(int hash)
        {
            foreach (var o in offsets)
            {
                if (o == null || string.IsNullOrEmpty(o.state)) continue;
                if (Animator.StringToHash(o.state) == hash) return o.offsetY;
            }
            return 0f;
        }

        void Apply()
        {
            if (body == null) return;
            body.localPosition = new Vector3(baseLocal.x, baseLocal.y + currentY, baseLocal.z);
        }
    }
}
