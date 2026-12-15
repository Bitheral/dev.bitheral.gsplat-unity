# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- Added a mesh generation pipeline for `.ply` splat files, including filtering, voxel marching cubes, simplification, and output export. The `Gsplat Mesh Generator` GUI tool  can be accesed from the import menu, the tools menu (`Tools > Gsplat > Mesh Generator`), or by right-clicking a `.ply` file. The generated mesh is saved to the `GeneratedMeshes` folder as `{{ply name}}_Mesh`. ([#43](https://github.com/wuyize25/gsplat-unity/pull/43) by [@amheuer](https://github.com/amheuer))

- Added an opt-in `Use 16 Bit Sort Keys` option to `Project Settings > Gsplat`. Depth keys are quantized to 16 bits over each renderer's depth range, so the GPU radix sort runs 2 passes instead of 4, roughly halving the sort cost. It is ignored while global sort is active.

- Added an opt-in `Projection Prepass` option to `Project Settings > Gsplat` (Built-in pipeline and URP). A compute pass projects each sorted splat once per camera and culls splats outside the view, so the vertex shader no longer repeats the projection and SH evaluation for all four quad corners. The vertex shader checks that the pass ran for the camera drawing, and otherwise (other cameras, XR eyes) uses the full path.

- Renderers outside a camera's frustum now skip the depth and sort passes for that camera.

- Added a `Gsplat Perf Overlay` component for on-device testing. It shows frame, main/render thread, present-wait and GPU times and toggles 16-bit sort keys, the projection prepass, SH degree, splat downscale and URP render scale at runtime. See [Mobile Testing](./Documentation~/Mobile%20Testing.md).

### Changed

- `SH Degree` on `GsplatRenderer` now selects the matching shader variant, so lowering it also skips fetching and decoding the unused SH coefficients. Previously the variant always followed the asset's `SH Bands`. This also applies to global sorting.

- Depth keys are no longer recomputed on frames where a renderer skips its sort (`Sort Every N Frames`). This also keeps the keys sorted for the global merge on those frames.

- Removed per-frame managed allocations from gathering cutouts, enumerating cameras, computing world bounds and gathering active renderers, which avoids GC hitches on mobile.

- The splat fragment shaders now use half precision, and the per-splat colour work (brightness, `Gamma To Linear`) runs in the vertex shader. The global shader no longer reads `_RendererParams` for every pixel. This is faster on mobile GPUs; desktop D3D compiles `half` as `float`.

- In `Always` sort mode, renderers no longer check every camera's transform each frame, because they sort every frame anyway.

- PLY loading (import and `LoadFromPlyBytes`) reports progress every 65,536 splats instead of once per splat, and maps SH properties through an array instead of a dictionary lookup per coefficient.

### Fixed

- Fixed the first sort computing depth through an uninitialized `OrderBuffer` (the payload was initialized after the depth pass). On Metal this could read out of bounds.

- Fixed stale splat order for frames after the last cutout is removed while using `Sort Every N Frames`. The order is now rebuilt and sorted in the same frame.

- SPZ v1–3 (gzip) loading now rejects SH degrees above 4 and computes stream sizes without `int` overflow. A header claiming more data than an array can hold now fails up front instead of allocating hundreds of megabytes before reaching the end of the file.

- The camera rotation refresh threshold now measures the actual rotation angle. Previously a change in Euler angles across the 0°/360° wrap counted as a large rotation and forced unnecessary sorts.

- Fixed default shader and material loading when the package is embedded or installed at a nonstandard path. ([#47](https://github.com/wuyize25/gsplat-unity/pull/47) by [@azrogers](https://github.com/azrogers))

- Fixed a bug in `GsplatImporterEditor` where if the user selected one `.spz` file and then one `.ply` file, it would show `.ply` only options to the user. ([#43](https://github.com/wuyize25/gsplat-unity/pull/43) by [@amheuer](https://github.com/amheuer))

- Fixed PLY SH coefficient loading to use each `f_rest_k` property's name rather than assuming coefficient properties are ordered numerically. ([#46](https://github.com/wuyize25/gsplat-unity/pull/46) by [@phoria-sam-tg](https://github.com/phoria-sam-tg))

## [1.4.0] - 2026-07-26

### Added

- Added optional global depth sorting across multiple GsplatRenderer instances, allowing splats from different renderers to interleave correctly in a single draw call. An option `Enable Global Sort` is added to `Project Settings > Gsplat` to enable this feature. Global sorting only supports assets with Spark compression. The package falls back to the per-renderer pipeline when any active `GsplatRenderer` using an uncompressed asset. ([#28](https://github.com/wuyize25/gsplat-unity/pull/28) by [@KeirRice](https://github.com/KeirRice))

- Added runtime PLY loading from byte arrays. A new method `LoadFromPlyBytes(byte[])` is added to `GsplatAsset` and its derived classes. ([#34](https://github.com/wuyize25/gsplat-unity/pull/34) by [@TakashiYoshinaga](https://github.com/TakashiYoshinaga))

- Added an `OpacityPruneThreshold` option to `GsplatImporter`. Splats with opacity below this threshold are culled at import time. Currently only supported for `.ply` import. `LoadFromPly` / `LoadFromPlyBytes` take an optional `opacityPruneThreshold` parameter, so runtime byte-array loading can prune as well. ([#36](https://github.com/wuyize25/gsplat-unity/pull/36) by [@TakashiYoshinaga](https://github.com/TakashiYoshinaga))

### Fixed

- Fixed PLY header parsing to count only vertex element properties. The package now supports PLY files exported by Apple's [ml-sharp](https://github.com/apple/ml-sharp). ([#33](https://github.com/wuyize25/gsplat-unity/pull/33) by [@TakashiYoshinaga](https://github.com/TakashiYoshinaga))

- Fixed compilation errors on Unity 6.4 and later caused by the obsoletion of `Object.GetInstanceID()`, while preserving compatibility with older Unity versions. ([#41](https://github.com/wuyize25/gsplat-unity/pull/41) by [@RuiCarvalhoCouto](https://github.com/RuiCarvalhoCouto))

## [1.3.0] - 2026-05-23

### Added

- Added support for the Niantic [SPZ](https://github.com/nianticlabs/spz) format (`.spz`). The `GsplatImporter` now also handles `.spz` assets, decoding into the existing Spark or Uncompressed pipelines. SPZ versions 1–4 are supported: v1–3 use the gzip container, and v4 uses the NGSP/ZSTD container (decoded via the vendored `ZstdSharp` library under `Runtime/Plugins/ZstdSharp/`). A binary import cache under `Library/GsplatCache/` skips the decode/pack step on subsequent reimports. ([#26](https://github.com/wuyize25/gsplat-unity/pull/26) by [@KeirRice](https://github.com/KeirRice))

- Added rendering support for SH degree 4 (band 4), available only for SPZ v4 files that carry it. Adds `PackSH4` (27 sint4 values → 4 uint32 per splat, matching the SPZ writer's `shRestBits=4` default precision), a new `_PackedSH4Buffer` GPU binding, an `SH_BANDS_4` shader variant, and band-4 evaluation in `EvalSH`. The `GsplatRenderer` SH degree slider's maximum now follows the bound asset's `SHBands` — a degree-3 PLY shows a 0–3 slider; a degree-4 SPZ shows 0–4. PLY import continues to cap at degree 3. ([#26](https://github.com/wuyize25/gsplat-unity/pull/26) by [@KeirRice](https://github.com/KeirRice))

- Added a `SourceCoordinates` option to `GsplatImporter`. Positions, rotation quaternions, and SH coefficients are converted from the source frame (e.g. RUB for 3DGS / SPZ) to Unity (RUF) at import time. ([#26](https://github.com/wuyize25/gsplat-unity/pull/26) by [@KeirRice](https://github.com/KeirRice))

- Added an activatable refresh rate slider, running the sorting every Nth frame and the cutouts computation every Nth sort. Force a sort computation when a camera moves or rotates past a customizable threshold. ([#20](https://github.com/wuyize25/gsplat-unity/pull/20) by [@Arthur-Aillet](https://github.com/Arthur-Aillet))

- `GsplatCutout` component to edit the Gaussian Splattings dynamically. A compute shader prepass is done before rendering that creates the order buffer, ignoring splats contained in cutout shapes and removing them from further calculations. ([#19](https://github.com/wuyize25/gsplat-unity/pull/19) by [@Arthur-Aillet](https://github.com/Arthur-Aillet))

- Multiple materials generated automatically to let the user define a custom render order. Max Render order defined in `GsplatSettings`. ([#19](https://github.com/wuyize25/gsplat-unity/pull/19) by [@Arthur-Aillet](https://github.com/Arthur-Aillet))

- PLY importer and shaders extended to also pack Splats Spherical Harmonics as 2 uint for SH1, 6 uint for SH2 and 10 uint for SH3. The implementation is also heavily inspired by the SparkJS [packing implementation](https://github.com/sparkjsdev/spark/blob/main/src/SplatMesh.ts#L754). ([#14](https://github.com/wuyize25/gsplat-unity/pull/14) by [@Arthur-Aillet](https://github.com/Arthur-Aillet))

### Fixed

- The behavior of the `Reset` button in `Project Settings > Gsplat` was inconsistent with the inspector of `GsplatSettings`, and some properties were not being reset.

## [1.2.1] - 2026-03-26

### Added

- Added a downscale factor for individual splats to the GsplatRenderer. Improves rendering speed while trying to maintain visual fidelity as much as possible. ([#18](https://github.com/wuyize25/gsplat-unity/pull/18) by [@Arthur-Aillet](https://github.com/Arthur-Aillet)).

### Fixed

- Fixed a bug where using an unspecified var type when calling `TryGetGUIDAndLocalFileIdentifier` in `GsplatRenderer` caused an error in Unity 2022/2021. ([#22](https://github.com/wuyize25/gsplat-unity/pull/22) by [@Arthur-Aillet](https://github.com/Arthur-Aillet))

## [1.2.0] - 2026-03-22

### Added

- Per\-asset GPU data buffers are now allocated and cached by `GsplatResourceManager` (reference counted). When multiple instances of the same `GsplatAsset` are present in a scene, they can share the same GraphicsBuffers.

- PLY importer and shaders extended to pack Gaussian Splat data in 4 uint ([#12](https://github.com/wuyize25/gsplat-unity/pull/12) by [@Arthur-Aillet](https://github.com/Arthur-Aillet)). Implementation heavily inspired by the SparkJS packing implementation. An option `Compression` is added to `GsplatImporter` to choose between `Uncompressed` and `Spark` (packed) modes.

- Added a brightness slider in `GsplatRenderer` to allow post-hoc scaling of the Gsplat Asset's brightness. ([#17](https://github.com/wuyize25/gsplat-unity/pull/17) by [@Indivicivet](https://github.com/Indivicivet))

- Supports streaming data from RAM to VRAM ([#6](https://github.com/wuyize25/gsplat-unity/issues/6)). An option `Async Upload` is added to `GsplatRenderer` to enable this feature.

### Changed

- The PLY file will be imported using Spark compression mode by default. Assets imported in the previous versions will be automatically re-imported in the new mode, but `GsplatRenderer` references to the `GsplatAsset` may be lost and need to be manually re-assigned.

### Removed

- Switching `GsplatAsset` instances with the same point count and the same SH bands on `GsplatRenderer` no longer supports the behavior of reusing existing per\-asset GPU data buffers without recreating them.

## [1.1.2] - 2025-11-20

### Fixed

- Fixed the issue where rendering did not work properly on Mac with Unity 6 ([#9](https://github.com/wuyize25/gsplat-unity/issues/9)).

## [1.1.1] - 2025-11-19

### Fixed

- Fixed an error when importing the PLY file generated from Postshot ([#8](https://github.com/wuyize25/gsplat-unity/issues/8)). The `GsplatImporter` now supports PLY files with arbitrary property order, and the PLY file may not contain the unused normal property.

## [1.1.0] - 2025-10-13

### Added

- Supports BiRP, URP and HDRP in Unity 2021 and later versions.

### Fixed

- Fixed a NullReferenceException when opening the project using URP or HDRP.

## [1.0.3] - 2025-09-15

### Fixed

- More space was allocated to the SH buffer than is actually required.

## [1.0.2] - 2025-09-10

### Added

- Added an `SHDegree` option to `GsplatRenderer`, which sets the order of SH coefficients used for rendering.

### Fixed

- Fixed an error in SH calculation.

## [1.0.1] - 2025-09-09

### Changed

- Split out `GsplatRendererImpl` from `GsplatRenderer`.

## [1.0.0] - 2025-09-07

### Added

- This is the first release of Gsplat, as a Package.


[unreleased]: https://github.com/wuyize25/gsplat-unity/compare/v1.4.0...HEAD
[1.4.0]: https://github.com/wuyize25/gsplat-unity/compare/v1.3.0...v1.4.0
[1.3.0]: https://github.com/wuyize25/gsplat-unity/compare/v1.2.1...v1.3.0
[1.2.1]: https://github.com/wuyize25/gsplat-unity/compare/v1.2.0...v1.2.1
[1.2.0]: https://github.com/wuyize25/gsplat-unity/compare/v1.1.2...v1.2.0
[1.1.2]: https://github.com/wuyize25/gsplat-unity/compare/v1.1.1...v1.1.2
[1.1.1]: https://github.com/wuyize25/gsplat-unity/compare/v1.1.0...v1.1.1
[1.1.0]: https://github.com/wuyize25/gsplat-unity/compare/v1.0.3...v1.1.0
[1.0.3]: https://github.com/wuyize25/gsplat-unity/compare/v1.0.2...v1.0.3
[1.0.2]: https://github.com/wuyize25/gsplat-unity/compare/v1.0.1...v1.0.2
[1.0.1]: https://github.com/wuyize25/gsplat-unity/compare/v1.0.0...v1.0.1
[1.0.0]: https://github.com/wuyize25/gsplat-unity/releases/tag/v1.0.0