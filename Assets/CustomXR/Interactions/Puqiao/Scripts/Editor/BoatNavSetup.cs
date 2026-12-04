using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace CustomXR.Interactions.EditorTools
{
    /// <summary>
    /// 船只批量工具：给场景里所有带 <c>Boathead</c> 标记的船挂上水面浮力，
    /// 以及检查每条船的船头方向到底朝哪 —— 船体朝向是 Tripo 导出的，五花八门，
    /// 移动前必须先确认 <c>Boathead/Boatstern</c> 标对了，否则船会倒着开。
    /// </summary>
    public static class BoatNavSetup
    {
        [MenuItem("Tools/CustomXR/浮桥/船只/挂接水面浮力（全部船只）")]
        public static void AddBuoyancyToAll()
        {
            var boats = FindBoats();
            int added = 0, existed = 0;
            foreach (var b in boats)
            {
                if (b.GetComponent<PuqiaoBoatBuoyancy>() != null) { existed++; continue; }
                Undo.AddComponent<PuqiaoBoatBuoyancy>(b.gameObject);
                added++;
            }

            if (added > 0)
            {
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
                    UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            }

            Debug.Log("[BoatNavSetup] 船 " + boats.Count + " 条：新挂浮力 " + added + "，已有 " + existed);
        }

        [MenuItem("Tools/CustomXR/浮桥/船只/移除水面浮力（全部船只）")]
        public static void RemoveBuoyancyFromAll()
        {
            var boats = FindBoats();
            int removed = 0;
            foreach (var b in boats)
            {
                var c = b.GetComponent<PuqiaoBoatBuoyancy>();
                if (c == null) continue;
                Undo.DestroyObjectImmediate(c);
                removed++;
            }
            if (removed > 0)
            {
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
                    UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            }
            Debug.Log("[BoatNavSetup] 移除浮力 " + removed + " 个");
        }

        [MenuItem("Tools/CustomXR/浮桥/船只/诊断船头朝向")]
        public static void DiagnoseHeads()
        {
            var boats = FindBoats();
            var sb = new StringBuilder();
            sb.AppendLine("[BoatNavSetup] 共 " + boats.Count + " 条带 Boathead 的船");

            int noStern = 0, odd = 0;
            foreach (var b in boats)
            {
                var head = b.Find(PuqiaoBoatMover.HeadMarkerName);
                var stern = b.Find(PuqiaoBoatMover.SternMarkerName);
                if (head == null) continue;
                if (stern == null)
                {
                    noStern++;
                    sb.AppendLine("  ✗ " + Path(b) + " 只有 Boathead，没有 Boatstern");
                    continue;
                }

                Vector3 d = b.InverseTransformVector(head.position - stern.position);
                d.y = 0f;
                if (d.sqrMagnitude < 1e-6f)
                {
                    sb.AppendLine("  ✗ " + Path(b) + " 两个标记重合");
                    continue;
                }

                Vector3 n = d.normalized;
                string kind = Kind(n);
                if (kind == "斜") odd++;
                sb.AppendLine("  " + (kind == "斜" ? "⚠" : "·") + " " + Path(b)
                              + "  头向=" + kind + "  局部(" + n.x.ToString("F2") + ", " + n.z.ToString("F2") + ")"
                              + "  间距=" + (head.position - stern.position).magnitude.ToString("F2") + "m");
            }

            sb.AppendLine("  缺 Boatstern：" + noStern + " 条，船头不贴轴（斜着）的：" + odd + " 条");
            Debug.Log(sb.ToString());
        }

        static string Kind(Vector3 n)
        {
            if (Mathf.Abs(n.z) > 0.92f) return n.z > 0 ? "+Z" : "−Z";
            if (Mathf.Abs(n.x) > 0.92f) return n.x > 0 ? "+X" : "−X";
            return "斜";
        }

        static string Path(Transform t)
        {
            string p = t.name;
            var q = t.parent;
            while (q != null && q.parent != null) { p = q.name + "/" + p; q = q.parent; }
            return p;
        }

        /// <summary>场景里所有「自己下面挂着 Boathead」的 Transform，按根分组去重。</summary>
        static List<Transform> FindBoats()
        {
            var list = new List<Transform>();
            var seen = new HashSet<int>();
            var all = Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (var t in all)
            {
                if (t == null) continue;
                if (!t.gameObject.scene.IsValid()) continue;
                if (t.Find(PuqiaoBoatMover.HeadMarkerName) == null) continue;
                if (!seen.Add(t.GetInstanceID())) continue;
                list.Add(t);
            }
            return list;
        }
    }
}
