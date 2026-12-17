using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 给浮桥这一片河面现搭一层 NavMesh。
    ///
    /// 为什么在运行时构建，而不是在编辑器里烘一张：
    /// 河面本身没有任何可烘的碰撞几何（水是一个开了顶点动画的平面，还带缩放），
    /// 真去烘场景会把两岸、房屋、桥墩全收进来，船反而被挤在窄缝里算不出路径。
    /// 这里只喂一个「贴在水面高度的大盒子」当 navmesh 源，几毫秒就建完，
    /// 得到的是一整片平坦水面，船在上面按直线/折线自由通行。
    ///
    /// 船并不会跑到岸上去：每艘船只在自己的起点和泊位之间走，两点都在河道里。
    /// </summary>
    public static class PuqiaoWaterNavMesh
    {
        static NavMeshData data;
        static NavMeshDataInstance instance;

        /// <summary>被当成「不可走」挖洞的那些建筑碰撞体（船体避障栏也查同一份，口径一致）。</summary>
        public static readonly List<Collider> Obstacles = new List<Collider>();
        static readonly HashSet<Collider> obstacleSet = new HashSet<Collider>();
        public static bool IsObstacle(Collider c) => c != null && obstacleSet.Contains(c);

        /// <summary>水面高度（NavMesh 平面所在的 y）。构建后由场景里的水面自动校准。</summary>
        public static float WaterY { get; private set; } = -1.29f;

        public static bool IsBuilt => data != null;

        /// <summary>
        /// 构建（或重建）水面 NavMesh。
        /// </summary>
        /// <param name="y">水面高度</param>
        /// <param name="center">河道中心（世界 XZ）</param>
        /// <param name="size">河道尺寸（世界 XZ，要盖住所有船的航行范围）</param>
        public static void Build(float y, Vector2 center, Vector2 size)
        {
            WaterY = y;

            if (data != null)
            {
                if (instance.valid) instance.Remove();
                data = null;
            }

            var settings = NavMesh.GetSettingsByID(0);
            // 0.6 只够一个人侧身走；船体横向半宽约 0.85 m，桥墩边再留一点余量。
            // 不能按船长放（5.4 m），那样并拢态船距 1.3~2.8 m 的船列会整条断掉，一条船都开不出来。
            settings.agentRadius = 1.2f;
            settings.agentHeight = 1.8f;
            settings.agentClimb = 0.4f;
            settings.agentSlope = 45f;

            // 盒子顶面正好落在水面；薄一点，免得把水下的东西也当成可走面
            var src = new NavMeshBuildSource
            {
                shape = NavMeshBuildSourceShape.Box,
                size = new Vector3(size.x, 0.4f, size.y),
                transform = Matrix4x4.TRS(
                    new Vector3(center.x, y - 0.2f, center.y),
                    Quaternion.identity,
                    Vector3.one),
                area = 0,
            };

            var sources = new List<NavMeshBuildSource> { src };
            Obstacles.Clear();
            obstacleSet.Clear();
            int obstacles = CollectObstacles(sources, y, center, size);

            var bounds = new Bounds(
                new Vector3(center.x, y + 5f, center.y),
                new Vector3(size.x + 20f, 40f, size.y + 20f));

            data = NavMeshBuilder.BuildNavMeshData(settings, sources, bounds, Vector3.zero, Quaternion.identity);

            if (data == null)
            {
                Debug.LogError("[WaterNavMesh] 构建失败，检查 com.unity.modules.ai 是否启用");
                return;
            }

            instance = NavMesh.AddNavMeshData(data);
            Debug.Log("[WaterNavMesh] 水面导航网格已构建：中心 " + center.ToString("F0")
                      + "，尺寸 " + size.ToString("F0") + "，y=" + y.ToString("F2")
                      + "，障碍 " + obstacles + " 处");
        }

        /// <summary>
        /// 把河面上的静态建筑挖成洞。
        ///
        /// 只喂一个平面盒子时，NavMesh 是一整片空白水面，船会直接穿过桥墩和房子 —— 之前的
        /// 「Nav 版会撞建筑」不是船的问题，是网格里根本没有这些障碍。
        ///
        /// 白名单而不是黑名单：河道里还有桥板（会随事件失活）、NPC 胶囊（会走动）、
        /// 地形（一整块，挖掉就没水面了）、VR 游玩区（透明盒子），这些都不能当静态障碍。
        /// </summary>
        static int CollectObstacles(List<NavMeshBuildSource> sources, float waterY, Vector2 center, Vector2 size)
        {
            var area = GameObject.Find("MINGGUO");
            if (area == null) return 0;

            string[] prefixes = { "Bridge_Pier", "House_", "Staircase_", "QIAODUN" };
            float halfX = size.x * 0.5f, halfZ = size.y * 0.5f;

            int n = 0;
            foreach (var c in area.GetComponentsInChildren<Collider>(true))
            {
                if (c == null) continue;

                bool match = false;
                foreach (var p in prefixes)
                {
                    if (c.name.StartsWith(p, System.StringComparison.Ordinal)) { match = true; break; }
                }
                if (!match) continue;

                var b = c.bounds;
                if (b.max.y < waterY + 0.15f) continue;                       // 整个沉在水下，不挡船
                if (Mathf.Abs(b.min.x - center.x) > halfX && Mathf.Abs(b.max.x - center.x) > halfX) continue;
                if (Mathf.Abs(b.min.z - center.y) > halfZ && Mathf.Abs(b.max.z - center.y) > halfZ) continue;
                if (b.size.x > size.x * 0.8f || b.size.z > size.y * 0.8f) continue;   // 地形那种整块的别挖

                sources.Add(new NavMeshBuildSource
                {
                    shape = NavMeshBuildSourceShape.Box,
                    size = new Vector3(b.size.x, Mathf.Max(1f, b.size.y), b.size.z),
                    transform = Matrix4x4.TRS(b.center, Quaternion.identity, Vector3.one),
                    area = 1,                                                 // 1 = Not Walkable，等于挖洞
                });
                Obstacles.Add(c);
                obstacleSet.Add(c);
                n++;
            }
            return n;
        }

        /// <summary>场景里找水面（名字含 Water），返回它的 y。</summary>
        public static bool TryFindWaterLevel(out float y)
        {
            y = -1.29f;
            var renderers = Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            bool found = false;
            float top = float.MinValue;
            foreach (var r in renderers)
            {
                if (r == null || r.name.IndexOf("Water", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                float ry = r.bounds.max.y;
                if (ry > top) { top = ry; found = true; }
            }
            if (!found) return false;
            y = top;
            return true;
        }

        /// <summary>把某点投影到最近的 NavMesh 上，拿不到就返回原点。</summary>
        public static bool Sample(Vector3 world, out Vector3 onMesh)
        {
            NavMeshHit hit;
            if (NavMesh.SamplePosition(new Vector3(world.x, WaterY, world.z), out hit, 10f, NavMesh.AllAreas))
            {
                onMesh = hit.position;
                return true;
            }
            onMesh = world;
            return false;
        }
    }
}
