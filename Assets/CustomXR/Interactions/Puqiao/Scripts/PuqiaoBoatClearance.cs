using System.Collections.Generic;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 船只之间的“别撞上”判定。
    ///
    /// 为什么需要它：浮桥那一片四十多条船是密排的，任何一条船原地掉头、或者往旁边让的时候，
    /// 船头都会扫到邻船。光靠离线排程解决不了（两条船的航线在空间上交叉时，谁让时间都没用），
    /// 所以运行时再兜一道：**动之前先量一下这一步会不会压到别人，会就等一帧**。
    ///
    /// 判据是「不许比现在更挤」而不是「绝对不许挨着」：
    /// 并拢态本身就有十几对船是叠着的（桥板压着、看不出来），要求中途完全分开是不可能的，
    /// 只要求它们别越陷越深。
    /// </summary>
    public static class PuqiaoBoatClearance
    {
        /// <summary>允许比初始状态再挤进去多少（米）。留一点余量给浮力偏摆。</summary>
        public const float Tolerance = 0.03f;

        /// <summary>
        /// 基线封顶：两条船本来离得很远时，不该要求它们途中也保持那么远。
        /// 没有这个上限，「起点 5 米、终点 5 米」的一对会被要求全程不低于 5 米，
        /// 航线一交叉就永远走不动。封到 0.35 米就是「别贴到一起」的意思。
        /// </summary>
        public const float MaxBaseline = 0.35f;

        /// <summary>
        /// 「等太久了、只能硬走」时还能压进去多少米。
        /// 完全放开的话，一条船被堵 3 秒后就会横穿别人的船身（实测压进去 2.7 米，肉眼就是穿模）；
        /// 留一个 0.3 米的硬下限，既能让它挤过去、不至于整场卡死，又不至于穿得很难看
        /// （船宽 3 米左右，0.3 米在 20 多米高的俯视镜头里基本看不出来）。
        /// </summary>
        public const float HardFloor = -0.3f;

        /// <summary>船体在自身坐标系下的占地（半宽 / 半长）与包围盒中心相对轴心的偏移。</summary>
        public struct Foot
        {
            public float hr, hf, or, of;
            public bool valid;
        }

        static readonly List<PuqiaoBoatMover> registry = new List<PuqiaoBoatMover>();

        /// <summary>
        /// 登记这一轮参与避碰的船，并记下两两的「最小合法间距」当基线。
        ///
        /// 基线取 <b>出发位</b> 和 <b>泊位</b> 两者里更<b>挤</b>的那个（min），并且封顶到
        /// <see cref="MaxBaseline"/>：
        /// - 取 min 是因为两端都是玩家自己摆的、都合法。并拢态那一堆船本来就叠着 1~4 米，
        ///   如果按「更宽松的一端」当基线（= 要求 3cm 净空），船根本走不进泊位，
        ///   会在离目标几米的地方被自己的避碰逻辑锁死（实测合桥全程一动不动）；
        /// - 封顶是因为两条船本来离得远，不该要求它们途中也保持那么远，否则航线一交叉就永远走不动。
        /// </summary>
        public static void Begin(IList<PuqiaoBoatMover> boats, Vector3[] endPos, Quaternion[] endRot)
        {
            registry.Clear();
            for (int i = 0; i < boats.Count; i++)
                if (boats[i] != null) registry.Add(boats[i]);

            // 先记下每条的「终点位姿」，用于配对基线
            for (int i = 0; i < registry.Count; i++)
                registry[i].ResetBaseline();

            for (int i = 0; i < registry.Count; i++)
            {
                var a = registry[i];
                int ai = boats.IndexOf(a);
                Vector3 aEnd = (endPos != null && ai >= 0) ? endPos[ai] : a.CleanPosition;
                Quaternion aEndR = (endRot != null && ai >= 0) ? endRot[ai] : a.CleanRotation;

                for (int j = i + 1; j < registry.Count; j++)
                {
                    var b = registry[j];
                    int bi = boats.IndexOf(b);
                    Vector3 bEnd = (endPos != null && bi >= 0) ? endPos[bi] : b.CleanPosition;
                    Quaternion bEndR = (endRot != null && bi >= 0) ? endRot[bi] : b.CleanRotation;

                    float atStart = GapOf(a, a.CleanPosition, a.CleanRotation, b, b.CleanPosition, b.CleanRotation);
                    float atEnd = GapOf(a, aEnd, aEndR, b, bEnd, bEndR);
                    float baseGap = Mathf.Min(Mathf.Min(atStart, atEnd), MaxBaseline);

                    a.SetBaseline(b, baseGap);
                    b.SetBaseline(a, baseGap);
                }
            }
        }

        public static void End()
        {
            foreach (var a in registry) a.ResetBaseline();
            registry.Clear();
        }

        public static int Count => registry.Count;

        /// <summary>
        /// 把 <paramref name="self"/> 摆到 <paramref name="pos"/>/<paramref name="rot"/> 会不会压到别人。
        /// </summary>
        /// <param name="cap">
        /// 下限的额外封顶。正常传 <see cref="float.PositiveInfinity"/>；
        /// 某条船被堵太久、决定「硬走」时传 <see cref="HardFloor"/>，把它的可穿越深度限制住。
        /// </param>
        public static bool WouldCollide(PuqiaoBoatMover self, Vector3 pos, Quaternion rot,
                                        float cap = float.PositiveInfinity)
        {
            if (registry.Count < 2) return false;

            for (int i = 0; i < registry.Count; i++)
            {
                var o = registry[i];
                if (o == self) continue;

                float baseGap = self.BaselineOf(o);

                // 先按距离粗筛：两条船的外接圆都不挨着，就不用做 OBB 了
                float reach = self.Reach + o.Reach + 1.5f;
                if ((pos - o.CleanPosition).sqrMagnitude > reach * reach) continue;

                float allowed = Mathf.Min(baseGap - Tolerance, cap);
                float gap = GapOf(self, pos, rot, o, o.CleanPosition, o.CleanRotation);

                if (gap < allowed) return true;
            }
            return false;
        }

        // ---------------- OBB 间距 ----------------

        /// <summary>
        /// 两个有向包围盒的「有向间距」：&gt;0 是分开多少米，&lt;0 是穿进去多少米。
        /// 分离轴判定要取四条轴里**最松**的一条（只要一条轴投影分开就算分开），
        /// 取最小会把并排停靠的两条船算成互穿好几米。
        /// </summary>
        public static float GapOf(PuqiaoBoatMover a, Vector3 pa, Quaternion ra,
                                  PuqiaoBoatMover b, Vector3 pb, Quaternion rb)
        {
            Foot fa = a.Footprint, fb = b.Footprint;
            if (!fa.valid || !fb.valid) return 999f;

            Vector2 rightA = Right2D(ra), fwdA = Fwd2D(ra);
            Vector2 rightB = Right2D(rb), fwdB = Fwd2D(rb);

            Vector2 ca = Center2D(pa, ra, fa);
            Vector2 cb = Center2D(pb, rb, fb);
            Vector2 d = cb - ca;

            float best = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                Vector2 axis = i == 0 ? rightA : i == 1 ? fwdA : i == 2 ? rightB : fwdB;

                float ea = Mathf.Abs(Vector2.Dot(rightA, axis)) * fa.hr + Mathf.Abs(Vector2.Dot(fwdA, axis)) * fa.hf;
                float eb = Mathf.Abs(Vector2.Dot(rightB, axis)) * fb.hr + Mathf.Abs(Vector2.Dot(fwdB, axis)) * fb.hf;

                float gap = Mathf.Abs(Vector2.Dot(d, axis)) - (ea + eb);
                if (gap > best) best = gap;
            }
            return best;
        }

        static Vector2 Right2D(Quaternion r)
        {
            Vector3 v = r * Vector3.right;
            return new Vector2(v.x, v.z);
        }

        static Vector2 Fwd2D(Quaternion r)
        {
            Vector3 v = r * Vector3.forward;
            return new Vector2(v.x, v.z);
        }

        static Vector2 Center2D(Vector3 p, Quaternion r, Foot f)
        {
            Vector3 c = p + r * new Vector3(f.or, 0f, f.of);
            return new Vector2(c.x, c.z);
        }

        // ---------------- 占地面测量 ----------------

        /// <summary>
        /// 用网格包围盒在**船体自身轴**上量尺寸。直接拿 Renderer.bounds（世界 AABB）会在船转向后虚胖，
        /// 所以把包围盒八个角点先转成世界坐标，再投影到船的 right / forward 上。
        /// </summary>
        public static Foot Measure(Transform boat)
        {
            var f = new Foot();

            Vector3 p0 = boat.position, right = boat.right, fwd = boat.forward;
            float minR = float.MaxValue, maxR = float.MinValue;
            float minF = float.MaxValue, maxF = float.MinValue;
            bool any = false;

            foreach (var r in boat.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || !r.enabled) continue;
                if (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) continue;

                Bounds mb = r.localBounds;
                if (mb.size.sqrMagnitude < 1e-8f) continue;

                Vector3 c = mb.center, e = mb.extents;
                for (int sx = -1; sx <= 1; sx += 2)
                for (int sy = -1; sy <= 1; sy += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 wp = r.transform.TransformPoint(c + new Vector3(sx * e.x, sy * e.y, sz * e.z));
                    Vector3 d = wp - p0;
                    float a = Vector3.Dot(d, right);
                    float b = Vector3.Dot(d, fwd);
                    if (a < minR) minR = a;
                    if (a > maxR) maxR = a;
                    if (b < minF) minF = b;
                    if (b > maxF) maxF = b;
                    any = true;
                }
            }

            if (!any) return f;

            f.hr = (maxR - minR) * 0.5f;
            f.hf = (maxF - minF) * 0.5f;
            f.or = (maxR + minR) * 0.5f;
            f.of = (maxF + minF) * 0.5f;
            f.valid = f.hr > 0.2f && f.hf > 0.2f;
            return f;
        }
    }
}
