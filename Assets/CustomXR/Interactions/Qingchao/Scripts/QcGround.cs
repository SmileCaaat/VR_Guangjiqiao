using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 清朝剧情的落脚工具：把角色根节点放到「真实地面 − 脚底偏移」。
    ///
    /// 踩过两个坑，所以不再直接相信点位：
    /// 1. point1 / point2 是手摆的空物体，y 经常悬空或者埋进桥面（±0.5 m 都有）。
    ///    直接拿 point.y 当脚底，人会整场飘着走过去；点拖低也没用。
    /// 2. 角色 prefab 的根原点**不在脚底**：Model 子物体被抬起了一截 ——
    ///    韩愈 0.2223、主事 0.1172、知府 0.1636（局部单位），这段抬升量恰好等于
    ///    脚底到根原点的距离。只把 root.y 设成地面高度，人就整体悬空这么多。
    ///    乘上根的 lossyScale 换成世界单位，角色被缩放时依然对得上。
    ///
    /// 于是统一成：root.y = 地面高度 − Model.localPosition.y × root.lossyScale.y。
    /// </summary>
    public static class QcGround
    {
        /// <summary>脚底相对角色根原点的世界偏移（向上为正）。</summary>
        public static float FootOffset(Transform root, Transform model)
        {
            if (root == null || model == null) return 0f;
            return model.localPosition.y * root.lossyScale.y;
        }

        /// <summary>
        /// 在 marker 的竖直方向上找落脚面，x/z 沿用 marker。
        ///
        /// 取「marker 上方 1 m 以内最高的那个命中」：
        ///   - 点位埋进地里时，地面在 marker 上方，仍然能被选中；
        ///   - 点位悬空时，地面在下方，也照样命中；
        ///   - 排除掉高于 marker 1 m 以上的命中，避免被头顶的横梁 / 屋檐抢走。
        /// 桥墩、桥板、地形叠在一起的地方（同一根射线上往往有两三层）取最高的那层。
        /// </summary>
        public static Vector3 Ground(Vector3 marker, Transform ignoreRoot = null, float probeUp = 3f, float probeDown = 30f)
        {
            Vector3 origin = marker + Vector3.up * probeUp;
            RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.down, probeUp + probeDown,
                ~0, QueryTriggerInteraction.Ignore);

            float bestY = float.NaN;
            float ceiling = marker.y + 1f;
            for (int i = 0; i < hits.Length; i++)
            {
                var h = hits[i];
                if (ignoreRoot != null && h.collider != null && h.collider.transform.IsChildOf(ignoreRoot))
                    continue;   // 别踩到自己的碰撞体
                if (h.point.y > ceiling) continue;   // 头顶结构
                if (float.IsNaN(bestY) || h.point.y > bestY) bestY = h.point.y;
            }

            return new Vector3(marker.x, float.IsNaN(bestY) ? marker.y : bestY, marker.z);
        }

        /// <summary>
        /// 角色根节点该待的位置：地面 − 脚底偏移 − 额外微调。
        /// <paramref name="extraOffset"/> 为正表示再往下沉一点（给手摆点位留的补偿口子）。
        /// </summary>
        public static Vector3 PlaceFeet(Vector3 marker, Transform root, Transform model, float extraOffset = 0f)
        {
            Vector3 p = Ground(marker, root);
            p.y -= FootOffset(root, model) + extraOffset;
            return p;
        }
    }
}
