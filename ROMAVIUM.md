# Romavium Engine

An independent fork of [Facepunch/sbox-public](https://github.com/Facepunch/sbox-public), based on [425eb9845](https://github.com/Facepunch/sbox-public/commit/425eb9845e77d17cb3f16b865d9c71d185f8fcbd). The renderer changes apply to the managed engine and its Borealis shaders. Keep the upstream [license](LICENSE.md) and notices. The native runtime comes from the upstream setup process. This repository contains no Romavium project or game assets.

## Build on Windows

Use the [upstream prerequisites](README.md#prerequisites) including the .NET 11 SDK. In PowerShell, use a separate checkout from your Steam install.

```powershell
git clone https://github.com/Constantinus001/romavium-engine.git
Set-Location romavium-engine
$env:ROMAVIUM_MANAGED_LAUNCHER = '1'
.\Setup.bat
```

The environment setting selects the framework-dependent desktop launcher for Developer builds on machines without a native linker. Omit it to use the default NativeAOT launcher. Retail builds always use NativeAOT. Setup restores upstream binaries, builds the engine and content, and installs the upstream Git hooks. Allow time and disk space for the initial download.

## Standalone exports on a small drive

For a local Windows export into a new directory, set `ReserveFreeMiB = 1024`
in the `Editor.ExportConfig` initializer to request a 1 GiB margin. The default
of zero skips the free-space estimate. The exporter writes generated files and
the executable first, then checks available space against the uncompressed
size of the queued sources. It checks again during the copy. Filesystem
overhead and other processes can still consume the margin.

A disk-full copy error stops the export even with the estimate disabled.
The target may contain partial files. Only use an export after `Run()`
finishes and the runtime validation succeeds.

For an editor check of game code alone, use the same compiler as the exporter.

```csharp
var assemblies = await Editor.StandaloneExporter.CompileAssemblies( Sandbox.Project.Current );
foreach ( var (name, bytes) in assemblies )
    Log.Info( $"{name} compiled to {bytes.Length:N0} bytes" );
```

This applies the standalone compiler settings, including the `STANDALONE`
symbol. It returns the binaries in memory. Run the normal whitelist checks
separately. Use a full export to verify packaging, referenced assets and runtime files.

## Choose a graphics profile

### Prepare Romavium code during editor loading

Add `-romavium-prejit` to the fork editor launch arguments for an optional
startup experiment. The loader selects the assembly containing
`Durate.PlanetSpike.PlanetSpikeWorld` and runs the engine's existing background
method preparation. The engine log records the start and end of the work.
Fast hotload deltas skip this path. Standalone already requests preparation.
Omit the switch to return to normal editor startup.

The P3200 editor comparison saw a smaller opening stall with higher process
memory. Allow extra memory during compilation and loading. This option
remains off by default and does not change the graphics profile.

### Profile individual custom renderers

Add `-time-custom-draws` to the fork editor command line for diagnostic runs.
With the game playing, run `sbox-cli --call perf_gpu` in the desired view.
The GPU tree includes the custom object type below its render pass, so the
depth and colour costs of the same object can be read separately. Multiple
objects of the same type can share a label. The names come from the managed
objects and require no project changes.

This option drains pending draws and ends rendering at timing boundaries
when pass timings are active. Those boundaries can change batching and GPU
time. Restart without the switch for frame-rate comparisons.

### Compare direct and GPU-driven instancing

Set `r_borealis_direct_instances FieldDraw` in the developer console to use
direct indexed instancing for transform arrays submitted by Romavium's
secondary troop renderer. Use comma-separated short type names to compare
multiple renderers together, for example
`r_borealis_direct_instances "FieldDraw,GrassFieldDrawer"`. Matching is
case sensitive. The combined option is diagnostic. It did not consistently
improve the P3200 ground run. All instances, geometry and materials still go through the graphics
device. Count-only draws and indirect draws keep their existing paths.
The setting is unsaved and defaults to an empty string. Clear it with
`r_borealis_direct_instances ""` after comparison.

Allow time for pipeline creation after switching. Compare GPU time and wall
time in the same view with the same troop mix. Direct instancing may trade
lower vertex processing cost for more CPU submissions. Check the rendered
scene and the number of submitted troops before adopting a change.

### Launch the editor

Run the fork's editor from its own game directory with Steam running. Replace the example path with your project. Omit the final switch for automatic selection. The same switches work with the fork's game host.

```powershell
Set-Location game
$env:FACEPUNCH_ENGINE = $PWD.Path
.\sbox-dev.exe -project "D:\Projects\MyGame\MyGame.sbproj" -romavium-low
```

The fork sets `FACEPUNCH_ENGINE` for itself and its child processes. Set `ROMAVIUM_REGISTER_ENGINE=1` before launch only if you also want the launcher to change the user-level path for other projects.

The startup log reports the profile, selected Vulkan adapter and device-local memory. The selection describes the adapter already in use. It does not switch GPUs or change the system's display settings.

| Profile | Automatic selection | Override | Background model work | Base model upload budget |
| --- | --- | --- | --- | --- |
| Low | Integrated or discrete with up to 4 GiB | `-romavium-low` | 2 ms base, 5 ms maximum | 8 MiB |
| Laptop | Discrete above 4 GiB through 6272 MiB (6 GiB plus 128 MiB for auxiliary heaps) | `-romavium-laptop` | 3 ms base, 8 ms maximum | 16 MiB |
| Standard | Larger discrete, software or unknown | `-romavium-standard` | Upstream | Upstream |

Choose one switch. If combined, Standard wins, then Low, then Laptop. Budgets spread background work across frames and may delay new detail during fast camera moves. Upload budgets scale with the model time allowance. Loading screens have separate model budgets. All three profiles use the shared drawing optimizations.

### How Low preserves detail

- Low leaves resolution, anti-aliasing, lighting, shadows, geometry, animation and UI settings alone. Games still control their own quality settings.
- Streamed materials with a large projected footprint can request up to 2048 pixels on the longest side. Draws without coverage data request 1024. A larger measured request for the same material still wins. A stricter `r_texture_stream_max_resolution` applies.
- When demand exceeds the pool, the streamer prioritizes recent visible detail missing from the currently loaded texture. Unused high-detail mips become eligible to return after eight seconds. Pinned resources keep their existing behavior.
- The default Low streaming pool targets one quarter of device-local memory, capped at 1024 MiB, or 512 MiB if the heap size is unknown. An explicit `-borealisvulkan-texturebudget` in MiB takes precedence. This budget covers streamed textures only. Other allocations and shared system memory still matter.

## Shared streaming costs

These changes apply to editor views and game scenes on all profiles. They leave the graphics and texture budgets above intact.

- For more than 16 streamed textures, idle checks share the work across 16 frames. For a stable set of 16,000 textures the idle pass checks 1,000 per frame instead of all 16,000 on one frame. The timeout is unchanged. Which frame releases a particular unused mip can change. Memory pressure still triggers a separate immediate eviction pass.
- The streamer calculates the requested mip from the texture and request sizes, with an adjustment for non-power-of-two sizes. Full upload queues skip sorting when no new build can start.
- Unloading a scene compacts disposed textures in one pass and drops their pending growth references even when the memory budget prevents new uploads.
- Models awaiting disposal keep their existing grace period. The renderer skips walking the release queue until the earliest possible expiry, then rechecks holders, pins and recent draws. During play, Laptop frees up to 16 eligible models per frame and Low frees up to eight. Deferred models remain available for reuse. Standard, loading screens and explicit zero-grace cleanup have no cap.

The counts above describe work in the code. Actual frame time depends on the scene, storage and GPU. Window rollover and changes to the texture size cap can still scan the full list.

## Rendering large armies

100,000 soldiers is a design target. The engine does not create a battle or simulate combat. Use a game-side population model, compact state buffers, and separate near, middle and far lists. Keep nearby characters detailed and use lower-cost meshes at distance. Build visible lists and indirect arguments on the GPU, then use `Graphics.DrawModelInstancedIndirect` with a transform buffer per list. Keep the transform capacity large enough for the largest list and clamp the written count to that capacity. Avoid per-frame readback.

- Laptop and Low reserve at least 131,072 sequential instance IDs on first use (512 KiB). The buffer can grow. A deferred upload and a pooled CPU array avoid a synchronous initialization wait and a fresh large allocation on growth.
- Repeated indirect draws reuse unchanged shader bindings. Direct upright instances use a simpler transform calculation. Changes to the material, buffer backing, view textures or transform stream still update the affected bindings.
- Adjacent staging writes can share a copy. Disjoint writes to the same upload buffer avoid unnecessary transfer barriers. Overlap retains ordering.
- The standard GPU-driven scene and meshlet cullers reserve output ranges per active GPU wave. These passes handle engine geometry. A game's custom indirect compute culler still controls its own soldiers.
- The optional upstream `-instance-cull` path for eligible direct instances uses eight visibility masks per 256 inputs and keeps input order. It is separate from indirect crowd draws.

## Game integration

Game projects compiled by this fork receive the `ROMAVIUM_ENGINE` C# symbol. The project settings, generated IDE projects and compiler cache key include the symbol through the same configuration copy. The saved project file remains portable. Guard fork-specific declarations and calls with `#if ROMAVIUM_ENGINE` and keep a fallback for projects that also target stock s&box.

- A game with its own melee contact detection can call `DirectionalRules.ResolveContact` directly. Supply normalized facing as a dot product, the minimum dot product, the final cost including any parry discount and whether the edge of the cone counts. The caller handles stamina, damage and posture exactly once. `CombatStyle.ParryWindow()` and `ParryRetry()` return validated timing values.
- On a local ocean chart, create a `SailingWind` once per weather region per simulation tick. Use its velocity for drift, speed for instruments and pressure for `SailingWind.Resolve`. Pass exposed areas in square metres, the drive coefficient of each rig and a signed side coefficient. The returned vector contains forward and lateral force in newtons. A game with its own hull simulation can feed these values into that solver directly.

Texture upgrades now start at the cached resident size and consider only extra detail levels. After the queue fills, counting waiting textures uses the cheapest additional level. These changes leave texture budgets and target quality unchanged.

## Directional combat and modding

Copy [shortsword.cstyle](examples/shortsword.cstyle) to a mounted project asset folder and assign it to **Directional Combat → Style** on a host-controlled fighter root. Add a collider or hitboxes and a damage receiver. Keep +X forward. Give each weapon or fighting school its own asset. The four moves, animation cue strings, stamina costs, timing and reach are data. Editing those values requires the project to reload the asset and leaves engine source alone.

Host input or AI calls `Attack(CombatLane.Left)`, `Guard(CombatLane.Left)` or `LowerGuard()`. Left and right describe the incoming side from the defender's perspective. Validate player control in the game before calling. Hook `OnSwing` to play the named animation and `OnResolved` to show contact effects. The game supplies clips, input, team filtering in damage handling, health and client replication. A hit means physical contact, including scenery.

- Guard the incoming lane within the front 120 degrees. A fresh guard can parry once during its window. Switching sides during cooldown allows a block without a new parry. A parry staggers the attacker. Running out of guard stamina staggers the defender and lets the hit through.
- Guard early in windup to feint. The attack cost stays spent. Rest in Ready to regenerate stamina. Changing a weapon leaves the committed swing's damage, lane, reach and timing intact.
- Each committed swing uses one swept sphere along the selected lane at contact, including missed attacks. The game can use its own animated weapon traces or army simulation with the same `DirectionalRules.Resolve` decision and `CombatStyle.Move` data. Check `IsUsable()` on each move before accepting mod content. Invalid or nonfinite move values disable that attack.
- For distant armies, store plain move values and call the guard decision only for contacts. Avoid adding a component, physics body and animation controller to every distant soldier. The component is for individual actors. The engine does not automatically convert existing combat controllers or guarantee a particular crowd size.

When extending styles, keep existing field and lane names stable. Give new fields defaults for older assets. Add game-specific effects in the callbacks so other games can reuse the same rules.

## Sailing and naval combat

The **Romavium / Ships** component category provides reusable physics for scenes with an active **Water Body**. These components are opt-in. Existing custom ship controllers should keep their own force model unless you deliberately replace it.

1. Give the hull a dynamic Rigidbody and a solid collider. Put the origin at the waterline, with +X toward the bow and +Z up. Size the collider so its fully submerged displacement exceeds the loaded mass. Enable waves on the water for pitch and roll.
2. Add **Sailing Ship** on the hull. Set Water explicitly for a single sea or leave it empty to use the water under the keel. Supply world-space WindVelocity in inches per second. On the host, call `SetHelm(throttle, steering)` with sail exposure from 0 to 1 and steering from −1 to 1. Positive steering turns to port while moving forward.
3. Add a child at each muzzle. Aim its local +X down the barrel and add **Marine Cannon**. Call `Fire()` on the host after checking the player's authority. The gun inherits the muzzle velocity, applies recoil and traces one ballistic round at a time. Reload time and flight time both constrain the next shot.
4. Hook the gun's OnFired and OnImpact callbacks for effects. OnImpact reports a water splash separately. Hull damage uses the engine damage system. At zero health the ship loses buoyancy and raises OnSunk. The host can restore positive Health to enable buoyancy again.

Use a host-owned hull for multiplayer. Game code supplies input, permission checks, aiming, projectile presentation and networking of visual effects. This is a component library for new scenes, separate from any custom game water shader or navigation system.

## Editing animation in Movie Maker

In an editor scene, use the chevrons beside Play to pause and step to the previous or next frame at the project's frame rate. Stepping is disabled during recording.

In Keyframe Editor, select one or more keys, then right-click the timeline ruler and choose **Loop Selected Keys (±6 frames)**. The preview spans the earliest through the latest selected key, padded by six frames at both ends and clipped to the movie. The current playback speed is preserved. A speed of zero leaves the preview stationary. Right-click the ruler and choose **Clear** to remove the loop.

This replaces the existing preview range. Movie Maker also uses that range for video export, so clear it before exporting the full animation. The controls do not retime or overwrite the keys.

## Editor memory

The decoded preview cache targets 64 MiB and 512 entries. It can keep one larger preview. Shared icons, active widgets, native copies and on-disk PNGs are outside this estimate. The thumbnail queue reuses nodes, finishes pending file requests on removal or shutdown, and drops stale asset path mappings on rename. Large render scratch arrays shrink after 240 low-use retirements. Inactive recording slots release large storage after 240 unused extracts.

## Finding a slow frame

In a running project set `rom_dashboard 1` in the console to see frame, GPU, memory and streaming counters. Set it back to `0` to hide the overlay. It is independent of `cl_showfps`. The recorder normally retains the last 512 frames over 20 ms. Use `rom_slow_ms 16.667` for a tighter target or `rom_slow_ms 0` to stop recording.

1. Run `rom_slow_reset` before reproducing a stall.
2. Run `rom_slow_dump 5` to log the five most recent samples, newest first. With the editor's MCP endpoint active, `sbox-cli --call perf_slow_frames '{"count":5}'` also returns the threshold, total and cumulative tree depth dispatches.
3. Use `-romavium-report` for normal GPU sampling or `-romavium-hitches` for a separate diagnostic launch with continuous GPU timestamps and script compilation timing. Both start with a 60 FPS threshold, reserve 16,384 samples and log the ring at orderly shutdown. Check the retained and total counts in the header against the extracted rows. The UTC time marks the end of a sample. Render-thread scopes can cover work submitted earlier.

In these two modes, Gen0Collections, Gen1Collections and Gen2Collections count collections since the previous frame, including on-time frame boundaries. The first sample without a baseline leaves these fields empty. A higher-generation collection can increment the other counts too. ProcessAllocatedMiB estimates cumulative managed allocation across threads since process startup. Compare two readings to include intervening on-time frames. This value does not measure live memory or identify an allocation site.

For a long FrameStartMs, inspect JoinMs, StagedWritesMs, FrameCleanupMs, FrameServicesMs, TextureStreamingMs and PublishMs. These report-mode subdivisions overlap the parent. Staged writes and cleanup cover the render-thread handoff path only. Frame services include deferred device work and completed readbacks. Publish includes timing collection and any scheduled pipeline cache flush.

Within FrameServicesMs, RetirementMs measures cleanup of unheld models, materials, empty geometry pages and idle buffers. ModelsFreedThisFrame counts models released in that maintenance pass. ModelsFreedTotal is cumulative. IdleTexturesShrunkTotal and FinerTexturesShrunkTotal count textures reduced to their tail or a coarser requested level. Deltas between nonconsecutive samples include intervening frames.

During a diagnostic run, JoinedRender identifies the render frame that the game thread waited for. Its Frame can be earlier than the enclosing sample. If several draws were joined, the report keeps the one with the longest wait. A missing value means no completed handed-over draw was recorded for that sample. The route report expands these fields into columns beginning with JoinedRender. Use the nested WaitMs for this particular join. JoinMs can include other waits.

With `-romavium-report` or `-romavium-hitches`, `JoinedRender.RecordPass` names the longest single CPU command recording span among the joined draw's cameras. `RecordPassMs` measures one layer or one range of a split mesh pass. `RecordPassSegmentMs` is the enclosing segment. `RecordPassThread` is the managed thread ID. `RecordPassWorker` means the recording ran on another thread than the one that began recording. A missing name means no span was measured. These elapsed times include stalls. Worker totals overlap, and none of these timings measures GPU execution.

In the game checkout, run `python tools/rom_slow_frames.py path/to/game.log --game-log --frame 6379 --output frames.csv` with the frame ID you want. The report separates the waiting frame's GPU match from the joined render's match. It prints unknown for the latter if the corresponding frame was not retained. To compare an individual span to a wait, inspect the joined frame ID and the whole recording time first. A short recording cannot explain a much longer wait by itself.

When the joined draw captures screen-space reflections, `JoinedRender.ReflectionHistory` reports the longest history callback across cameras. `SetupMs`, `ResolveMs` and `MipsMs` partition its CPU elapsed time. `Width`, `Height`, `Ratio` and `Recreated` describe the viewport, downsampling and whether the history target needed allocation. The peak recording span and the peak history callback are selected independently. They can overlap and can come from different cameras. A missing history record means no sample is available.


For procedural meshes, check `JoinedRender.ReadBackCount` and `DenseReadBacks` on that same draw. The latter counts contiguous ranges copied straight from the single engine vertex stream. Other layouts retain their ordinary decoding. `ReadBackMs` includes geometry extraction and `ReadBackUploadMs` covers buffer creation and staging inside it. `ReadBackBytes` counts the vertex and index data sent to those buffers. These counters describe work on the recording thread of one retained draw. They exclude worker threads and GPU execution. A missing field means the capture predates this measurement.

The temporary buffers for a model awaiting its streamed mesh are still drawable in the frame that creates them. The renderer stages both writes together and queues their visibility barrier before the next graphics submission. The source stays alive through staging. Vertex order, material slots and index ranges are preserved.

CollectMs, PrepareMs, SetupMs, RecordMs and SubmitMs describe the cameras recorded for that draw. RecordWaitMs is inside RecordMs. WorkerRecordMs sums work across threads, which can exceed elapsed time. JitMs and AllocKiB refer to the drawing thread. Visible counts objects after CPU culling, and ForwardTriangles excludes the depth and shadow passes. The parent MatchedGpuMs belongs to the enclosing sample's frame ID. Never assume that GPU time belongs to a previous joined draw.

The expanded dashboard shows RAM in MiB for the entire process, including native allocations. The heap line measures managed memory only. The GPU memory row shows a dash if the driver reports no budget.

Compare scopes within a frame. Update, render, join, waits and named game work may overlap. Only `MatchedGpuMs` has an exact frame ID match. A null value means no matching timestamp arrived. Latest GPU and upload counters have separate frame numbers. Shader and pipeline counts are cumulative. A gap between samples may include several fast frames. If the measurements do not explain a stall, record its cause as unknown.

The UI, camera preparation, scene, post, output, acquire and frame-start counters measure CPU wall time. A frame can include several views. Use `-romavium-hitches` to log the longest component callback over half a millisecond, its phase and the bytes allocated on its thread during the call. Missing callback data stays null. This trace and image readbacks can change pacing.

## Checking spatial anti-aliasing

A game can set `Application.RenderSettings.SessionAntiAliasMode` and clear it with `null` on exit. It takes precedence for rendering without editing the saved video preference. The opt-in `-romavium-aa-input` experiment places CMAA2 before FSR 1 on eligible full-window, reduced-size, single-sample views. Confirm the input dimensions in the log. Other views retain the original filtering order.

Combine `-romavium-aa-input -romavium-aa-detail` to test CMAA2's extra sharpness preset on that input pass only. The detail flag alone has no effect. Compare repeated camera pans with both switches, input filtering alone and normal display filtering. Check both contrast and shimmer at the same render scale. Keep this experiment separate from frame-rate qualification.

In a standalone diagnostic launch with `-romavium-edges`, create `screenshots/edge-probe-1.request` when the intended view is ready. Use sequential numbers up to three. Each series takes eight display frames without filtering and eight with the requested filter after a short settling period. The filtered half also saves paired color data immediately before and after CMAA2. Files ending in `.half` contain four 16-bit floats per pixel and `.unorm` files contain four bytes per pixel. Allow at least 2 GB of free disk space. Remove the request files after shutdown. Never grade frame times from this launch.

To measure the result after FSR 1, combine `-romavium-edges -romavium-edges-upscaled -romavium-aa-input`. Add `-romavium-aa-detail` to test the detail variant. This replaces the small paired captures with full-resolution HDR pairs. The reference runs FSR 1 on a copy of the scene before CMAA2. Its partner comes from the regular filtered upscale of the same scene. Both precede tonemapping and UI. Use the separate window captures for visual inspection. They show different instants. If a view cannot run the requested input filter, discard incomplete pairs. The reference dispatch runs only during the diagnostic samples.

Add `-romavium-edges-display-control` to the paired upscale command to run standard CMAA2 on the reference at display resolution. Check for eight `Edge display control` log lines per sequence, with matching input size, display size and sharpness. Compare each before/after pair using the same motion estimate. The reference covers the filter and upscale only. Camera callbacks and UI still run once.

For a smaller motion study add `-romavium-edges-motion` to that command.
For RGBA16F targets each `.green16` file stores the original green component
as a half float in row order. The eight pairs per sequence retain the full
resolution. Only window frames 04 and 16 are saved in full color. At 1080p,
three such sequences occupy 237.3 MiB, plus filesystem overhead. Verify 16
planes and two window frames in each folder. Use regular captures for color
or full luminance comparisons. Neither mode is suitable for measuring FPS.

Projects can call `Sandbox.Diagnostics.PerformanceStats.ReportGameUpdate` once per world update on the main thread with the longest step and nonoverlapping terrain, town and actor totals in milliseconds. `ReportStreamingAllowance` reports the available and normal background budgets in milliseconds. Each frame renews the fraction, with a half-budget floor for progress. This affects regular background work and does not replace a game's own collision and loading priorities.

For an A/B check use `r_borealis_tree_cull 0` to bypass the static tree depth optimization and restore its previous value afterward. Compare the same scene, view and shadow quality. A dispatch count measures use of the path and says nothing about visual correctness or speed on its own.

## Verification limits

Offline compilation can catch source and shader errors. It cannot establish minimum hardware, frame rate, image quality or a leak-free editor. Before publishing performance claims, compare the same scene and camera route with the upstream revision, including the approach, first contact, close-up melee and an overhead view. Record CPU and GPU frame times, slow frames and peak VRAM. Check process memory after several identical open, play, stop and close cycles. Look for sustained growth after warm-up.

For source-only iteration after dependencies are available, use the following from the repository root. Full setup is still needed for a fresh checkout's content.

```powershell
$env:ROMAVIUM_MANAGED_LAUNCHER = '1'
dotnet run --project engine/Tools/SboxBuild/SboxBuild.csproj -- build --config Developer
Set-Location game
$env:FACEPUNCH_ENGINE = $PWD.Path
foreach ($name in 'borealis_gpu_driven_cull_cs', 'borealis_instance_cull_cs', 'borealis_meshlet_cull_cs') {
    .\bin\managed\ShaderCompiler.exe -slang -rebuild -only $name
}
```

### Painted opaque materials

Use the fork shader `shaders/romavium_painted.shader` on an opaque prop with a mipmapped colour texture. For a runtime sample use `Material.FromShader( Shader.Load( "shaders/romavium_painted.shader" ) )` and bind `g_tColor`. Use a separate material instance per distinct texture. Existing standard, foliage, character and terrain materials keep their own shaders.

BrushStrength controls the sharpening of magnified texels. At a footprint of one texel or larger, the offset is zero. SampleGrad receives the original scaled UV gradients, including across wrap boundaries. Pigment cools darker values and warms brighter ones. Set BrushStrength and Pigment to zero for the unmodified texture reference. Tile scales both coordinates and gradients. Matte sets roughness. The shader uses one anisotropic colour sample and the standard lighting path. It provides no transparent cutouts or normal maps.

The Quadro P3200 editor check rendered a 64 by 64 procedural wood texture at noon and dusk. Check motion and cost on a representative scene before assigning this shader to shipped materials. A local shader cook can be run from the fork game folder with `./bin/managed/ShaderCompiler.exe -slang -rebuild -only romavium_painted -assets ./core`.

### Fjordlight film

The optional core shader `shaders/romavium_fjord_film.shader` uses the existing Tonemapping.CurveMaterial hook on the dedicated Fjordlight camera. It expects a linear HDR ColorBuffer and the scene attribute FjordView (view index, light index, film active, reserved). Disable automatic exposure and the surface vignette while the film is active. Keep the default gameplay camera and gamma output unchanged.

The shader samples 12 bloom offsets and up to 24 shaft positions, sharing the centre read. It skips shafts outside their positive weight and in the gate view. On the test laptop the effect increased editor GPU time at 720p, so keep it optional. Run the shader compiler on this source after a clean checkout.
