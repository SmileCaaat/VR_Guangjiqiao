using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 桥头触发体：玩家一踩进来就叫开场流程，然后**这块物体立即销毁**。
    ///
    /// 为什么单独拆一个脚本：
    /// 触发用的碰撞体必须在触发后消失（否则玩家贴着它走会反复判定，挡视线、也容易被误会成"墙"），
    /// 而 <see cref="PuqiaoIntroFlow"/> 要连着播十几段语音加运镜，必须一直活着。
    /// 两者挂在同一个 GameObject 上就没法既销毁又不打断协程，所以拆成两层：
    /// 触发体挂本脚本（触发后自毁），流程挂在父物体 `Interact_Puqiao` 上继续跑。
    ///
    /// 注意这里只是**触发**，不是挡人的墙。挡人的是 <see cref="PuqiaoAirWall"/>，
    /// 它要到所有桥板都铺到位才撤。
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Collider))]
    public class PuqiaoIntroTrigger : MonoBehaviour
    {
        [Tooltip("要唤起的开场流程，留空则在父级、再在场景里找")]
        [SerializeField] PuqiaoIntroFlow flow;

        [Tooltip("触发后销毁整个物体，而不是只关碰撞体")]
        [SerializeField] bool destroyOnTrigger = true;

        [Tooltip("只触发一次")]
        [SerializeField] bool once = true;

        [Tooltip("触发前额外外扩的余量（米），让玩家踩到边缘就算数")]
        [SerializeField] float padding = 0.05f;

        Collider zone;
        CharacterController player;
        bool fired;

        /// <summary>流程是否已经被这块触发体唤起过（调试用）。</summary>
        public bool HasFired => fired;

        void Awake()
        {
            zone = GetComponent<Collider>();
            if (flow == null) flow = GetComponentInParent<PuqiaoIntroFlow>();
            if (flow == null) flow = FindFirstObjectByType<PuqiaoIntroFlow>(FindObjectsInactive.Include);
            player = FindFirstObjectByType<CharacterController>(FindObjectsInactive.Include);
        }

        void Update()
        {
            if (fired && once) return;
            if (zone == null || !zone.enabled) return;
            if (flow == null) return;

            Bounds b = zone.bounds;
            b.Expand(padding * 2f);
            if (!b.Intersects(PlayerBounds())) return;

            fired = true;
            flow.Begin();
            Debug.Log("[Puqiao] 桥头触发体已唤起开场流程，随即销毁", this);

            if (destroyOnTrigger) Destroy(gameObject);
            else zone.enabled = false;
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
    }
}
