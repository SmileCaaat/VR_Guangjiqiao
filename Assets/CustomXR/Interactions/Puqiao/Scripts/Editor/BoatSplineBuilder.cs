using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace CustomXR.Interactions.EditorTools
{
    /// <summary>
    /// 按现有编排表（BoatMovePlan.json 的 L 形路径）给 42 条船批量生成可编辑的放样线
    /// （<see cref="PuqiaoBoatSpline"/>，挂在场景根物体 PuqiaoSplines 的子物体上）。
    ///
    /// 生成只是「起稿」：曲线上的每个控制点都能在 Scene 视图里直接拖动修改。
    /// - 只补缺失：已有同名样条线原样保留（不覆盖手改）；
    /// - 重置全部：按编排路径重新采样，覆盖手改。
    /// </summary>
    public static class BoatSplineBuilder
    {
        const string PlanPath = "Assets/CustomXR/Interactions/Puqiao/Data/BoatMovePlan.json";
        const string ContainerName = "PuqiaoSplines";
        /// <summary>每条 L 形路径采样多少个控制点（含首尾），Catmull-Rom 串起来刚好贴合圆弧拐角。</summary>
        const int SampleCount = 9;

        [MenuItem("Tools/CustomXR/浮桥/船只/样条线：生成/补齐缺失（保留已改）")]
        public static void BuildMissing() => Build(false);

        [MenuItem("Tools/CustomXR/浮桥/船只/样条线：重置全部为编排路径（覆盖手改）")]
        public static void RebuildAll() => Build(true);

        static string Key(string group, string boat, int dup) => group + "|" + boat + "|" + dup;

        static string ShortGroup(string group)
        {
            if (string.IsNullOrEmpty(group)) return "Group";
            int i = group.LastIndexOf('/');
            return i >= 0 && i + 1 < group.Length ? group.Substring(i + 1) : group;
        }

        static void Build(bool overwrite)
        {
            var asset = AssetDatabase.LoadAssetAtPath<TextAsset>(PlanPath);
            if (asset == null)
            {
                Debug.LogError("[BoatSplineBuilder] 找不到 " + PlanPath);
                return;
            }
            var plan = JsonUtility.FromJson<PuqiaoBoatChoreography.Plan>(asset.text);
            if (plan == null || plan.phases == null)
            {
                Debug.LogError("[BoatSplineBuilder] 编排表解析失败");
                return;
            }

            var container = GameObject.Find(ContainerName);
            if (container == null)
            {
                container = new GameObject(ContainerName);
                Undo.RegisterCreatedObjectUndo(container, "Create PuqiaoSplines");
            }

            var existing = new Dictionary<string, PuqiaoBoatSpline>();
            foreach (var sp in Object.FindObjectsByType<PuqiaoBoatSpline>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (sp == null) continue;
                existing[Key(sp.group, sp.boatName, sp.dupIndex)] = sp;
            }

            int created = 0, updated = 0, kept = 0, moved = 0;
            var sb = new StringBuilder();

            foreach (var ph in plan.phases)
            {
                if (ph == null || ph.boats == null) continue;
                foreach (var s in ph.boats)
                {
                    if (s == null) continue;
                    string k = Key(s.group, s.name, s.dupIndex);
                    PuqiaoBoatSpline sp;
                    if (!existing.TryGetValue(k, out sp) || sp == null)
                    {
                        var go = new GameObject("Spline_" + ShortGroup(s.group) + "_" + s.name + "_" + s.dupIndex);
                        go.transform.SetParent(container.transform, false);
                        Undo.RegisterCreatedObjectUndo(go, "Create Boat Spline");
                        sp = go.AddComponent<PuqiaoBoatSpline>();
                        sp.group = s.group;
                        sp.boatName = s.name;
                        sp.dupIndex = s.dupIndex;
                        sp.SetPoints(SamplePlanPath(s));
                        EditorUtility.SetDirty(sp);
                        existing[k] = sp;
                        created++;
                    }
                    else if (overwrite)
                    {
                        Undo.RecordObject(sp, "Reset Boat Spline");
                        sp.group = s.group;
                        sp.boatName = s.name;
                        sp.dupIndex = s.dupIndex;
                        sp.SetPoints(SamplePlanPath(s));
                        EditorUtility.SetDirty(sp);
                        updated++;
                    }
                    else
                    {
                        kept++;
                    }

                    if (sp != null && sp.transform.parent != container.transform)
                    {
                        Undo.SetTransformParent(sp.transform, container.transform, "Move Spline Under Container");
                        moved++;
                    }
                }
            }

            EditorUtility.SetDirty(container);
            // 场景标脏，提醒保存（样条线物体要随场景一起存盘）
            if (!Application.isPlaying)
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(container.scene);

            sb.AppendLine("[BoatSplineBuilder] 样条线生成完成：新建 " + created + "，重置 " + updated
                          + "，保留 " + kept + "，移入容器 " + moved + "（共 " + existing.Count + " 条）");
            sb.AppendLine("  生成位置：" + ContainerName + "/  （在 Scene 视图选中某条即可拖控制点）");
            Debug.Log(sb.ToString(), container);
        }

        /// <summary>把编排表的 L 形路径（含圆弧拐角）等距采样成控制点。</summary>
        static List<Vector3> SamplePlanPath(PuqiaoBoatChoreography.Step s)
        {
            var pts = new List<Vector3>(SampleCount);
            for (int i = 0; i < SampleCount; i++)
            {
                float u = i / (float)(SampleCount - 1);
                PuqiaoBoatChoreography.EvalPath(s, u, out Vector3 pos, out _);
                pts.Add(pos);
            }
            return pts;
        }
    }
}
