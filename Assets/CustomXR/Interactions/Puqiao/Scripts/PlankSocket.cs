using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 木板插槽：记录一块桥板的原始落位（位置、朝向、尺寸）。
    /// 目前只做"位置锚点"——不改变木板的父子关系，也不接管放置逻辑；
    /// 后续做"取板/放板"玩法时，可用 SnapPlank() 把木板对齐回原位，
    /// 或在此基础上加 XRSocketInteractor 做吸附。
    /// </summary>
    [DisallowMultipleComponent]
    public class PlankSocket : MonoBehaviour
    {
        [Tooltip("这个插槽对应的木板（原始就位的那一块）")]
        public Transform plank;

        [Tooltip("沿桥轴（世界 Z）由小到大的序号，从 1 开始")]
        public int index;

        [Tooltip("插槽尺寸，用于 Gizmo 显示与吸附范围判定")]
        public Vector3 size = new Vector3(1.9f, 0.4f, 2.8f);

        [Tooltip("判定木板是否已到位的距离阈值（米）")]
        public float snapTolerance = 0.08f;

        public bool HasPlank => plank != null;

        /// <summary>木板是否已经在这个插槽的原始位置附近</summary>
        public bool IsInPlace
        {
            get
            {
                if (plank == null) return false;
                if (Vector3.Distance(plank.position, transform.position) > snapTolerance) return false;
                return Quaternion.Angle(plank.rotation, transform.rotation) < 3f;
            }
        }

        /// <summary>把对应木板对齐回插槽</summary>
        public void SnapPlank()
        {
            if (plank == null) return;
            plank.SetPositionAndRotation(transform.position, transform.rotation);
        }

        void OnDrawGizmos()
        {
            var old = Gizmos.matrix;
            Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
            Gizmos.color = IsInPlace
                ? new Color(0.2f, 0.9f, 0.45f, 0.95f)
                : new Color(1f, 0.75f, 0.15f, 0.95f);
            Gizmos.DrawWireCube(Vector3.zero, size);
            Gizmos.matrix = old;
        }
    }
}
