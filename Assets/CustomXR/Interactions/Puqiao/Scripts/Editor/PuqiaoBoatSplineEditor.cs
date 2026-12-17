using UnityEditor;
using UnityEngine;

namespace CustomXR.Interactions
{
    /// <summary>
    /// <see cref="PuqiaoBoatSpline"/> 的 Inspector + Scene 视图控制点手柄：
    /// 选中场景里的样条线物体后，Scene 视图里每个控制点上都有移动手柄，直接拖就能改路径。
    /// </summary>
    [CustomEditor(typeof(PuqiaoBoatSpline))]
    public class PuqiaoBoatSplineEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            var sp = target as PuqiaoBoatSpline;
            if (sp == null) return;

            EditorGUILayout.Space();
            EditorGUILayout.HelpBox(
                "在 Scene 视图里拖动橙色小球即可修改这条船的路径。\n" +
                "绿圈 = 起点（并拢位），红圈 = 终点（散开位）。\n" +
                "开桥：沿曲线 起点→终点；合桥：沿同一条曲线 终点→起点 原路倒回。",
                MessageType.Info);
            EditorGUILayout.LabelField("路径长度", sp.Length.ToString("F2") + " m");
            EditorGUILayout.LabelField("控制点数", sp.PointCount.ToString());

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("反转方向（起终点对调）"))
            {
                Undo.RecordObject(sp, "Reverse Boat Spline");
                sp.Reverse();
                EditorUtility.SetDirty(sp);
            }
            if (GUILayout.Button("末尾追加控制点"))
            {
                Undo.RecordObject(sp, "Add Boat Spline Point");
                Vector3 last = sp.GetPoint(sp.PointCount - 1);
                Vector3 prev = sp.PointCount >= 2 ? sp.GetPoint(sp.PointCount - 2) : last;
                sp.AddPoint(last + (last - prev));
                EditorUtility.SetDirty(sp);
            }
            EditorGUILayout.EndHorizontal();
        }

        void OnSceneGUI()
        {
            var sp = target as PuqiaoBoatSpline;
            if (sp == null) return;

            int n = sp.PointCount;
            for (int i = 0; i < n; i++)
            {
                Vector3 p = sp.GetPoint(i);
                bool isStart = i == 0;
                bool isEnd = i == n - 1;

                Handles.color = isStart ? new Color(0.25f, 1f, 0.35f, 1f)
                    : isEnd ? new Color(1f, 0.3f, 0.3f, 1f)
                    : new Color(1f, 0.55f, 0.1f, 1f);
                float size = HandleUtility.GetHandleSize(p) * 0.12f;
                Handles.SphereHandleCap(0, p, Quaternion.identity, size, EventType.Repaint);

                EditorGUI.BeginChangeCheck();
                Vector3 np = Handles.PositionHandle(p, Quaternion.identity);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(sp, "Move Boat Spline Point");
                    sp.SetPoint(i, np);
                    EditorUtility.SetDirty(sp);
                }

                string label = (isStart ? "起 · " : isEnd ? "终 · " : "") + i;
                Handles.Label(p + Vector3.up * 0.7f, label);
            }
        }
    }
}
