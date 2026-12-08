using System.Collections;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 清朝剧情通用的「沿直线走一段」协程。
    ///
    /// Mixamo 的行走片段把「身体前移」烘进了 Hips（韩愈 0.793 m / 1.4 s，主事 0.847 m / 1.3 s），
    /// 直接循环播会让模型每个周期往前蹿一段再弹回来。这里不动根位移，而是每帧把带 Animator 的
    /// 那个子物体往反方向平移同样的距离，把身体钉在根节点上，再让根节点按 speed 前进 —— 两者相抵，
    /// 落脚点正好钉在地上，不打滑。
    ///
    /// 高度沿用两端直线插值（桥面中段 ±10 cm 的高低差由视觉吸收，用户明确要这一版）。
    /// </summary>
    public static class QcWalk
    {
        public class WalkInfo
        {
            public Transform model;
            public Vector3 modelBaseLocalPosition;
        }

        public static IEnumerator WalkTo(Transform root, Animator animator, Vector3 from, Vector3 to,
            float speed, float naturalSpeed, string walkState, WalkInfo info)
        {
            if (root == null || animator == null) yield break;

            speed = Mathf.Max(0.1f, speed);
            animator.applyRootMotion = false;
            animator.speed = speed / Mathf.Max(0.1f, naturalSpeed);
            if (!string.IsNullOrEmpty(walkState)) animator.Play(walkState, 0, 0f);

            Transform model = animator.transform;
            if (info != null)
            {
                info.model = model;
                info.modelBaseLocalPosition = model.localPosition;
            }
            Vector3 modelBase = model.localPosition;

            Transform hips = FindHips(model);
            Vector3 hipsBase = Vector3.zero;
            if (hips != null) hipsBase = model.InverseTransformPoint(hips.position);

            Vector3 flat = new Vector3(to.x - from.x, 0f, to.z - from.z);
            float total = flat.magnitude;
            if (total < 0.01f) total = 0.01f;
            Vector3 dir = flat / total;

            float traveled = 0f;

            // 第一帧先把 hips 基准记下来（Play 之后姿势才生效）
            yield return null;
            if (hips != null) hipsBase = model.InverseTransformPoint(hips.position);

            while (traveled < total)
            {
                traveled += speed * Time.deltaTime;
                float k = Mathf.Clamp01(traveled / total);

                Vector3 pos = from + dir * (total * k);
                pos.y = Mathf.Lerp(from.y, to.y, k);
                root.position = pos;

                if (hips != null)
                {
                    Vector3 delta = model.InverseTransformPoint(hips.position) - hipsBase;
                    delta.y = 0f;
                    // hipsInModel 是模型局部空间（未含缩放），换回父空间要乘 localScale
                    model.localPosition = modelBase - model.localRotation * Vector3.Scale(delta, model.localScale);
                }

                yield return null;
            }

            root.position = to;
            animator.speed = 1f;

            if (info != null)
            {
                info.model = model;
                info.modelBaseLocalPosition = modelBase;
            }
        }

        public static Transform FindHips(Transform model)
        {
            foreach (var t in model.GetComponentsInChildren<Transform>(true))
                if (t.name.Contains("Hips")) return t;
            return null;
        }

        /// <summary>点位标记常摆在地面之上，走位前先往下打射线拿真实地面。</summary>
        public static Vector3 Grounded(Vector3 marker)
        {
            RaycastHit hit;
            if (Physics.Raycast(marker + Vector3.up * 2f, Vector3.down, out hit, 6f, ~0, QueryTriggerInteraction.Ignore))
                return hit.point;
            return marker;
        }
    }
}
