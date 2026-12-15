// Copyright (c) 2025 Yize Wu
// SPDX-License-Identifier: MIT

using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Vector3 = UnityEngine.Vector3;

namespace Gsplat
{
    public class GsplatRendererImpl
    {
        public uint SplatCount { get; private set; }

        MaterialPropertyBlock m_propertyBlock;
        GsplatAsset m_gsplatAsset;
        public uint m_remainingCount = 0;
        public Bounds m_bounds;
        ulong m_gsplatAssetID;

        public GsplatResource GsplatResource;
        public GraphicsBuffer OrderBuffer { get; private set; }
        public GraphicsBuffer CutoutsBuffer { get; private set; }
        public GraphicsBuffer OrderSizeBuffer { get; private set; }
        public GraphicsBuffer BoundsBuffer { get; private set; }
        public ISorterResource SorterResource { get; private set; }

        // Projection prepass output (SplatViewData, 32 bytes per splat) and the view it was computed for.
        // ViewDataBuffer holds one element until the prepass is first enabled, then SplatCount.
        public GraphicsBuffer ViewDataBuffer { get; private set; }
        public GraphicsBuffer ViewMetaBuffer { get; private set; }
        const int k_viewDataStride = 32;
        const int k_viewMetaCount = 4; // GSPLAT_VIEW_META_COUNT

        // Captured in Render for the prepass, which runs later in the frame.
        int m_drawSHBands;
        float m_brightness = 1.0f;
        bool m_gammaToLinear;

        static readonly string[] k_projectKernels = { "Project0", "Project1", "Project2", "Project3", "Project4" };
        static readonly int k_viewData = Shader.PropertyToID("_ViewData");
        static readonly int k_viewMeta = Shader.PropertyToID("_ViewMeta");
        static readonly int k_usePrepass = Shader.PropertyToID("_UsePrepass");
        static readonly int k_prepassFrame = Shader.PropertyToID("_PrepassFrame");
        static readonly int k_frameStamp = Shader.PropertyToID("_FrameStamp");
        static readonly int k_matrixMv = Shader.PropertyToID("_MatrixMV");
        static readonly int k_matrixV = Shader.PropertyToID("_MatrixV");
        static readonly int k_projMatrix = Shader.PropertyToID("_ProjMatrix");
        static readonly int k_screenSize = Shader.PropertyToID("_ScreenSize");
        static readonly int k_orthographic = Shader.PropertyToID("_Orthographic");

        static readonly int k_orderBuffer = Shader.PropertyToID("_OrderBuffer");
        static readonly int k_matrixM = Shader.PropertyToID("_MATRIX_M");
        static readonly int k_splatInstanceSize = Shader.PropertyToID("_SplatInstanceSize");
        static readonly int k_splatCount = Shader.PropertyToID("_SplatCount");
        static readonly int k_gammaToLinear = Shader.PropertyToID("_GammaToLinear");
        static readonly int k_shDegree = Shader.PropertyToID("_SHDegree");
        static readonly int k_brightness = Shader.PropertyToID("_Brightness");
        static readonly int k_scaleFactor = Shader.PropertyToID("_ScaleFactor");
        static readonly int k_depthKey16 = Shader.PropertyToID("_DepthKey16");
        static readonly int k_depthKeyRange = Shader.PropertyToID("_DepthKeyRange");

        uint m_framesBeforeRecomputeSort = 0;
        uint m_sortsBeforeRecomputeCutouts = 0;
        public bool ComputeSortRequired = true;
        public bool ComputeCutoutsRequired = true;
        Dictionary<ulong, (Vector3, Quaternion)> m_prevCamTransforms;

        GsplatCutout.ShaderData[] m_cutoutsData;
        uint m_prevSplatCount;

        public GsplatRendererImpl(uint splatCount)
        {
            SplatCount = splatCount;
            m_prevCamTransforms = new Dictionary<ulong, (Vector3, Quaternion)>();
            CreateResources(splatCount);
            CreatePropertyBlock();
        }

        public void RecreateResources(uint splatCount)
        {
            if (SplatCount == splatCount)
                return;
            Dispose();
            SplatCount = splatCount;
            CreateResources(splatCount);
            CreatePropertyBlock();
        }

        /// <summary>True when the last ComputeDepth wrote 16-bit keys, which need only 2 radix sort passes.</summary>
        public bool DepthKeys16 { get; private set; }

        public void ComputeDepth(CommandBuffer cmd, Matrix4x4 matrixMv)
        {
            var cs = m_gsplatAsset.GsplatMaterial.CalcDepthShader;
            // Zero-size bounds would map every splat to the same key, so those keep float keys.
            DepthKeys16 = GsplatSorter.Instance.Use16BitKeys && m_bounds.extents != Vector3.zero;
            if (DepthKeys16)
            {
                cmd.SetComputeIntParam(cs, k_depthKey16, 1);
                cmd.SetComputeVectorParam(cs, k_depthKeyRange, GsplatUtils.DepthKeyRange(m_bounds, matrixMv));
            }

            m_gsplatAsset.ComputeDepth(cmd, matrixMv, SorterResource, GsplatResource);

            // The depth shader is shared, so leave it in float mode for anyone else who dispatches it.
            if (DepthKeys16)
                cmd.SetComputeIntParam(cs, k_depthKey16, 0);
        }

        Bounds ExtractBounds()
        {
            uint[] boundsData = new uint[6];
            BoundsBuffer.GetData(boundsData);

            Bounds bounds = default;
            Vector3 bmin = new(GsplatUtils.SortableUintToFloat(boundsData[0]),
                GsplatUtils.SortableUintToFloat(boundsData[1]), GsplatUtils.SortableUintToFloat(boundsData[2]));
            Vector3 bmax = new(GsplatUtils.SortableUintToFloat(boundsData[3]),
                GsplatUtils.SortableUintToFloat(boundsData[4]), GsplatUtils.SortableUintToFloat(boundsData[5]));
            bounds.SetMinMax(bmin, bmax);

            if (bounds.extents.sqrMagnitude < 0.01)
                bounds.extents = new Vector3(0.1f, 0.1f, 0.1f);
            return bounds;
        }

        uint ExtractOrderSize(GraphicsBuffer orderBuffer)
        {
            GraphicsBuffer.CopyCount(orderBuffer, OrderSizeBuffer, 0);
            uint[] count = new uint[1];
            OrderSizeBuffer.GetData(count);
            return count[0];
        }

        public void DispatchInitOrder(IReadOnlyList<GsplatCutout> cutouts, Matrix4x4 matrixWorld,
            bool cutoutsUpdateBounds)
        {
            if (cutouts.Count == 0)
            {
                if (m_cutoutsData.Length > 0)
                {
                    // OrderBuffer still holds the cut-down list: rebuild and sort it this frame,
                    // or draws until the next scheduled sort would read stale entries.
                    SorterResource.Initialized = false;
                    ComputeSortRequired = true;
                }
                m_cutoutsData = Array.Empty<GsplatCutout.ShaderData>();
                m_remainingCount = GsplatResource.UploadedCount;
                m_bounds = m_gsplatAsset.Bounds;
                return;
            }

            if (!ComputeCutoutsRequired)
                return;

            SorterResource.Initialized = true;

            // Compare before allocating, so static cutouts create no garbage per sort.
            var cutoutsUnchanged = m_cutoutsData.Length == cutouts.Count &&
                                   m_prevSplatCount == GsplatResource.UploadedCount;
            for (int i = 0; cutoutsUnchanged && i < cutouts.Count; i++)
            {
                var data = cutouts[i].GetShaderData(matrixWorld);
                cutoutsUnchanged = data.matrix == m_cutoutsData[i].matrix &&
                                   data.typeAndFlags == m_cutoutsData[i].typeAndFlags;
            }

            if (cutoutsUnchanged)
                return;

            m_prevSplatCount = GsplatResource.UploadedCount;
            m_cutoutsData = new GsplatCutout.ShaderData[cutouts.Count];
            for (int i = 0; i < cutouts.Count; i++)
                m_cutoutsData[i] = cutouts[i].GetShaderData(matrixWorld);
            CutoutsBuffer = m_gsplatAsset.UpdateCutoutsBuffer(CutoutsBuffer, m_cutoutsData);
            if (cutoutsUpdateBounds)
                m_gsplatAsset.UpdateBoundsBuffer(BoundsBuffer);
            m_gsplatAsset.InitOrder(SorterResource, GsplatResource, cutoutsUpdateBounds);
            m_remainingCount = ExtractOrderSize(SorterResource.OrderBuffer);
            m_bounds = cutoutsUpdateBounds ? ExtractBounds() : m_gsplatAsset.Bounds;
        }

        public void BindGsplatAsset(GsplatAsset gsplatAsset, bool asyncUpload = false)
        {
            Debug.Assert(m_gsplatAssetID == 0);
            m_gsplatAssetID = GsplatUtils.GetObjectId(gsplatAsset);
            m_gsplatAsset = gsplatAsset;
            GsplatResource = GsplatResourceManager.Get(gsplatAsset);
            gsplatAsset.SetupMaterialPropertyBlock(m_propertyBlock, GsplatResource);
            if (asyncUpload)
                gsplatAsset.UploadDataAsync(GsplatResource);
            else
                gsplatAsset.UploadData(GsplatResource);
        }

        public void ReleaseGsplatAsset()
        {
            GsplatResourceManager.Release(m_gsplatAssetID);
            GsplatResource = null;
            m_gsplatAsset = null;
            m_gsplatAssetID = 0;
        }

        void CreateResources(uint splatCount)
        {
            OrderBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Append, (int)splatCount, sizeof(uint));
            SorterResource = GsplatSorter.Instance.CreateSorterResource(splatCount, OrderBuffer);
            m_cutoutsData = Array.Empty<GsplatCutout.ShaderData>();
            CutoutsBuffer = null;
            OrderSizeBuffer = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments, 1, sizeof(uint));
            BoundsBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 6, sizeof(uint));
            // The vertex shader declares both buffers, so they are always bound. Zeroed meta never matches a
            // real view matrix, so the vertex shader takes the full path until the prepass has run.
            ViewDataBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, k_viewDataStride);
            ViewMetaBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, k_viewMetaCount, 4 * sizeof(uint));
            ViewMetaBuffer.SetData(new uint[k_viewMetaCount * 4]);
        }

        void CreatePropertyBlock()
        {
            m_propertyBlock ??= new MaterialPropertyBlock();
            m_propertyBlock.SetBuffer(k_orderBuffer, OrderBuffer);
            m_propertyBlock.SetBuffer(k_viewData, ViewDataBuffer);
            m_propertyBlock.SetBuffer(k_viewMeta, ViewMetaBuffer);
        }

        public void Dispose()
        {
            ReleaseGsplatAsset();
            OrderBuffer?.Dispose();
            OrderBuffer = null;
            SorterResource?.Dispose();
            SorterResource = null;
            CutoutsBuffer?.Dispose();
            CutoutsBuffer = null;
            OrderSizeBuffer?.Dispose();
            OrderSizeBuffer = null;
            BoundsBuffer?.Dispose();
            BoundsBuffer = null;
            ViewDataBuffer?.Dispose();
            ViewDataBuffer = null;
            ViewMetaBuffer?.Dispose();
            ViewMetaBuffer = null;
        }

        public void ForceRefresh()
        {
            m_framesBeforeRecomputeSort = 0;
            m_sortsBeforeRecomputeCutouts = 0;
        }

        static Camera[] s_cameras = new Camera[4];

        public void RefreshOnCameraMove()
        {
            // Camera.allCameras allocates a new array on every call.
            if (s_cameras.Length < Camera.allCamerasCount)
                s_cameras = new Camera[Camera.allCamerasCount];
            var cameraCount = Camera.GetAllCameras(s_cameras);
            for (int i = 0; i < cameraCount; i++)
            {
                var cam = s_cameras[i];
                var id = GsplatUtils.GetObjectId(cam);
                var camTransform = cam.transform;
                var camPos = camTransform.position;
                var camRot = camTransform.rotation;
                if (m_prevCamTransforms.TryGetValue(id, out var prevCamTransform))
                {
                    var (prevCamPos, prevCamRot) = prevCamTransform;

                    // Quaternion.Angle is the true rotation in degrees. Euler deltas jump at the
                    // 0/360 wrap and don't add up correctly across axes.
                    if ((camPos - prevCamPos).magnitude >
                        GsplatSettings.Instance.CameraTranslationRefreshTreshold
                        || Quaternion.Angle(camRot, prevCamRot) >
                        GsplatSettings.Instance.CameraRotationRefreshTreshold)
                    {
                        m_prevCamTransforms[id] = (camPos, camRot);
                        ForceRefresh();
                    }
                }
                else
                {
                    m_prevCamTransforms.Add(id, (camPos, camRot));
                    ForceRefresh();
                }
            }
        }

        public void EvaluateRefreshRequired(GsplatRenderer.GsplatSortMode mode, uint sortRefreshRate,
            uint cutoutsRefreshRate)
        {
            if (mode == GsplatRenderer.GsplatSortMode.Always)
            {
                sortRefreshRate = 0;
                cutoutsRefreshRate = 0;
            }

            if (mode == GsplatRenderer.GsplatSortMode.SortEveryNFrames)
            {
                cutoutsRefreshRate = 0;
            }

            // Always mode sorts every frame anyway, so skip the per-camera transform checks.
            if (mode != GsplatRenderer.GsplatSortMode.Always)
                RefreshOnCameraMove();

            ComputeSortRequired = false;
            ComputeCutoutsRequired = false;

            if (m_framesBeforeRecomputeSort == 0)
            {
                m_framesBeforeRecomputeSort = sortRefreshRate;
                ComputeSortRequired = true;
                if (m_sortsBeforeRecomputeCutouts == 0)
                {
                    m_sortsBeforeRecomputeCutouts = cutoutsRefreshRate;
                    ComputeCutoutsRequired = true;
                }
                else
                    m_sortsBeforeRecomputeCutouts -= 1;
            }
            else
                m_framesBeforeRecomputeSort -= 1;
        }

        /// <summary>
        /// Render the splats.
        /// </summary>
        /// <param name="transform">Object transform.</param>
        /// <param name="layer">Layer used for rendering.</param>
        /// <param name="gammaToLinear">Covert color space from Gamma to Linear.</param>
        /// <param name="shDegree">Order of SH coefficients used for rendering. The final value is capped by the SHBands property.</param>
        /// <param name="brightness">Brightness color scaling.</param>
        /// <param name="scaleFactor">Splats uv scaling factor, reduce splat size while trying to keep visual fidelity.</param>
        /// <param name="renderOrder">Manual render order placement of the gsplat. The final value is capped by the maximum render order setting.</param>
        public void Render(Transform transform, int layer, bool gammaToLinear = false, int shDegree = 3,
            float brightness = 1.0f, float scaleFactor = 1.0f, uint renderOrder = 0)
        {
            if (m_remainingCount <= 0)
                return;

            m_propertyBlock.SetInteger(k_splatCount, (int)m_remainingCount);
            m_propertyBlock.SetInteger(k_gammaToLinear, gammaToLinear ? 1 : 0);
            m_propertyBlock.SetInteger(k_splatInstanceSize, (int)GsplatSettings.Instance.SplatInstanceSize);
            // Pick the shader variant from the degree actually rendered, so a lower SH Degree
            // also skips fetching and decoding the unused SH coefficients.
            int shBands = Math.Clamp(shDegree, 0, m_gsplatAsset.SHBands);
            m_propertyBlock.SetInteger(k_shDegree, shBands);
            m_propertyBlock.SetFloat(k_brightness, brightness);
            m_propertyBlock.SetFloat(k_scaleFactor, scaleFactor);
            m_propertyBlock.SetMatrix(k_matrixM, transform.localToWorldMatrix);

            m_drawSHBands = shBands;
            m_brightness = brightness;
            m_gammaToLinear = gammaToLinear;
            var usePrepass = PrepassEnabled;
            if (usePrepass)
                EnsureViewDataBuffer();
            m_propertyBlock.SetInteger(k_usePrepass, usePrepass ? 1 : 0);
            m_propertyBlock.SetInteger(k_prepassFrame, Time.frameCount);

            uint order = Math.Clamp(renderOrder, 0, GsplatSettings.Instance.MaxRenderOrder - 1);
            var rp = new RenderParams(m_gsplatAsset.GsplatMaterial.Materials[shBands][order])
            {
                worldBounds = GsplatUtils.CalcWorldBounds(m_bounds, transform),
                matProps = m_propertyBlock,
                layer = layer
            };

            Graphics.RenderMeshPrimitives(rp, GsplatSettings.Instance.Mesh, 0,
                Mathf.CeilToInt(m_remainingCount / (float)GsplatSettings.Instance.SplatInstanceSize));
        }

        bool PrepassEnabled => GsplatSettings.Instance.ProjectionPrepass && m_gsplatAsset &&
                               m_gsplatAsset.GsplatMaterial.ProjectShader;

        // Grows the view data buffer to one entry per splat. Runs in Render, before the draw captures the
        // property block, so the draw never references a buffer replaced later in the frame.
        void EnsureViewDataBuffer()
        {
            if (ViewDataBuffer.count >= SplatCount)
                return;
            ViewDataBuffer.Dispose();
            ViewDataBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, (int)SplatCount, k_viewDataStride)
                { name = "Gsplat.ViewData" };
            m_propertyBlock.SetBuffer(k_viewData, ViewDataBuffer);
        }

        /// <summary>
        /// Projection prepass: computes each sorted splat's screen footprint and color once for this camera, so
        /// the vertex shader does not repeat it for all four quad corners. Splats behind the camera, outside the
        /// frustum, smaller than 2 pixels or fully transparent are marked culled.
        /// </summary>
        public void Project(CommandBuffer cmd, Camera camera, Matrix4x4 matrixMv)
        {
            if (m_remainingCount == 0 || !PrepassEnabled || ViewDataBuffer.count < m_remainingCount)
                return;

            var cs = m_gsplatAsset.GsplatMaterial.ProjectShader;
            int kernel = cs.FindKernel(k_projectKernels[m_drawSHBands]);
            if (!m_gsplatAsset.SetupProjection(cmd, cs, kernel, GsplatResource, m_drawSHBands))
                return;

            cmd.SetComputeBufferParam(cs, kernel, k_orderBuffer, OrderBuffer);
            cmd.SetComputeBufferParam(cs, kernel, k_viewData, ViewDataBuffer);
            cmd.SetComputeBufferParam(cs, kernel, k_viewMeta, ViewMetaBuffer);
            cmd.SetComputeIntParam(cs, k_splatCount, (int)m_remainingCount);
            cmd.SetComputeMatrixParam(cs, k_matrixMv, matrixMv);
            cmd.SetComputeMatrixParam(cs, k_matrixV, camera.worldToCameraMatrix);
            // Used for culling and the focal length only; the vertex shader applies the real GPU projection.
            cmd.SetComputeMatrixParam(cs, k_projMatrix, camera.projectionMatrix);
            // Matches _ScreenParams in both the built-in pipeline and URP (which sets the unscaled camera size).
            cmd.SetComputeVectorParam(cs, k_screenSize, new Vector4(camera.pixelWidth, camera.pixelHeight, 0, 0));
            cmd.SetComputeFloatParam(cs, k_orthographic, camera.orthographic ? 1.0f : 0.0f);
            cmd.SetComputeIntParam(cs, k_frameStamp, Time.frameCount);
            cmd.SetComputeIntParam(cs, k_shDegree, m_drawSHBands);
            cmd.SetComputeFloatParam(cs, k_brightness, m_brightness);
            cmd.SetComputeIntParam(cs, k_gammaToLinear, m_gammaToLinear ? 1 : 0);
            cmd.DispatchCompute(cs, kernel, (int)GsplatUtils.DivRoundUp(m_remainingCount, 256), 1, 1);
        }
    }
}