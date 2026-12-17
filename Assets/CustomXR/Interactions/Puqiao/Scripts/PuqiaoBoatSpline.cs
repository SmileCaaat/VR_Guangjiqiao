using System.Collections.Generic;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 单条船的放样线（样条线）路径：控制点用**世界坐标**存，曲线为向心 Catmull-Rom，
    /// 按弧长参数化（<see cref="Evaluate"/> 的 u = 0→1 表示沿曲线走过总长的比例，匀速）。
    ///
    /// 约定方向：**控制点 0 = 并拢位（起点），最后一个点 = 散开位（终点）**。
    /// - 开桥：u 从 0 走到 1；
    /// - 合桥：原地沿同一条线倒着走回 0（不需要第二条线）。
    ///
    /// 编辑方式：
    /// - Scene 视图里选中本物体，橙色小球就是控制点，直接用移动手柄拖（见 PuqiaoBoatSplineEditor）；
    /// - Gizmos 画整条曲线：绿圈是起点（并拢位），红圈是终点（散开位）。
    ///
    /// 本物体只放数据与编辑器预览，运行时由 <see cref="PuqiaoBoatChoreography"/> 读取求值。
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public class PuqiaoBoatSpline : MonoBehaviour
    {
        [Header("绑定（与 BoatMovePlan.json 的 group / name / dupIndex 一致）")]
        [Tooltip("编排行里的 group，例如 Guangjiqiao/YUCHUAN1")]
        public string group;
        [Tooltip("编排行里的船名，例如 Boat_02 (1)")]
        public string boatName;
        [Tooltip("同名船中的第几个（从 1 开始），与编排行 dupIndex 一致")]
        public int dupIndex = 1;

        [Header("路径控制点（世界坐标：并拢位 → 散开位）")]
        [SerializeField] List<Vector3> points = new List<Vector3>();
        [Tooltip("每段采样数：越大弧线越顺滑（只影响求值精度和预览线）")]
        [Range(4, 32)][SerializeField] int samplesPerSegment = 20;

        public int PointCount => points != null ? points.Count : 0;
        public IReadOnlyList<Vector3> RawPoints => points;

        public Vector3 GetPoint(int i)
        {
            if (points == null || points.Count == 0) return transform.position;
            return points[Mathf.Clamp(i, 0, points.Count - 1)];
        }

        public void SetPoint(int i, Vector3 p)
        {
            if (points == null || i < 0 || i >= points.Count) return;
            points[i] = p;
            Invalidate();
        }

        public void SetPoints(IEnumerable<Vector3> pts)
        {
            if (points == null) points = new List<Vector3>();
            points.Clear();
            if (pts != null) points.AddRange(pts);
            Invalidate();
        }

        public void AddPoint(Vector3 p)
        {
            if (points == null) points = new List<Vector3>();
            points.Add(p);
            Invalidate();
        }

        /// <summary>起终点对调（开桥方向反过来）。</summary>
        public void Reverse()
        {
            if (points == null || points.Count < 2) return;
            points.Reverse();
            Invalidate();
        }

        // ---------------- 求值缓存 ----------------

        Vector3[] samplePts;
        float[] sampleCum;
        float totalLength;
        bool cacheValid;

        /// <summary>曲线总长（米）。</summary>
        public float Length
        {
            get
            {
                EnsureCache();
                return totalLength;
            }
        }

        void OnValidate()
        {
            Invalidate();
        }

        public void Invalidate()
        {
            cacheValid = false;
        }

        void EnsureCache()
        {
            if (cacheValid && samplePts != null) return;
            cacheValid = true;

            int n = points != null ? points.Count : 0;
            if (n == 0)
            {
                samplePts = new Vector3[0];
                sampleCum = new float[0];
                totalLength = 0f;
                return;
            }
            if (n == 1)
            {
                samplePts = new[] { points[0], points[0] };
                sampleCum = new[] { 0f, 0f };
                totalLength = 0f;
                return;
            }

            int k = Mathf.Clamp(samplesPerSegment, 4, 32);
            int cap = (n - 1) * k + 1;
            if (samplePts == null || samplePts.Length != cap)
            {
                samplePts = new Vector3[cap];
                sampleCum = new float[cap];
            }

            int w = 0;
            for (int seg = 0; seg < n - 1; seg++)
            {
                Vector3 p0 = seg > 0 ? points[seg - 1] : points[0] + (points[0] - points[1]);
                Vector3 p1 = points[seg];
                Vector3 p2 = points[seg + 1];
                Vector3 p3 = seg + 2 < n ? points[seg + 2] : points[n - 1] + (points[n - 1] - points[n - 2]);

                // 相邻点重合时直接退化成直线，别让 Catmull-Rom 的 0 长度段出 NaN
                bool degenerate = (p2 - p1).sqrMagnitude < 1e-10f;
                for (int s = 0; s < k; s++)
                {
                    float t = s / (float)k;
                    samplePts[w++] = degenerate ? p1 : CatmullRom(p0, p1, p2, p3, t);
                }
            }
            samplePts[w] = points[n - 1];

            sampleCum[0] = 0f;
            float acc = 0f;
            for (int i = 1; i < cap; i++)
            {
                acc += Vector3.Distance(samplePts[i - 1], samplePts[i]);
                sampleCum[i] = acc;
            }
            totalLength = acc;
        }

        /// <summary>向心 Catmull-Rom（alpha = 0.5），t ∈ [0,1] 表示 p1→p2 这一段。</summary>
        static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            const float alpha = 0.5f;
            float d01 = Mathf.Pow(Mathf.Max(1e-5f, Vector3.Distance(p0, p1)), alpha);
            float d12 = Mathf.Pow(Mathf.Max(1e-5f, Vector3.Distance(p1, p2)), alpha);
            float d23 = Mathf.Pow(Mathf.Max(1e-5f, Vector3.Distance(p2, p3)), alpha);

            float t0 = 0f;
            float t1 = t0 + d01;
            float t2 = t1 + d12;
            float t3 = t2 + d23;
            float tt = t1 + (t2 - t1) * Mathf.Clamp01(t);

            Vector3 a1 = (t1 - tt) / (t1 - t0) * p0 + (tt - t0) / (t1 - t0) * p1;
            Vector3 a2 = (t2 - tt) / (t2 - t1) * p1 + (tt - t1) / (t2 - t1) * p2;
            Vector3 a3 = (t3 - tt) / (t3 - t2) * p2 + (tt - t2) / (t3 - t2) * p3;
            Vector3 b1 = (t2 - tt) / (t2 - t0) * a1 + (tt - t0) / (t2 - t0) * a2;
            Vector3 b2 = (t3 - tt) / (t3 - t1) * a2 + (tt - t1) / (t3 - t1) * a3;
            return (t2 - tt) / (t2 - t1) * b1 + (tt - t1) / (t2 - t1) * b2;
        }

        /// <summary>按弧长比例 u（0 = 起点/并拢位，1 = 终点/散开位）取路径上的世界坐标。</summary>
        public Vector3 Evaluate(float u)
        {
            EnsureCache();
            if (samplePts == null || samplePts.Length == 0) return transform.position;
            if (samplePts.Length == 1 || totalLength < 1e-5f) return samplePts[0];

            float d = Mathf.Clamp01(u) * totalLength;
            int lo = 0, hi = sampleCum.Length - 1;
            while (lo + 1 < hi)
            {
                int mid = (lo + hi) >> 1;
                if (sampleCum[mid] <= d) lo = mid;
                else hi = mid;
            }
            float segLen = sampleCum[hi] - sampleCum[lo];
            float f = segLen > 1e-6f ? (d - sampleCum[lo]) / segLen : 0f;
            return Vector3.LerpUnclamped(samplePts[lo], samplePts[hi], f);
        }

        /// <summary>u 处沿曲线（u 增大方向）的切线，已归一化；退化时返回零向量。</summary>
        public Vector3 Tangent(float u)
        {
            EnsureCache();
            if (samplePts == null || samplePts.Length < 2 || totalLength < 1e-5f) return Vector3.zero;

            float eps = Mathf.Min(0.01f, Mathf.Max(0.0005f, 0.15f / totalLength));
            float a = Mathf.Clamp01(u - eps);
            float b = Mathf.Clamp01(u + eps);
            Vector3 d = Evaluate(b) - Evaluate(a);
            if (d.sqrMagnitude < 1e-10f)
            {
                d = Evaluate(1f) - Evaluate(0f);
                if (d.sqrMagnitude < 1e-10f) return Vector3.zero;
            }
            return d.normalized;
        }

        // ---------------- Scene 视图预览 ----------------

        void OnDrawGizmos() => DrawGizmos(false);
        void OnDrawGizmosSelected() => DrawGizmos(true);

        void DrawGizmos(bool selected)
        {
            EnsureCache();
            if (samplePts == null || samplePts.Length < 2 || points == null || points.Count < 1) return;

            // 曲线本体
            Gizmos.color = selected
                ? new Color(1f, 0.85f, 0.15f, 1f)
                : new Color(0.2f, 0.9f, 1f, 0.85f);
            for (int i = 0; i + 1 < samplePts.Length; i++)
                Gizmos.DrawLine(samplePts[i], samplePts[i + 1]);

            // 每 1/4 处画一个小箭头示意行进方向（绿色起点 → 红色终点）
            if (totalLength > 1f)
            {
                Gizmos.color = new Color(1f, 0.85f, 0.15f, selected ? 1f : 0.6f);
                for (int q = 1; q < 4; q++)
                {
                    float u = q * 0.25f;
                    Vector3 p = Evaluate(u);
                    Vector3 d = Tangent(u);
                    if (d.sqrMagnitude < 1e-6f) continue;
                    Vector3 p2 = p + d * 1.2f;
                    Gizmos.DrawLine(p, p2);
                    Vector3 side = Vector3.Cross(Vector3.up, d).normalized * 0.32f;
                    Gizmos.DrawLine(p2, p2 - d * 0.45f + side);
                    Gizmos.DrawLine(p2, p2 - d * 0.45f - side);
                }
            }

            // 控制点
            Gizmos.color = new Color(1f, 0.55f, 0.1f, 1f);
            for (int i = 0; i < points.Count; i++)
                Gizmos.DrawSphere(points[i], selected ? 0.26f : 0.16f);

            // 起终点圈
            Gizmos.color = new Color(0.25f, 1f, 0.35f, 1f);
            Gizmos.DrawWireSphere(points[0], 0.55f);
            Gizmos.color = new Color(1f, 0.3f, 0.3f, 1f);
            Gizmos.DrawWireSphere(points[points.Count - 1], 0.55f);
        }
    }
}
