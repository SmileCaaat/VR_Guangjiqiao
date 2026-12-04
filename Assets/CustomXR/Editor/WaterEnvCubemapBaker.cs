using System;
using UnityEditor;
using UnityEngine;

namespace CustomXR.EditorTools
{
    /// <summary>
    /// 烘焙水面使用的环境反射 Cubemap。
    ///
    /// 水面现在用一张固定的 cubemap 做反射（而不是实时平面反射），
    /// 好处是倒影不会随相机平移而滑动、VR 双目一致、运行时零开销；
    /// 代价是场景改动（挪房子、改地形、换天空盒）之后需要重新烘焙一次。
    /// </summary>
    public static class WaterEnvCubemapBaker
    {
        private const string CubePath = "Assets/CustomXR/Water/GJQ1_EnvCube.cubemap";
        private const string MatPath = "Assets/BretwaldaGames/ChineseCityPack/Water/Water/Materials/WaterProDaytime.mat";
        private const int Resolution = 256;
        private const float HeightAboveWater = 5f;

        [MenuItem("Tools/Chinese City Pack/Bake Water Environment Cubemap", false, 20)]
        public static void Bake()
        {
            MonoBehaviour water = FindWater();
            if (water == null)
            {
                EditorUtility.DisplayDialog("水面环境反射", "当前场景里没找到挂着 Water 组件的物体。", "好");
                return;
            }

            // 以主相机（也就是玩家出生点）的水平位置为中心，抬到水面上方，视野里能同时收进桥、房屋与天空
            Vector3 center = water.transform.position;
            Camera mainCam = Camera.main;
            if (mainCam != null)
            {
                center.x = mainCam.transform.position.x;
                center.z = mainCam.transform.position.z;
            }
            center.y += HeightAboveWater;

            GameObject go = new GameObject("__WaterEnvCubeCam", typeof(Camera));
            go.hideFlags = HideFlags.HideAndDontSave;

            Cubemap cube = null;
            try
            {
                // URP 下手动渲染的相机必须带 UniversalAdditionalCameraData，否则只会渲染出天空盒
                Type urpCamData = Type.GetType(
                    "UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime");
                if (urpCamData != null)
                {
                    go.AddComponent(urpCamData);
                }

                Camera cam = go.GetComponent<Camera>();
                cam.cullingMask = ~(1 << 4);            // 排除 Water 层，避免把水面自己拍进去
                cam.clearFlags = CameraClearFlags.Skybox;
                cam.fieldOfView = 90f;
                cam.nearClipPlane = 0.3f;
                cam.farClipPlane = 3000f;
                cam.allowHDR = false;
                cam.enabled = false;

                go.transform.position = center;

                cube = new Cubemap(Resolution, TextureFormat.RGBA32, true);
                if (!cam.RenderToCubemap(cube))
                {
                    EditorUtility.DisplayDialog("水面环境反射", "Cubemap 渲染失败，请检查是否在 Play 模式下调用。", "好");
                    return;
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }

            if (!AssetDatabase.IsValidFolder("Assets/CustomXR/Water"))
            {
                AssetDatabase.CreateFolder("Assets/CustomXR", "Water");
            }

            Cubemap existing = AssetDatabase.LoadAssetAtPath<Cubemap>(CubePath);
            if (existing != null)
            {
                EditorUtility.CopySerialized(cube, existing);
                EditorUtility.SetDirty(existing);
            }
            else
            {
                AssetDatabase.CreateAsset(cube, CubePath);
            }
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            Material mat = AssetDatabase.LoadAssetAtPath<Material>(MatPath);
            if (mat != null && mat.HasProperty("_EnvCube"))
            {
                mat.SetTexture("_EnvCube", AssetDatabase.LoadAssetAtPath<Cubemap>(CubePath));
                EditorUtility.SetDirty(mat);
                AssetDatabase.SaveAssets();
            }

            Debug.Log("[WaterEnvCubemap] 已烘焙环境反射 cubemap：" + CubePath + "  采样中心=" + center.ToString("F1"));
        }

        private static MonoBehaviour FindWater()
        {
            foreach (MonoBehaviour mb in UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
            {
                if (mb != null && mb.GetType().Name == "Water")
                {
                    return mb;
                }
            }
            return null;
        }
    }
}
