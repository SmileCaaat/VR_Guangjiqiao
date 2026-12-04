using System.Collections.Generic;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// 落位提示的集合入口。挂在 PlankGhosts 容器上，统一管理 QIAOBAN 各组的提示体：
    /// 查询某组提示、全部铺完判定、按组显示/隐藏。
    ///
    /// 注意：这个容器经常被整体 SetActive(false)（俯视镜头、手动摆船时都会），
    /// 失活状态下 Awake 不会跑，<c>ghosts</c> 可能是空的，于是 <see cref="MissingCount"/>
    /// 永远是 0 / 或者铺满判定永远不成立，空气墙就再也撤不掉。所以这里改成懒收集。
    /// </summary>
    public class PlankGhostRegistry : MonoBehaviour
    {
        [Tooltip("留空则自动收集子物体里的 PlankGhost")]
        [SerializeField] PlankGhost[] ghosts;
        [Tooltip("全部铺到位时在 Console 打一条记录，方便调试")]
        [SerializeField] bool logCompletion = true;

        /// <summary>全部铺到位时触发一次（浮桥已可通行）</summary>
        public event System.Action AllPlacedReached;

        bool reportedAllPlaced;
        bool collected;

        readonly Dictionary<string, PlankGhost> map = new Dictionary<string, PlankGhost>();

        public PlankGhost[] Ghosts
        {
            get
            {
                if (!collected) Rebuild();
                return ghosts;
            }
        }

        /// <summary>是否所有提示组都已铺到位</summary>
        public bool AllPlaced
        {
            get
            {
                var arr = Ghosts;
                if (arr == null) return true;
                for (int i = 0; i < arr.Length; i++)
                    if (arr[i] != null && !arr[i].IsPlaced) return false;
                return true;
            }
        }

        /// <summary>还没铺到位的组数量</summary>
        public int MissingCount
        {
            get
            {
                var arr = Ghosts;
                if (arr == null) return 0;
                int n = 0;
                for (int i = 0; i < arr.Length; i++)
                    if (arr[i] != null && !arr[i].IsPlaced) n++;
                return n;
            }
        }

        void Awake()
        {
            Rebuild();
        }

        void OnEnable()
        {
            // 容器被重新启用时要重新收集一次（可能是被俯视镜头藏过）
            collected = false;
            Rebuild();
        }

        void Update()
        {
            var arr = Ghosts;
            if (arr == null || arr.Length == 0) return;
            if (reportedAllPlaced) return;
            if (!AllPlaced) return;

            reportedAllPlaced = true;
            if (logCompletion) Debug.Log("[Puqiao] 桥板全部铺回，浮桥已恢复可通行状态", this);
            AllPlacedReached?.Invoke();
        }

        public void Rebuild()
        {
            collected = true;
            if (ghosts == null || ghosts.Length == 0)
                ghosts = GetComponentsInChildren<PlankGhost>(true);

            map.Clear();
            if (ghosts == null) return;
            for (int i = 0; i < ghosts.Length; i++)
            {
                var g = ghosts[i];
                if (g == null) continue;
                map[g.UnitName] = g;
            }
        }

        /// <summary>重新武装「铺满」事件（重新开一局 / 流程重启时用）。</summary>
        public void ResetCompletion()
        {
            reportedAllPlaced = false;
        }

        public PlankGhost Get(string unitName)
        {
            if (string.IsNullOrEmpty(unitName)) return null;
            if (map.Count == 0) Rebuild();
            return map.TryGetValue(unitName, out var g) ? g : null;
        }

        public PlankGhost GetByUnit(Transform unit)
        {
            if (unit == null) return null;
            if (map.Count == 0) Rebuild();
            foreach (var kv in map)
                if (kv.Value != null && kv.Value.Unit == unit) return kv.Value;
            return null;
        }

        /// <summary>显示指定组的提示</summary>
        public void ShowFor(Transform unit)
        {
            var g = GetByUnit(unit);
            if (g != null) g.Show();
        }

        public void HideAll()
        {
            var arr = Ghosts;
            if (arr == null) return;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i] != null) arr[i].Hide();
        }
    }
}
