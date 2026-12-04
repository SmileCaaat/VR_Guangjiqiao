using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace CustomXR.Interactions.EditorTools
{
    /// <summary>
    /// 把 YUCHUAN1 / YUCHUAN2 / FUQIAO/FUCHUAN 下所有船只的位姿导出为 JSON。
    /// 菜单：Tools/CustomXR/浮桥/记录全部船只位姿
    /// 输出：Puqiao/Data/BoatLayout_Current.json + Data/Snapshots/BoatLayout_时间戳.json
    /// </summary>
    public static class BoatPoseRecorder
    {
        const string DataFolder = "/CustomXR/Interactions/Puqiao/Data";
        const string CurrentName = "BoatLayout_Current.json";

        static readonly string[] Roots =
        {
            "Guangjiqiao/YUCHUAN1",
            "Guangjiqiao/YUCHUAN2",
            "Guangjiqiao/FUQIAO/FUCHUAN",
        };

        [MenuItem("Tools/CustomXR/浮桥/记录全部船只位姿（YUCHUAN1+2+FUCHUAN）")]
        public static void RecordAll()
        {
            Record(CurrentName);
        }

        [MenuItem("Tools/CustomXR/浮桥/船只/记录为「并拢态」（Closed）")]
        public static void RecordClosed()
        {
            Record("BoatLayout_Closed.json");
        }

        [MenuItem("Tools/CustomXR/浮桥/船只/记录为「散开态」（Open）")]
        public static void RecordOpen()
        {
            Record("BoatLayout_Open.json");
        }

        /// <summary>把当前场景里三组船的位姿写成 JSON（工具内部用，fileName 相对 Data 目录）。</summary>
        public static void Record(string fileName)
        {
            if (EditorApplication.isPlaying &&
                !EditorUtility.DisplayDialog("记录船只位姿", "当前处于 Play 模式，记录到的会是运行中的位置。继续？", "继续", "取消"))
            {
                return;
            }

            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            int groupCount = 0;
            int total = 0;

            sb.Append("{\n");
            sb.Append("  \"recordedAt\": \"").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append("\",\n");
            sb.Append("  \"scene\": \"").Append(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name).Append("\",\n");
            sb.Append("  \"note\": \"wp/we = 世界坐标与欧拉角；lp/le/ls = 相对所属分组的本地值；sibling 为分组内同级序号（重名对象靠它区分）；halfRight/halfFwd/topY 为渲染包围盒在船体坐标系下的半宽、半长与顶面高度\",\n");
            sb.Append("  \"groups\": [\n");

            foreach (string path in Roots)
            {
                GameObject root = GameObject.Find(path);
                if (root == null)
                {
                    Debug.LogWarning("[BoatPoseRecorder] 场景里找不到 " + path);
                    continue;
                }

                Transform rt = root.transform;
                var lines = new List<string>();
                var seen = new Dictionary<string, int>();
                int idx = -1;

                foreach (Transform t in rt)
                {
                    idx++;
                    if (!t.name.StartsWith("Boat")) continue;

                    Bounds b;
                    bool hasBounds = TryBounds(t, out b);

                    float halfRight = 0f;
                    float halfFwd = 0f;
                    float topY = hasBounds ? b.max.y : t.position.y;

                    if (hasBounds)
                    {
                        Vector3 c = b.center;
                        Vector3 right = t.right;
                        Vector3 fwd = t.forward;
                        for (int k = 0; k < 8; k++)
                        {
                            Vector3 corner = c + new Vector3(
                                ((k & 1) == 0 ? -1f : 1f) * b.extents.x,
                                ((k & 2) == 0 ? -1f : 1f) * b.extents.y,
                                ((k & 4) == 0 ? -1f : 1f) * b.extents.z);
                            Vector3 d = corner - c;
                            halfRight = Mathf.Max(halfRight, Mathf.Abs(Vector3.Dot(d, right)));
                            halfFwd = Mathf.Max(halfFwd, Mathf.Abs(Vector3.Dot(d, fwd)));
                        }
                    }

                    if (!seen.ContainsKey(t.name)) seen[t.name] = 0;
                    seen[t.name]++;

                    lines.Add("    { \"sibling\": " + idx
                        + ", \"name\": \"" + t.name + "\""
                        + ", \"dupIndex\": " + seen[t.name]
                        + ", \"id\": " + t.GetInstanceID()
                        + ", \"active\": " + (t.gameObject.activeSelf ? "true" : "false")
                        + ", \"wp\": " + V3(t.position, inv)
                        + ", \"we\": " + V3(t.eulerAngles, inv)
                        + ", \"yaw\": " + F(t.eulerAngles.y, inv)
                        + ", \"lp\": " + V3(t.localPosition, inv)
                        + ", \"le\": " + V3(t.localEulerAngles, inv)
                        + ", \"ls\": " + V3(t.localScale, inv)
                        + ", \"halfRight\": " + F(halfRight, inv)
                        + ", \"halfFwd\": " + F(halfFwd, inv)
                        + ", \"topY\": " + F(topY, inv)
                        + " }");
                }

                total += lines.Count;
                if (groupCount > 0) sb.Append(",\n");

                sb.Append("    {\n");
                sb.Append("      \"root\": \"").Append(path).Append("\",\n");
                sb.Append("      \"rootWp\": ").Append(V3(rt.position, inv)).Append(",\n");
                sb.Append("      \"rootWe\": ").Append(V3(rt.eulerAngles, inv)).Append(",\n");
                sb.Append("      \"lossyScale\": ").Append(F(rt.lossyScale.x, inv)).Append(",\n");
                sb.Append("      \"count\": ").Append(lines.Count).Append(",\n");
                sb.Append("      \"boats\": [\n").Append(string.Join(",\n", lines.ToArray())).Append("\n      ]\n");
                sb.Append("    }");

                groupCount++;
            }

            sb.Append("\n  ],\n");
            sb.Append("  \"total\": ").Append(total).Append("\n}\n");

            string absRoot = Application.dataPath + DataFolder;
            string snapDir = Path.Combine(absRoot, "Snapshots");
            Directory.CreateDirectory(snapDir);

            string currentPath = Path.Combine(absRoot, fileName);
            string snapshotPath = Path.Combine(snapDir,
                Path.GetFileNameWithoutExtension(fileName) + "_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".json");
            var utf8 = new UTF8Encoding(false);
            File.WriteAllText(currentPath, sb.ToString(), utf8);
            File.WriteAllText(snapshotPath, sb.ToString(), utf8);

            AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);

            string assetPath = "Assets" + DataFolder + "/" + fileName;
            var ta = AssetDatabase.LoadAssetAtPath<TextAsset>(assetPath);
            if (ta != null) EditorGUIUtility.PingObject(ta);

            Debug.Log("[BoatPoseRecorder] 已记录 " + groupCount + " 组 / " + total + " 条船 -> " + assetPath
                      + "  (快照: Snapshots/" + Path.GetFileName(snapshotPath) + ")");
        }

        static bool TryBounds(Transform t, out Bounds bounds)
        {
            bounds = new Bounds(t.position, Vector3.zero);
            bool has = false;
            var rends = t.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < rends.Length; i++)
            {
                var r = rends[i];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (!has) { bounds = r.bounds; has = true; }
                else bounds.Encapsulate(r.bounds);
            }
            return has;
        }

        static string F(float v, CultureInfo inv)
        {
            return v.ToString("F4", inv);
        }

        static string V3(Vector3 v, CultureInfo inv)
        {
            return "[" + F(v.x, inv) + "," + F(v.y, inv) + "," + F(v.z, inv) + "]";
        }
    }
}
