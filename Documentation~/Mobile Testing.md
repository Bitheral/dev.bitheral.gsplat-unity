## Mobile Testing (iPad)

How to measure Gsplat on an iPad (or iPhone) and compare the performance settings with one build. It takes about an hour, including the build.

### 1. Build once

1. Use a Mac with Xcode, and Unity with **iOS Build Support** (same Unity version as the project). iOS builds can't be finished on Windows.
2. Player settings: Color Space **Gamma** (see the README), enable **Frame Timing Stats** (Other Settings, needed for GPU times), and turn on **Development Build**.
3. URP: add `Gsplat URP Feature`, set MSAA off and HDR off on the URP asset.
4. Scene: your largest real scan, the camera at a typical viewpoint, and a `Gsplat Perf Overlay` component on any GameObject.
5. Build, then run from Xcode on the device.

### 2. Compare settings with the overlay

Keep the camera still. After each change, wait about 5 seconds for the averages to settle, then write down the numbers. Change one thing per row, keeping the earlier rows' changes.

The overlay shows **Frame** (the whole frame including waits, so 1000 / fps), **GPU**, and the main and render thread times. **Wait** is how long the main thread sat waiting for the GPU: a large wait means the app is GPU-bound, while long thread times with little wait mean it is CPU-bound.

| Row | Change | Frame ms | GPU ms | Main / wait / Render ms |
|-----|--------|----------|--------|-------------------------|
| A | All toggles off, SH degree = asset maximum, render scale 1.0 | | | |
| B | SH degree 0 | | | |
| C | + 16-bit sort keys | | | |
| D | + Projection prepass | | | |
| E | + Render scale 0.7 | | | |
| F | + Splat downscale 0.2 | | | |

If only render scale and splat downscale change the frame time, the pixel shader (fill rate) is the bottleneck: many overlapping splats are shaded and blended per pixel. Opacity pruning at import helps the same way.

For the total gain against the original package, also build commit `f75bfe3` once and record its GPU time at the same viewpoint.

### 3. Per-pass breakdown (Xcode)

With row E active, use Xcode's **Capture GPU Workload** (debug bar). Find the passes named `Gsplat.ComputeDepth`, `Gsplat.RadixSort` and `Gsplat.Project`, plus the splat draw call, and note the GPU time of each. This shows which part to optimise next.

### 4. Visual checks

- **Projection prepass:** toggling it should not change the image at all. If splats move, disappear or flicker with it on, that's a bug.
- **Projection prepass, no speed-up:** if GPU time doesn't drop when it's enabled, the vertex shader probably isn't using the precomputed data for that camera. Report it.
- **16-bit sort keys:** move slowly and watch overlapping splats for flicker.
- **Thermals:** leave row E running for 5 minutes, then note the GPU time again.

### 5. What to report

The table above, the per-pass times, the splat count, the iPad model, and any visual differences.
