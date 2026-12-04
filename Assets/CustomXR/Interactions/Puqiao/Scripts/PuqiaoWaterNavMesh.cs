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
            settings.agentRadius = 0.5f;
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
                      + "，尺寸 " + size.ToString("F0") + "，y=" + y.ToString("F2"));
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
