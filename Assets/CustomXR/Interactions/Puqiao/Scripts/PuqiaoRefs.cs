using System.Collections.Generic;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 民国区浮桥相关节点的定位工具。
    ///
    /// **为什么需要它**：场景里 MINGGUO 和 QINGCHAO 各有一整套浮桥 —— 同名的一批船组
    /// （`YUCHUAN1` / `YUCHUAN2` / `FUQIAO/FUCHUAN` / `CHUANBAN` …），x 相差 44341 m。
    /// 早先代码统一用 `GameObject.Find("Guangjiqiao/FUQIAO/FUCHUAN")` 这种短路径定位，
    /// 实际会命中**清朝区**那一份，于是：
    /// - 「开桥」动的是远处那套船，玩家眼前一动不动；
    /// - 「俯视期间隐藏桥板」藏的是清朝区的板，民国区的板照旧露在水面上。
    ///
    /// 所以这里统一从 MINGGUO 根往下按名字递归找（能早退，不遍历整棵树），
    /// 民国区里实在找不到才退回全场景兜一次。
    /// </summary>
    public static class PuqiaoRefs
    {
        public const string AreaRootName = "MINGGUO";

        static Transform areaRoot;

        /// <summary>民国区根节点（缓存）。</summary>
        public static Transform AreaRoot
        {
            get
            {
                if (areaRoot == null)
                {
                    var go = GameObject.Find(AreaRootName);
                    if (go != null) areaRoot = go.transform;
                }
                return areaRoot;
            }
        }

        /// <summary>换场景 / 重新加载后清掉缓存。</summary>
        public static void ResetCache()
        {
            areaRoot = null;
        }

        /// <summary>
        /// 在民国区子树里按名字找第一个同名节点（含未激活）。
        /// 名字用叶子名，不用路径 —— 结构被拖动过也不会失联。
        /// </summary>
        public static Transform Find(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;

            var root = AreaRoot;
            if (root != null)
            {
                var hit = Search(root, Leaf(name));
                if (hit != null) return hit;
            }

            // 民国区里没有，才全场景兜一次（玩家可能临时把浮桥挪出 MINGGUO）
            var every = Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            string leaf = Leaf(name);
            for (int i = 0; i < every.Length; i++)
            {
                var t = every[i];
                if (t != null && t.name == leaf) return t;
            }
            return null;
        }

        public static GameObject FindGameObject(string name)
        {
            var t = Find(name);
            return t != null ? t.gameObject : null;
        }

        /// <summary>桥板组 / 缺口提示 / 板槽三个容器（民国区，找不到的跳过）。</summary>
        public static GameObject[] PlankContainers()
        {
            string[] names = { "CHUANBAN", "PlankGhosts", "PlankSockets" };
            var list = new List<GameObject>(names.Length);
            for (int i = 0; i < names.Length; i++)
            {
                var go = FindGameObject(names[i]);
                if (go != null) list.Add(go);
            }
            return list.ToArray();
        }

        /// <summary>路径的最后一段（`A/B/C` → `C`）；本来就是名字时原样返回。</summary>
        public static string Leaf(string pathOrName)
        {
            if (string.IsNullOrEmpty(pathOrName)) return pathOrName;
            int i = pathOrName.LastIndexOf('/');
            return i >= 0 && i < pathOrName.Length - 1 ? pathOrName.Substring(i + 1) : pathOrName;
        }

        /// <summary>优先匹配当前节点，命中即返回（不会把整棵树走完）。</summary>
        static Transform Search(Transform t, string name)
        {
            if (t.name == name) return t;

            int n = t.childCount;
            for (int i = 0; i < n; i++)
            {
                var hit = Search(t.GetChild(i), name);
                if (hit != null) return hit;
            }
            return null;
        }
    }
}
