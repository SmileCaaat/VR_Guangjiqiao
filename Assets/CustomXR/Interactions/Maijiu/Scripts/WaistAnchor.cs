using UnityEngine;
using Unity.XR.CoreUtils;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 让挂点跟着「人」走，而不是跟着 XR Origin 的根节点走。
    ///
    /// 原因：VR 里真人往前挪两步、转身，动的是头显（Main Camera）的局部姿态，
    /// XR Origin 根节点是不动的（只有摇杆移动、传送、快速转身才会动根节点）。
    /// 所以放在根节点下的挂点在真机上会「留在原地」，腰间的葫芦自然不跟人走。
    ///
    /// 这里每帧按头显的「水平位置 + 偏航角」重新摆放挂点：
    /// 高度、左右、前后都是相对眼睛的偏移，低头抬头不影响（不会跟着俯仰翻上去）。
    /// </summary>
    [DefaultExecutionOrder(100)]   // 排在头显姿态更新之后
    public class WaistAnchor : MonoBehaviour
    {
        [Tooltip("头显（XR Origin 的 Camera），留空自动找")]
        [SerializeField] Transform head;

        [Tooltip("相对眼睛的偏移（米）：x = 向右，y = 向下为负，z = 向前")]
        [SerializeField] Vector3 offset = new Vector3(0.16f, -0.65f, 0.04f);

        [Tooltip("是否跟随转头（只取水平偏航角）。关掉则始终朝世界固定方向")]
        [SerializeField] bool followYaw = true;

        [Tooltip("跟转的平滑时间（秒），0 = 立刻跟死。给一点点可以让转身时不那么生硬")]
        [SerializeField] float yawSmooth = 0.08f;

        float yaw;
        float yawVelocity;

        void Awake()
        {
            if (head == null) ResolveHead();
            yaw = followYaw && head != null ? head.eulerAngles.y : transform.eulerAngles.y;
        }

        /// <summary>没手动指定头显时，从 XROrigin / 主相机里找。</summary>
        public void ResolveHead()
        {
            var origin = FindFirstObjectByType<XROrigin>();
            if (origin != null && origin.Camera != null)
            {
                head = origin.Camera.transform;
                return;
            }

            var cam = Camera.main;
            if (cam != null) head = cam.transform;
        }

        void LateUpdate()
        {
            if (head == null)
            {
                ResolveHead();
                if (head == null) return;
            }

            float target = followYaw ? head.eulerAngles.y : yaw;
            yaw = yawSmooth > 0.0001f
                ? Mathf.SmoothDampAngle(yaw, target, ref yawVelocity, yawSmooth)
                : target;

            var rot = Quaternion.Euler(0f, yaw, 0f);
            transform.SetPositionAndRotation(head.position + rot * offset, rot);
        }
    }
}
