using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace CustomXR.EditorTools
{
    /// <summary>
    /// 一键打包：把 GJQ_Minguo 设为唯一启用场景，输出 APK 到项目根 Builds/。
    /// 构建进度与结果写到 .workbuddy/tmp/，方便外部脚本轮询（命令行 / MCP 都能看）。
    /// </summary>
    public static class GJQBuilder
    {
        const string MainScene = "Assets/CustomXR/Scenes/GJQ_Minguo.unity";
        const string ProgressFile = "../.workbuddy/tmp/build_progress.txt";
        const string ResultFile = "../.workbuddy/tmp/build_result.txt";

        static string Root => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

        [MenuItem("Build/① 打包 GJQ_Minguo APK", false, 1)]
        public static void BuildMenu()
        {
            BuildApk();
        }

        [MenuItem("Build/② 只切场景列表（不打包）", false, 2)]
        public static void FixScenesOnly()
        {
            ApplyScenes();
            Debug.Log("[Build] 场景列表已切换：" + MainScene + " 置顶，其余禁用");
        }

        static void ApplyScenes()
        {
            // 主场景放第一位（启动场景），模板场景保留条目但禁用，避免被打进包
            var list = new System.Collections.Generic.List<EditorBuildSettingsScene>();
            list.Add(new EditorBuildSettingsScene(MainScene, true));
            foreach (var s in EditorBuildSettings.scenes)
            {
                if (s.path == MainScene) continue;
                list.Add(new EditorBuildSettingsScene(s.path, false));
            }
            EditorBuildSettings.scenes = list.ToArray();
        }

        /// <summary>同步构建（会阻塞编辑器，调用方最好通过 delayCall 触发）。</summary>
        public static void BuildApk()
        {
            var log = new StringBuilder();
            var prevScenes = EditorBuildSettings.scenes;
            try
            {
                if (EditorApplication.isPlaying) EditorApplication.isPlaying = false;
                AssetDatabase.SaveAssets();

                ApplyScenes();
                AssetDatabase.SaveAssets();

                var outDir = Path.Combine(Root, "Builds");
                Directory.CreateDirectory(outDir);
                var stamp = DateTime.Now.ToString("yyyyMMdd_HHmm");
                var apk = Path.Combine(outDir, "GJQ_Minguo_" + stamp + ".apk");

                var opts = new BuildPlayerOptions
                {
                    scenes = new[] { MainScene },
                    locationPathName = apk,
                    target = BuildTarget.Android,
                    targetGroup = BuildTargetGroup.Android,
                    options = BuildOptions.None      // 非 Development：性能最接近真实，Debug.Log 仍进 logcat
                };

                Write(ProgressFile, "START " + DateTime.Now.ToString("HH:mm:ss") + " -> " + apk);
                log.AppendLine("[Build] target=" + EditorUserBuildSettings.activeBuildTarget +
                               " backend=" + PlayerSettings.GetScriptingBackend(BuildTargetGroup.Android) +
                               " arch=" + PlayerSettings.Android.targetArchitectures +
                               " scenes=" + string.Join(",", opts.scenes));

                var report = BuildPipeline.BuildPlayer(opts);

                var s = report.summary;
                log.AppendLine("result=" + s.result);
                log.AppendLine("size=" + (s.totalSize / 1024f / 1024f).ToString("F1") + " MB");
                log.AppendLine("time=" + s.totalTime);
                log.AppendLine("errors=" + s.totalErrors + " warnings=" + s.totalWarnings);
                for (int i = 0; i < report.steps.Length; i++)
                    foreach (var m in report.steps[i].messages)
                        if (m.type == LogType.Error || m.type == LogType.Exception)
                            log.AppendLine("  [" + report.steps[i].name + "] " + m.content);

                var ok = s.result == BuildResult.Succeeded;
                log.AppendLine(ok ? "SUCCESS " + apk : "FAILED");
                Write(ResultFile, log.ToString());
                Write(ProgressFile, ok ? "DONE" : "ERROR");
                Debug.Log("[Build] " + (ok ? "成功 " : "失败 ") + apk);
            }
            catch (Exception e)
            {
                log.AppendLine("EXCEPTION " + e);
                Write(ResultFile, log.ToString());
                Write(ProgressFile, "ERROR");
                Debug.LogError("[Build] 异常：" + e.Message);
            }
            finally
            {
                EditorBuildSettings.scenes = prevScenes;   // 还原别人的场景列表，不污染工程配置
                AssetDatabase.SaveAssets();
            }
        }

        static void Write(string relative, string text)
        {
            try
            {
                var p = Path.GetFullPath(Path.Combine(Application.dataPath, relative));
                Directory.CreateDirectory(Path.GetDirectoryName(p));
                File.WriteAllText(p, text);
            }
            catch (Exception e) { Debug.LogWarning("[Build] 写日志失败 " + e.Message); }
        }
    }
}
