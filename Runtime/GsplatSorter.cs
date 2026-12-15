// Copyright (c) 2025 Yize Wu
// Copyright (c) 2026 Keir Rice
// SPDX-License-Identifier: MIT

using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace Gsplat
{
    public interface IGsplat
    {
        public Transform transform { get; }
        public uint RemainingCount { get; }
        public ISorterResource SorterResource { get; }
        public bool isActiveAndEnabled { get; }
        public bool Valid { get; }
        public bool ComputeSortRequired { get; }
        public void ComputeDepth(CommandBuffer cmd, Matrix4x4 matrixMv);

        // Used by GsplatSorter to populate the global packed buffer.
        public GsplatResource GsplatResource { get; }
        public uint SplatCount { get; }
        public byte SHBands { get; }
    }

    public interface ISorterResource
    {
        public GraphicsBuffer OrderBuffer { get; }
        public GraphicsBuffer InputKeys { get; }
        public bool Initialized { get; set; }
        public void Dispose();
    }

    // some codes of this class originated from the GaussianSplatRenderSystem in aras-p/UnityGaussianSplatting by Aras Pranckevičius
    // https://github.com/aras-p/UnityGaussianSplatting/blob/main/package/Runtime/GaussianSplatRenderer.cs
    public class GsplatSorter
    {
        class Resource : ISorterResource
        {
            public GraphicsBuffer OrderBuffer { get; }

            public GraphicsBuffer InputKeys { get; private set; }
            public GsplatSortPass.SupportResources Resources { get; }
            public bool Initialized { get; set; }

            public Resource(uint count, GraphicsBuffer orderBuffer)
            {
                OrderBuffer = orderBuffer;
                InputKeys = new GraphicsBuffer(GraphicsBuffer.Target.Structured, (int)count, sizeof(uint));
                Resources = GsplatSortPass.SupportResources.Load(count);
                Initialized = false;
            }

            public void Dispose()
            {
                InputKeys?.Dispose();
                Resources.Dispose();
                InputKeys = null;
            }
        }

        public static GsplatSorter Instance => s_instance ??= new GsplatSorter();
        static GsplatSorter s_instance;

        CommandBuffer m_commandBuffer;
        readonly HashSet<IGsplat> m_gsplats = new();
        readonly HashSet<Camera> m_camerasInjected = new();
        readonly List<IGsplat> m_activeGsplats = new();
        readonly List<IGsplat> m_visibleGsplats = new(); // active and inside the camera frustum
        readonly List<IGsplat> m_sortGsplats = new(); // visible and sorting this frame
        readonly Plane[] m_frustumPlanes = new Plane[6];
        readonly HashSet<ulong> m_warnedUncompressed = new();
        GsplatSortPass m_sortPass;
        public const string k_passName = "SortGsplats";
        const string k_depthPassName = "Gsplat.ComputeDepth";
        const string k_radixSortPassName = "Gsplat.RadixSort";
        const string k_projectPassName = "Gsplat.Project";

        readonly GsplatGlobalRenderer m_globalRenderer = new();

        /// <summary>True when 2+ active renderers are being globally merged this frame.</summary>
        public bool GlobalRenderEnabled { get; private set; }

        public bool Valid => m_sortPass is { Valid: true };

        /// <summary>
        /// Whether renderers should write 16-bit depth keys. The global merge compares keys across renderers,
        /// which each quantize over their own depth range, so it keeps float keys.
        /// </summary>
        public bool Use16BitKeys => GsplatSettings.Instance.Use16BitSortKeys && !GlobalRenderEnabled;

        public void InitSorter(ComputeShader computeShader)
        {
            m_sortPass = computeShader ? new GsplatSortPass(computeShader) : null;
        }

        public void InitGlobal(GsplatGlobalMaterial globalMaterial)
        {
            m_globalRenderer.InitGlobal(globalMaterial);
        }

        public void RegisterGsplat(IGsplat gsplat)
        {
            if (m_gsplats.Count == 0)
            {
                if (!GraphicsSettings.currentRenderPipeline)
                    Camera.onPreCull += OnPreCullCamera;
            }

            m_gsplats.Add(gsplat);
            m_globalRenderer.MarkGlobalBuffersDirty();
        }

        public void UnregisterGsplat(IGsplat gsplat)
        {
            if (!m_gsplats.Remove(gsplat))
                return;

            if (gsplat is UnityEngine.Object obj)
                m_warnedUncompressed.Remove(GsplatUtils.GetObjectId(obj));

            m_globalRenderer.MarkGlobalBuffersDirty();

            if (m_gsplats.Count != 0) return;

            if (m_camerasInjected != null)
            {
                if (m_commandBuffer != null)
                    foreach (var cam in m_camerasInjected.Where(cam => cam))
                        cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, m_commandBuffer);
                m_camerasInjected.Clear();
            }

            m_activeGsplats.Clear();
            m_commandBuffer?.Dispose();
            m_commandBuffer = null;
            Camera.onPreCull -= OnPreCullCamera;
            m_globalRenderer.DisposeGlobalBuffers();
        }

        public bool GatherGsplatsForCamera(Camera cam)
        {
            if (cam.cameraType == CameraType.Preview)
                return false;

            m_activeGsplats.Clear();
            foreach (var gs in m_gsplats)
                if (gs is { isActiveAndEnabled: true, Valid: true })
                    m_activeGsplats.Add(gs);

            return m_activeGsplats.Count != 0;
        }

        // Decides scene-wide whether the global merge can run this frame. 
        bool CanRenderGlobally()
        {
            // renderer_id is packed into 8 bits ([31:24]); max 255 renderers.
            if (m_activeGsplats.Count > 255)
            {
                Debug.LogError(
                    "[GsplatSorter] Global merge supports at most 255 renderers. Falling back to per-renderer rendering.");
                return false;
            }

            // Global merge requires every active renderer to use SPARK compression.
            foreach (var gs in m_activeGsplats)
            {
                if (gs.GsplatResource is GsplatResourceSpark) continue;
                var obj = gs as UnityEngine.Object;
                var id = obj ? GsplatUtils.GetObjectId(obj) : 0;
                if (m_warnedUncompressed.Add(id))
                    Debug.LogWarning(
                        $"[GsplatSorter] '{obj?.name}' uses an uncompressed asset; global sort requires every active renderer to use SPARK compression. Disabling global sort for this scene — all renderers fall back to per-renderer rendering.");
                return false;
            }

            return true;
        }

        public void MarkGlobalBuffersDirty() => m_globalRenderer.MarkGlobalBuffersDirty();

        void InitialClearCmdBuffer(Camera cam)
        {
            m_commandBuffer ??= new CommandBuffer { name = k_passName };
            if (!GraphicsSettings.currentRenderPipeline && cam &&
                !m_camerasInjected.Contains(cam))
            {
                cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, m_commandBuffer);
                m_camerasInjected.Add(cam);
            }

            m_commandBuffer.Clear();
        }

        void OnPreCullCamera(Camera camera)
        {
            if (!Valid || !GsplatSettings.Instance.Valid || !GatherGsplatsForCamera(camera))
                return;

            InitialClearCmdBuffer(camera);
            DispatchSort(m_commandBuffer, camera);
        }

        public void DispatchSort(CommandBuffer cmd, Camera camera)
        {
            // Renderers that sort for this camera. Depth keys are only read by the sort, and by the global
            // merge, which needs them to still be sorted, so frames that skip the sort skip depth too.
            // Renderers outside the camera frustum are skipped as well: Unity culls their draw with the same
            // bounds, and the global merge keeps using their last sorted keys.
            GeometryUtility.CalculateFrustumPlanes(camera.cullingMatrix, m_frustumPlanes);
            m_visibleGsplats.Clear();
            m_sortGsplats.Clear();
            foreach (var gs in m_activeGsplats)
            {
                if (gs.RemainingCount <= 0) continue;
                if (gs is GsplatRenderer renderer &&
                    !GeometryUtility.TestPlanesAABB(m_frustumPlanes, renderer.WorldBounds)) continue;
                m_visibleGsplats.Add(gs);
                if (gs.ComputeSortRequired)
                    m_sortGsplats.Add(gs);
            }

            // --- Per-renderer depth computation ---
            cmd.BeginSample(k_depthPassName);
            foreach (var gs in m_sortGsplats)
            {
                // Depth is gathered through OrderBuffer, so it must hold valid indices first.
                if (gs.SorterResource is Resource { Initialized: false } res)
                {
                    m_sortPass.InitPayload(cmd, res.OrderBuffer, (uint)res.OrderBuffer.count);
                    res.Initialized = true;
                }

                gs.ComputeDepth(cmd, camera.worldToCameraMatrix * gs.transform.localToWorldMatrix);
            }

            cmd.EndSample(k_depthPassName);

            // --- Per-renderer radix sort ---
            cmd.BeginSample(k_radixSortPassName);
            foreach (var gs in m_sortGsplats)
            {
                if (gs.SorterResource is not Resource res) continue;

                m_sortPass.Dispatch(cmd, new GsplatSortPass.Args
                {
                    Count = gs.RemainingCount,
                    MatrixMv = camera.worldToCameraMatrix * gs.transform.localToWorldMatrix,
                    InputKeys = res.InputKeys,
                    InputValues = res.OrderBuffer,
                    Resources = res.Resources,
                    // Other IGsplat implementations write float depths, which need all 32 bits sorted.
                    KeyBits = gs is GsplatRenderer { DepthKeys16: true } ? 16u : 32u
                });
            }

            cmd.EndSample(k_radixSortPassName);

            // --- Projection prepass (every frame, after the order is final) ---
            // XR eyes each need their own projection; their draws use the full vertex shader path.
            if (GsplatSettings.Instance.ProjectionPrepass && !GlobalRenderEnabled && !camera.stereoEnabled)
            {
                cmd.BeginSample(k_projectPassName);
                foreach (var gs in m_visibleGsplats)
                    if (gs is GsplatRenderer renderer)
                        renderer.Project(cmd, camera);
                cmd.EndSample(k_projectPassName);
            }

            // --- Global K-way merge ---
            if (GlobalRenderEnabled)
                m_globalRenderer.DispatchMerge(cmd, m_activeGsplats);
        }

        // Called by GsplatPlayerLoopHook once per frame, before Unity's PostLateUpdate phase
        public void Update()
        {
            GlobalRenderEnabled = m_globalRenderer.Valid && GsplatSettings.Instance.EnableGlobalSort &&
                                  m_activeGsplats.Count >= 2;
            if (!GlobalRenderEnabled) return;
            m_activeGsplats.Clear();
            foreach (var gs in m_gsplats)
                if (gs is { isActiveAndEnabled: true, Valid: true })
                    m_activeGsplats.Add(gs);
            GlobalRenderEnabled = GlobalRenderEnabled && CanRenderGlobally();
            if (!GlobalRenderEnabled) return;
            m_globalRenderer.Update(m_activeGsplats);
        }

        public ISorterResource CreateSorterResource(uint count, GraphicsBuffer orderBuffer)
        {
            return new Resource(count, orderBuffer);
        }
    }
}
