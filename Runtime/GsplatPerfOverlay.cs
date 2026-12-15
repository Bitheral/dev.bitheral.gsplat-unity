// Copyright (c) 2026 Yize Wu
// SPDX-License-Identifier: MIT

using UnityEngine;
#if GSPLAT_ENABLE_URP
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
#endif

namespace Gsplat
{
    /// <summary>
    /// On-device test overlay: shows frame, thread and GPU times and toggles the performance-related Gsplat settings
    /// at runtime, so one build can compare them. GPU time needs Player Settings > Frame Timing Stats.
    /// In the editor, toggles change the GsplatSettings asset and stay changed after Play mode.
    /// </summary>
    [AddComponentMenu("Gsplat/Gsplat Perf Overlay")]
    public class GsplatPerfOverlay : MonoBehaviour
    {
        [Tooltip("Renderers whose SH Degree the overlay changes. Empty: every GsplatRenderer in the scene at Start.")]
        public GsplatRenderer[] Renderers;

        readonly FrameTiming[] m_timings = new FrameTiming[1];
        float m_frameMs; // start to end of a frame, including all waiting: 1000 / fps
        float m_gpuMs;
        float m_mainMs;
        float m_presentWaitMs;
        float m_renderThreadMs;

        void Start()
        {
            // Include inactive objects: the AR scene keeps its splat inactive until it is placed.
            if (Renderers == null || Renderers.Length == 0)
                Renderers = FindObjectsByType<GsplatRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        }

        // Exponential average over roughly the last second, so readings settle a few seconds after a change.
        static float Smooth(float average, double sample) => Mathf.Lerp(average, (float)sample, 0.05f);

        void Update()
        {
            FrameTimingManager.CaptureFrameTimings();
            if (FrameTimingManager.GetLatestTimings(1, m_timings) == 0)
                return;
            var timing = m_timings[0];
            m_frameMs = Smooth(m_frameMs, timing.cpuFrameTime);
            m_gpuMs = Smooth(m_gpuMs, timing.gpuFrameTime);
#if UNITY_2022_1_OR_NEWER
            m_mainMs = Smooth(m_mainMs, timing.cpuMainThreadFrameTime);
            m_presentWaitMs = Smooth(m_presentWaitMs, timing.cpuMainThreadPresentWaitTime);
            m_renderThreadMs = Smooth(m_renderThreadMs, timing.cpuRenderThreadFrameTime);
#endif
        }

        void OnGUI()
        {
            // Scale for high-density screens, so the controls stay finger-sized.
            float scale = Mathf.Max(1f, Screen.dpi / 160f);
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            GUILayout.BeginArea(new Rect(10, 10, 300, 400), GUI.skin.box);

            uint splats = 0;
            foreach (var r in Renderers)
                if (r && r.isActiveAndEnabled)
                    splats += r.SplatCount;
            GUILayout.Label($"Frame {m_frameMs:F1} ms ({1000f / Mathf.Max(m_frameMs, 0.1f):F0} fps)   GPU {m_gpuMs:F1} ms");
#if UNITY_2022_1_OR_NEWER
            // A long wait means the CPU is idle waiting on the GPU; long thread times without it mean CPU-bound.
            GUILayout.Label($"Main {m_mainMs:F1} ms (wait {m_presentWaitMs:F1})   Render {m_renderThreadMs:F1} ms");
#endif
            GUILayout.Label($"{splats:N0} splats");

            var settings = GsplatSettings.Instance;
            settings.Use16BitSortKeys = GUILayout.Toggle(settings.Use16BitSortKeys, " 16-bit sort keys");
            settings.ProjectionPrepass = GUILayout.Toggle(settings.ProjectionPrepass, " Projection prepass");

            GUILayout.BeginHorizontal();
            GUILayout.Label("SH degree");
            for (int degree = 0; degree <= 4; degree++)
                if (GUILayout.Button(degree.ToString()))
                    foreach (var r in Renderers)
                        if (r)
                            r.SHDegree = degree;
            GUILayout.EndHorizontal();

            // Shrinks every splat's quad: less overdraw, so it helps when fill rate is the bottleneck.
            if (Renderers.Length > 0 && Renderers[0])
            {
                float downscale = Renderers[0].SplatDownscaleFactor;
                GUILayout.Label($"Splat downscale {downscale:F2}");
                float next = Mathf.Round(GUILayout.HorizontalSlider(downscale, 0f, 1f) * 20f) / 20f;
                if (next != downscale)
                    foreach (var r in Renderers)
                        if (r)
                            r.SplatDownscaleFactor = next;
            }

#if GSPLAT_ENABLE_URP
            if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)
            {
                GUILayout.Label($"Render scale {urp.renderScale:F2}");
                urp.renderScale = Mathf.Round(GUILayout.HorizontalSlider(urp.renderScale, 0.5f, 1f) * 20f) / 20f;
            }
#endif

            GUILayout.EndArea();
        }
    }
}
