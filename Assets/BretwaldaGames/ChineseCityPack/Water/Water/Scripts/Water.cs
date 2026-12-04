using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace UnityStandardAssets.Water
{
    [ExecuteInEditMode] // Make water live-update even when not in play mode
    public class Water : MonoBehaviour
    {
        public enum WaterMode
        {
            Simple = 0,
            Reflective = 1,
            Refractive = 2,
        };


        public WaterMode waterMode = WaterMode.Refractive;
        public bool disablePixelLights = true;
        public int textureSize = 256;
        public float clipPlaneOffset = 0.07f;
        public LayerMask reflectLayers = -1;
        public LayerMask refractLayers = -1;

        [Header("SRP / VR 兼容")]
        [Tooltip("使用固定的环境立方体贴图（Cubemap）做反射，而不是实时平面反射。\n开启后倒影不随视角移动而漂移，VR 双目一致，且完全没有额外渲染开销。")]
        public bool useEnvironmentReflection = true;

        [Tooltip("URP 等 SRP 管线下是否渲染实时平面反射贴图。\n仅在 useEnvironmentReflection = false 时生效。")]
        public bool allowRealtimeReflection = true;

        [Tooltip("两次反射渲染的最小间隔（秒）。0 = 每帧更新。VR 中建议 0（否则倒影会滞后）。")]
        public float renderInterval = 0f;

        [Tooltip("编辑器未运行时的刷新间隔（秒），防止场景视图因为额外一次全场景绘制而卡顿。")]
        public float editModeInterval = 2.0f;

        [Tooltip("用斜截近平面把水面以下的内容裁掉。\n开启后天空盒可能被裁切变灰，且水面以下没有几何体时没有必要。")]
        public bool useObliqueClipPlane = false;


        private Dictionary<Camera, Camera> m_ReflectionCameras = new Dictionary<Camera, Camera>(); // Camera -> Camera table
        private Dictionary<Camera, Camera> m_RefractionCameras = new Dictionary<Camera, Camera>(); // Camera -> Camera table
        private RenderTexture m_ReflectionTexture;
        private RenderTexture m_RefractionTexture;
        private WaterMode m_HardwareWaterSupport = WaterMode.Refractive;
        private int m_OldReflectionTextureSize;
        private int m_OldRefractionTextureSize;
        private static bool s_InsideWater;

        // SRP 路径下的延迟渲染状态：OnWillRenderObject 里只登记请求，真正的
        // Camera.Render() 放到 LateUpdate（渲染循环之外）执行。
        private bool m_RenderRequested;
        private Camera m_RequestingCamera;
        private float m_LastRenderTime = -999f;

        /// <summary>当前是否运行在 SRP（URP/HDRP）之下。</summary>
        private static bool IsSrpActive
        {
            get { return GraphicsSettings.currentRenderPipeline != null; }
        }


        // This is called when it's known that the object will be rendered by some
        // camera. We render reflections / refractions and do other updates here.
        // Because the script executes in edit mode, reflections for the scene view
        // camera will just work!
        public void OnWillRenderObject()
        {
            if (!enabled || !GetComponent<Renderer>() || !GetComponent<Renderer>().sharedMaterial ||
                !GetComponent<Renderer>().enabled)
            {
                return;
            }

            Camera cam = Camera.current;
            if (!cam)
            {
                return;
            }

            WaterMode mode = GetEffectiveMode();
            ApplyWaterKeywords(mode);

            // SRP（URP/HDRP）下禁止在渲染回调里嵌套 Camera.Render()，否则会抛
            // InvalidOperationException: Type UniversalCameraData has already been created.
            // 这里只登记请求，真正的贴图渲染交给 LateUpdate（渲染循环之外）。
            if (IsSrpActive)
            {
                m_RenderRequested = true;
                m_RequestingCamera = cam;
                return;
            }

            // Safeguard from recursive water reflections.
            if (s_InsideWater)
            {
                return;
            }
            s_InsideWater = true;
            try
            {
                RenderWaterTextures(cam, mode);
            }
            finally
            {
                s_InsideWater = false;
            }
        }


        // SRP 专用：在渲染循环之外（LateUpdate）渲染反射/折射相机。
        // 此时 Camera.Render() 是合法的，URP 会为它单独走一次渲染。
        void LateUpdate()
        {
            if (!IsSrpActive)
            {
                return; // Built-in 管线已在 OnWillRenderObject 里同步渲染
            }

            if (!m_RenderRequested)
            {
                return; // 水面本帧不可见，无需刷新
            }
            m_RenderRequested = false;

            if (!enabled || !allowRealtimeReflection)
            {
                return;
            }

            float interval = Application.isPlaying ? renderInterval : Mathf.Max(editModeInterval, 0f);
            if (interval > 0f && Time.realtimeSinceStartup - m_LastRenderTime < interval)
            {
                return;
            }

            Camera cam = m_RequestingCamera;
            if (cam == null)
            {
                cam = Camera.main;
            }
            if (cam == null || s_InsideWater)
            {
                return;
            }

            WaterMode mode = GetEffectiveMode();
            if (mode == WaterMode.Simple)
            {
                return;
            }

            m_LastRenderTime = Time.realtimeSinceStartup;
            s_InsideWater = true;
            try
            {
                RenderWaterTextures(cam, mode);
            }
            finally
            {
                s_InsideWater = false;
            }
        }


        /// <summary>
        /// 渲染反射/折射贴图并写回材质。Built-in 与 SRP 共用，调用方负责 s_InsideWater 保护。
        /// </summary>
        void RenderWaterTextures(Camera cam, WaterMode mode)
        {
            if (mode == WaterMode.Simple)
            {
                return;
            }

            // 环境反射模式下所有倒影都来自材质上的固定 cubemap，不需要渲染任何贴图
            if (useEnvironmentReflection)
            {
                return;
            }

            Renderer selfRenderer = GetComponent<Renderer>();
            if (selfRenderer == null || selfRenderer.sharedMaterial == null)
            {
                return;
            }

            Camera reflectionCamera, refractionCamera;
            CreateWaterObjects(cam, out reflectionCamera, out refractionCamera);

            // find out the reflection plane: position and normal in world space
            Vector3 pos = transform.position;
            Vector3 normal = transform.up;

            // Optionally disable pixel lights for reflection/refraction
            int oldPixelLightCount = QualitySettings.pixelLightCount;
            if (disablePixelLights)
            {
                QualitySettings.pixelLightCount = 0;
            }

            try
            {
                UpdateCameraModes(cam, reflectionCamera);
                UpdateCameraModes(cam, refractionCamera);

                // Render reflection if needed
                if (mode >= WaterMode.Reflective && reflectionCamera != null)
                {
                    // Reflect camera around reflection plane
                    float d = -Vector3.Dot(normal, pos) - clipPlaneOffset;
                    Vector4 reflectionPlane = new Vector4(normal.x, normal.y, normal.z, d);

                    Matrix4x4 reflection = Matrix4x4.zero;
                    CalculateReflectionMatrix(ref reflection, reflectionPlane);
                    Vector3 oldpos = cam.transform.position;
                    Vector3 newpos = reflection.MultiplyPoint(oldpos);
                    reflectionCamera.worldToCameraMatrix = cam.worldToCameraMatrix * reflection;

                    // Setup oblique projection matrix so that near plane is our reflection
                    // plane. This way we clip everything below/above it for free.
                    // 注意：斜截投影会把远平面扭曲，天空盒常常被裁成纯色，所以默认关闭。
                    if (useObliqueClipPlane)
                    {
                        Vector4 clipPlane = CameraSpacePlane(reflectionCamera, pos, normal, 1.0f);
                        reflectionCamera.projectionMatrix = cam.CalculateObliqueMatrix(clipPlane);
                    }
                    else
                    {
                        reflectionCamera.projectionMatrix = cam.projectionMatrix;
                    }

                    // Set custom culling matrix from the current camera
                    reflectionCamera.cullingMatrix = cam.projectionMatrix * cam.worldToCameraMatrix;

                    reflectionCamera.cullingMask = ~(1 << 4) & reflectLayers.value; // never render water layer
                    reflectionCamera.targetTexture = m_ReflectionTexture;
                    bool oldCulling = GL.invertCulling;
                    GL.invertCulling = !oldCulling;
                    reflectionCamera.transform.position = newpos;
                    Vector3 euler = cam.transform.eulerAngles;
                    reflectionCamera.transform.eulerAngles = new Vector3(-euler.x, euler.y, euler.z);
                    reflectionCamera.Render();
                    reflectionCamera.transform.position = oldpos;
                    GL.invertCulling = oldCulling;
                    selfRenderer.sharedMaterial.SetTexture("_ReflectionTex", m_ReflectionTexture);
                }

                // Render refraction
                if (mode >= WaterMode.Refractive && refractionCamera != null)
                {
                    refractionCamera.worldToCameraMatrix = cam.worldToCameraMatrix;

                    // Setup oblique projection matrix so that near plane is our reflection
                    // plane. This way we clip everything below/above it for free.
                    Vector4 clipPlane = CameraSpacePlane(refractionCamera, pos, normal, -1.0f);
                    refractionCamera.projectionMatrix = cam.CalculateObliqueMatrix(clipPlane);

                    // Set custom culling matrix from the current camera
                    refractionCamera.cullingMatrix = cam.projectionMatrix * cam.worldToCameraMatrix;

                    refractionCamera.cullingMask = ~(1 << 4) & refractLayers.value; // never render water layer
                    refractionCamera.targetTexture = m_RefractionTexture;
                    refractionCamera.transform.position = cam.transform.position;
                    refractionCamera.transform.rotation = cam.transform.rotation;
                    refractionCamera.Render();
                    selfRenderer.sharedMaterial.SetTexture("_RefractionTex", m_RefractionTexture);
                }
            }
            finally
            {
                // Restore pixel light count
                if (disablePixelLights)
                {
                    QualitySettings.pixelLightCount = oldPixelLightCount;
                }
            }
        }


        // Setup shader keywords based on water mode
        void ApplyWaterKeywords(WaterMode mode)
        {
            // 让材质跟随脚本开关：关掉实时反射时退回固定环境 cubemap，
            // 否则 shader 会去采样一张根本不存在的反射贴图。
            Renderer selfRenderer = GetComponent<Renderer>();
            if (selfRenderer != null && selfRenderer.sharedMaterial != null &&
                selfRenderer.sharedMaterial.HasProperty("_UsePlanarReflection"))
            {
                bool wantPlanar = !useEnvironmentReflection && allowRealtimeReflection && mode != WaterMode.Simple;
                float want = wantPlanar ? 1f : 0f;
                // 只在值变化时写，避免每帧把材质标记为 dirty
                if (!Mathf.Approximately(selfRenderer.sharedMaterial.GetFloat("_UsePlanarReflection"), want))
                {
                    selfRenderer.sharedMaterial.SetFloat("_UsePlanarReflection", want);
                }
            }

            switch (mode)
            {
                case WaterMode.Simple:
                    Shader.EnableKeyword("WATER_SIMPLE");
                    Shader.DisableKeyword("WATER_REFLECTIVE");
                    Shader.DisableKeyword("WATER_REFRACTIVE");
                    break;
                case WaterMode.Reflective:
                    Shader.DisableKeyword("WATER_SIMPLE");
                    Shader.EnableKeyword("WATER_REFLECTIVE");
                    Shader.DisableKeyword("WATER_REFRACTIVE");
                    break;
                case WaterMode.Refractive:
                    Shader.DisableKeyword("WATER_SIMPLE");
                    Shader.DisableKeyword("WATER_REFLECTIVE");
                    Shader.EnableKeyword("WATER_REFRACTIVE");
                    break;
            }
        }


        // Cleanup all the objects we possibly have created
        void OnDisable()
        {
            if (m_ReflectionTexture)
            {
                DestroyImmediate(m_ReflectionTexture);
                m_ReflectionTexture = null;
            }
            if (m_RefractionTexture)
            {
                DestroyImmediate(m_RefractionTexture);
                m_RefractionTexture = null;
            }
            foreach (var kvp in m_ReflectionCameras)
            {
                DestroyImmediate((kvp.Value).gameObject);
            }
            m_ReflectionCameras.Clear();
            foreach (var kvp in m_RefractionCameras)
            {
                DestroyImmediate((kvp.Value).gameObject);
            }
            m_RefractionCameras.Clear();
        }


        // This just sets up some matrices in the material; for really
        // old cards to make water texture scroll.
        void Update()
        {
            if (!GetComponent<Renderer>())
            {
                return;
            }
            Material mat = GetComponent<Renderer>().sharedMaterial;
            if (!mat)
            {
                return;
            }

            if (!mat.HasProperty("WaveSpeed") || !mat.HasProperty("_WaveScale"))
            {
                return;
            }

            Vector4 waveSpeed = mat.GetVector("WaveSpeed");
            float waveScale = mat.GetFloat("_WaveScale");
            Vector4 waveScale4 = new Vector4(waveScale, waveScale, waveScale * 0.4f, waveScale * 0.45f);

            // Time since level load, and do intermediate calculations with doubles
            double t = Time.timeSinceLevelLoad / 20.0;
            Vector4 offsetClamped = new Vector4(
                (float)Math.IEEERemainder(waveSpeed.x * waveScale4.x * t, 1.0),
                (float)Math.IEEERemainder(waveSpeed.y * waveScale4.y * t, 1.0),
                (float)Math.IEEERemainder(waveSpeed.z * waveScale4.z * t, 1.0),
                (float)Math.IEEERemainder(waveSpeed.w * waveScale4.w * t, 1.0)
                );

            mat.SetVector("_WaveOffset", offsetClamped);
            mat.SetVector("_WaveScale4", waveScale4);
        }

        void UpdateCameraModes(Camera src, Camera dest)
        {
            if (dest == null)
            {
                return;
            }
            // set water camera to clear the same way as current camera
            dest.clearFlags = src.clearFlags;
            dest.backgroundColor = src.backgroundColor;
            if (src.clearFlags == CameraClearFlags.Skybox)
            {
                Skybox sky = src.GetComponent<Skybox>();
                Skybox mysky = dest.GetComponent<Skybox>();
                if (!sky || !sky.material)
                {
                    mysky.enabled = false;
                }
                else
                {
                    mysky.enabled = true;
                    mysky.material = sky.material;
                }
            }
            // update other values to match current camera.
            // even if we are supplying custom camera&projection matrices,
            // some of values are used elsewhere (e.g. skybox uses far plane)
            dest.farClipPlane = src.farClipPlane;
            dest.nearClipPlane = src.nearClipPlane;
            dest.orthographic = src.orthographic;
            dest.fieldOfView = src.fieldOfView;
            dest.aspect = src.aspect;
            dest.orthographicSize = src.orthographicSize;
        }


        // On-demand create any objects we need for water
        void CreateWaterObjects(Camera currentCamera, out Camera reflectionCamera, out Camera refractionCamera)
        {
            WaterMode mode = GetWaterMode();

            reflectionCamera = null;
            refractionCamera = null;

            if (mode >= WaterMode.Reflective)
            {
                // Reflection render texture
                if (!m_ReflectionTexture || m_OldReflectionTextureSize != textureSize)
                {
                    if (m_ReflectionTexture)
                    {
                        DestroyImmediate(m_ReflectionTexture);
                    }
                    m_ReflectionTexture = new RenderTexture(textureSize, textureSize, 16);
                    m_ReflectionTexture.name = "__WaterReflection" + GetInstanceID();
                    m_ReflectionTexture.isPowerOfTwo = true;
                    m_ReflectionTexture.hideFlags = HideFlags.DontSave;
                    m_OldReflectionTextureSize = textureSize;
                }

                // Camera for reflection
                m_ReflectionCameras.TryGetValue(currentCamera, out reflectionCamera);
                if (!reflectionCamera) // catch both not-in-dictionary and in-dictionary-but-deleted-GO
                {
                    GameObject go = new GameObject("Water Refl Camera id" + GetInstanceID() + " for " + currentCamera.GetInstanceID(), typeof(Camera), typeof(Skybox));
                    reflectionCamera = go.GetComponent<Camera>();
                    reflectionCamera.enabled = false;
                    // 反射贴图是单目的。SRP 下不允许设置 stereoTargetEye（会刷警告），
                    // 且 URP 的手动 Render 相机本身不会分配 XR pass，天然单目。
                    if (!IsSrpActive)
                    {
                        reflectionCamera.stereoTargetEye = StereoTargetEyeMask.None;
                    }
                    reflectionCamera.transform.position = transform.position;
                    reflectionCamera.transform.rotation = transform.rotation;
                    reflectionCamera.gameObject.AddComponent<FlareLayer>();
                    go.hideFlags = HideFlags.HideAndDontSave;
                    m_ReflectionCameras[currentCamera] = reflectionCamera;
                }
            }

            if (mode >= WaterMode.Refractive)
            {
                // Refraction render texture
                if (!m_RefractionTexture || m_OldRefractionTextureSize != textureSize)
                {
                    if (m_RefractionTexture)
                    {
                        DestroyImmediate(m_RefractionTexture);
                    }
                    m_RefractionTexture = new RenderTexture(textureSize, textureSize, 16);
                    m_RefractionTexture.name = "__WaterRefraction" + GetInstanceID();
                    m_RefractionTexture.isPowerOfTwo = true;
                    m_RefractionTexture.hideFlags = HideFlags.DontSave;
                    m_OldRefractionTextureSize = textureSize;
                }

                // Camera for refraction
                m_RefractionCameras.TryGetValue(currentCamera, out refractionCamera);
                if (!refractionCamera) // catch both not-in-dictionary and in-dictionary-but-deleted-GO
                {
                    GameObject go =
                        new GameObject("Water Refr Camera id" + GetInstanceID() + " for " + currentCamera.GetInstanceID(),
                            typeof(Camera), typeof(Skybox));
                    refractionCamera = go.GetComponent<Camera>();
                    refractionCamera.enabled = false;
                    if (!IsSrpActive)
                    {
                        refractionCamera.stereoTargetEye = StereoTargetEyeMask.None;
                    }
                    refractionCamera.transform.position = transform.position;
                    refractionCamera.transform.rotation = transform.rotation;
                    refractionCamera.gameObject.AddComponent<FlareLayer>();
                    go.hideFlags = HideFlags.HideAndDontSave;
                    m_RefractionCameras[currentCamera] = refractionCamera;
                }
            }
        }

        WaterMode GetWaterMode()
        {
            if (m_HardwareWaterSupport < waterMode)
            {
                return m_HardwareWaterSupport;
            }
            return waterMode;
        }

        /// <summary>综合了管线能力与用户开关的最终模式。</summary>
        WaterMode GetEffectiveMode()
        {
            // 环境反射模式：shader 用固定 cubemap 采样，不需要任何 RenderTexture，
            // 所以直接走 Reflective（只保留反射通道，不启用屏幕空间折射）。
            if (useEnvironmentReflection)
            {
                return WaterMode.Reflective;
            }

            m_HardwareWaterSupport = FindHardwareWaterSupport();
            WaterMode mode = GetWaterMode();

            // 关闭实时反射时，退化为不依赖任何 RenderTexture 的渐变着色
            if (IsSrpActive && !allowRealtimeReflection)
            {
                return WaterMode.Simple;
            }
            return mode;
        }

        WaterMode FindHardwareWaterSupport()
        {
            if (!GetComponent<Renderer>())
            {
                return WaterMode.Simple;
            }

            Material mat = GetComponent<Renderer>().sharedMaterial;
            if (!mat)
            {
                return WaterMode.Simple;
            }

            string mode = mat.GetTag("WATERMODE", false);
            if (mode == "Refractive")
            {
                return WaterMode.Refractive;
            }
            if (mode == "Reflective")
            {
                return WaterMode.Reflective;
            }

            return WaterMode.Simple;
        }

        // Given position/normal of the plane, calculates plane in camera space.
        Vector4 CameraSpacePlane(Camera cam, Vector3 pos, Vector3 normal, float sideSign)
        {
            Vector3 offsetPos = pos + normal * clipPlaneOffset;
            Matrix4x4 m = cam.worldToCameraMatrix;
            Vector3 cpos = m.MultiplyPoint(offsetPos);
            Vector3 cnormal = m.MultiplyVector(normal).normalized * sideSign;
            return new Vector4(cnormal.x, cnormal.y, cnormal.z, -Vector3.Dot(cpos, cnormal));
        }

        // Calculates reflection matrix around the given plane
        static void CalculateReflectionMatrix(ref Matrix4x4 reflectionMat, Vector4 plane)
        {
            reflectionMat.m00 = (1F - 2F * plane[0] * plane[0]);
            reflectionMat.m01 = (- 2F * plane[0] * plane[1]);
            reflectionMat.m02 = (- 2F * plane[0] * plane[2]);
            reflectionMat.m03 = (- 2F * plane[3] * plane[0]);

            reflectionMat.m10 = (- 2F * plane[1] * plane[0]);
            reflectionMat.m11 = (1F - 2F * plane[1] * plane[1]);
            reflectionMat.m12 = (- 2F * plane[1] * plane[2]);
            reflectionMat.m13 = (- 2F * plane[3] * plane[1]);

            reflectionMat.m20 = (- 2F * plane[2] * plane[0]);
            reflectionMat.m21 = (- 2F * plane[2] * plane[1]);
            reflectionMat.m22 = (1F - 2F * plane[2] * plane[2]);
            reflectionMat.m23 = (- 2F * plane[3] * plane[2]);

            reflectionMat.m30 = 0F;
            reflectionMat.m31 = 0F;
            reflectionMat.m32 = 0F;
            reflectionMat.m33 = 1F;
        }
    }
}
