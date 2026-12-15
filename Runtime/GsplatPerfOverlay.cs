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
    /// On-device test overlay: shows CPU and GPU frame time and toggles the performance-related Gsplat settings at
    /// runtime, so one build can compare them. GPU time needs Player Settings > Frame Timing Stats.
    /// In the editor, toggles change the GsplatSettings asset and stay changed after Play mode.
    /// </summary>
    [AddComponentMenu("Gsplat/Gsplat Perf Overlay")]
    public class GsplatPerfOverlay : MonoBehaviour
    {
        [Tooltip("Renderers whose SH Degree the overlay changes. Empty: every GsplatRenderer in the scene at Start.")]
        public GsplatRenderer[] Renderers;

        readonly FrameTiming[] m_timings = new FrameTiming[1];
        float m_cpuMs;
        float m_gpuMs;

        void Start()
        {
            if (Renderers == null || Renderers.Length == 0)
                Renderers = FindObjectsByType<GsplatRenderer>(FindObjectsSortMode.None);
        }

        void Update()
        {
            FrameTimingManager.CaptureFrameTimings();
            if (FrameTimingManager.GetLatestTimings(1, m_timings) == 0)
                return;
            // Exponential average over roughly the last second, so readings settle a few seconds after a change.
            m_cpuMs = Mathf.Lerp(m_cpuMs, (float)m_timings[0].cpuFrameTime, 0.05f);
            m_gpuMs = Mathf.Lerp(m_gpuMs, (float)m_timings[0].gpuFrameTime, 0.05f);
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
            GUILayout.Label($"GPU {m_gpuMs:F1} ms   CPU {m_cpuMs:F1} ms");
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
