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
- Models awaiting disposal keep their existing grace period. The renderer skips walking the release queue until the earliest possible expiry, then rechecks holders, pins and recent draws.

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
3. Use `-romavium-report` for normal GPU sampling or `-romavium-hitches` for a separate diagnostic launch with continuous GPU timestamps and script compilation timing. Both start with a 60 FPS threshold and log the ring at orderly shutdown. The UTC time marks the end of a sample. Render-thread scopes can cover work submitted earlier.

Compare scopes within a frame. Update, render, join, waits and named game work may overlap. Only `MatchedGpuMs` has an exact frame ID match. A null value means no matching timestamp arrived. Latest GPU and upload counters have separate frame numbers. Shader and pipeline counts are cumulative. A gap between samples may include several fast frames. If the measurements do not explain a stall, record its cause as unknown.

The UI, camera preparation, scene, post, output, acquire and frame-start counters measure CPU wall time. A frame can include several views. Use `-romavium-hitches` to log the longest component callback over half a millisecond, its phase and the bytes allocated on its thread during the call. Missing callback data stays null. This trace and image readbacks can change pacing.

## Checking spatial anti-aliasing

A game can set `Application.RenderSettings.SessionAntiAliasMode` and clear it with `null` on exit. It takes precedence for rendering without editing the saved video preference. The opt-in `-romavium-aa-input` experiment places CMAA2 before FSR 1 on eligible full-window, reduced-size, single-sample views. Confirm the input dimensions in the log. Other views retain the original filtering order.

In a standalone diagnostic launch with `-romavium-edges`, create `screenshots/edge-probe-1.request` when the intended view is ready. Use sequential numbers up to three. Each series takes eight display frames without filtering and eight with the requested filter after a short settling period. The filtered half also saves paired color data immediately before and after CMAA2. Files ending in `.half` contain four 16-bit floats per pixel and `.unorm` files contain four bytes per pixel. Allow at least 2 GB of free disk space. Remove the request files after shutdown. Never grade frame times from this launch.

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
