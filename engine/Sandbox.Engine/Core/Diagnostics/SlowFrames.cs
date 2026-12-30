using Sandbox.Utility;
using T = Sandbox.Diagnostics.PerformanceStats.Timings;

namespace Sandbox.Diagnostics;

public static partial class PerformanceStats
{
	/// <summary>Share temporary pressure with background model creation and upload. Renew once per game frame.</summary>
	public static void ReportStreamingAllowance( double availableMs, double normalMs )
	{
		if ( !ThreadSafe.IsMainThread || !(normalMs > 0) || !double.IsFinite( normalMs ) || !double.IsFinite( availableMs ) ) return;
		SlowFrames.Allowance = Math.Min( SlowFrames.Allowance, (float)Math.Clamp( availableMs / normalMs, 0.5, 1 ) );
	}

	/// <summary>
	/// Report the longest main-thread game step and the major workload totals once per world update.
	/// These times overlap the update and must not be added to it.
	/// </summary>
	public static void ReportGameUpdate( string name, double milliseconds, double terrainMs, double townMs, double actorMs )
	{
		if ( !ThreadSafe.IsMainThread || name is not { Length: > 0 and <= 80 } || !double.IsFinite( milliseconds )
			|| !double.IsFinite( terrainMs + townMs + actorMs ) || Math.Min( terrainMs, Math.Min( townMs, actorMs ) ) < 0 ) return;
		SlowFrames.Note( name, milliseconds, terrainMs, townMs, actorMs );
	}
}

/// <summary>
/// Main-thread flight recorder. Copy the just-sampled scopes before the next frame flips them.
/// Keep GPU and upload samples labelled separately because their clocks can lag the game.
/// </summary>
[SkipHotload]
internal static class SlowFrames
{
	// The draw a join waited for can belong to a different game frame. These counters
	// include the handed-over cameras. RecordWait is nested and worker times can overlap.
	internal readonly record struct JoinedDraw(
		ulong Frame, double WaitMs, double JitMs, double AllocKiB,
		int Cameras, int Visible, int DrawCalls, int Instances, long ForwardTriangles,
		double CollectMs, double PrepareMs, double SetupMs, double RecordMs,
		double RecordWaitMs, double SubmitMs, double WorkerRecordMs )
	{
		public Rendering.ManagedFrameCounters.HistoryTiming? ReflectionHistory { get; init; }
		public string RecordPass { get; init; }
		public double RecordPassMs { get; init; }
		public double RecordPassSegmentMs { get; init; }
		public int RecordPassThread { get; init; }
		public bool RecordPassWorker { get; init; }
		public int ReadBackCount { get; init; }
		public int DenseReadBacks { get; init; }
		public long ReadBackBytes { get; init; }
		public double ReadBackMs { get; init; }
		public double ReadBackUploadMs { get; init; }

		internal static JoinedDraw From( ulong frame, in Rendering.ManagedFrameCounters c, double jitMs, double allocKiB )
			=> new( frame, 0, jitMs, allocKiB, c.Renders, c.ObjectsVisible, c.TotalDraws, c.Instances, c.Triangles,
				c.CollectMs, c.PrepareMs, c.SetupMs, c.RecordMs, c.RecordWaitMs, c.SubmitMs, c.WorkerRecordMs )
			{
				ReflectionHistory = c.ReflectionHistory.TotalMs > 0 ? c.ReflectionHistory : null,
				RecordPass = c.RecordPass, RecordPassMs = c.RecordPassMs, RecordPassSegmentMs = c.RecordPassSegmentMs,
				RecordPassThread = c.RecordPassThread, RecordPassWorker = c.RecordPassWorker
			};
	}

	static JoinedDraw? joinedDraw;

	internal static void NoteJoinedDraw( JoinedDraw draw, double waitMs )
	{
		if ( !report || draw.Frame == 0 || !double.IsFinite( waitMs ) || waitMs < 0 ) return;
		if ( joinedDraw is { } previous && previous.WaitMs > waitMs ) return;
		joinedDraw = draw with { WaitMs = waitMs };
	}

	internal readonly record struct Sample(
		ulong Frame, double Seconds, DateTime EndUtc, bool Loading, float FrameMs, float IdleMs,
		float MainCpuMs, float RenderCpuMs, float DrawMs, double? ScriptCompileMs,
		float UpdateMs, float RenderMs, float AsyncMs, float PhysicsMs, float AnimationMs,
		float JoinMs, float RenderWaitMs, float PresentMs, float CompileMs,
		float UiMs, float CameraPrepareMs, float CameraSceneMs, float CameraPostMs, float CameraOutputMs, float AcquireAheadMs, float FrameStartMs,
		float GcMs, float AllocKiB, string GameStep, double StepMs, double TerrainMs, double TownMs, double ActorMs, float StreamingFraction,
		uint LatestGpuFrame, float LatestGpuMs, float? MatchedGpuMs, long UploadFrame, long UploadBytes, int PendingModels,
		int ShaderCompilesTotal, int PipelinesMadeTotal, int PipelinesPending, double PipelineWaitMs,
		double? MainJitMs, double? ProcessJitMs, double? MainAllocKiB, long TreeDepthDispatchesTotal,
		string ComponentType, string ComponentPhase, double? ComponentMs, double? ComponentAllocKiB,
		int? Gen0Collections, int? Gen1Collections, int? Gen2Collections, double? ProcessAllocatedMiB,
		float StagedWritesMs, float FrameCleanupMs, float FrameServicesMs, float TextureStreamingMs, float PublishMs,
		int ModelsFreedTotal, int IdleTexturesShrunkTotal, int FinerTexturesShrunkTotal,
		int ModelsFreedThisFrame, float RetirementMs, JoinedDraw? JoinedRender );

	// Keep the regular recorder small. A diagnostic launch must also retain the
	// opening and transitions when the menu or an unfocused window runs at 30 Hz.
	static readonly Sample[] records;
	static int Capacity => records.Length;
	static readonly T join = T.Get( "Borealis.Vulkan frame join" );
	static readonly T wait = T.Get( "Borealis main waits for the render thread" );
	static readonly T present = T.Get( "Borealis.Vulkan window present" );
	static readonly T compile = T.Get( "Borealis render thread compiles" );
	static readonly T mainCpu = T.Get( "Borealis main thread CPU" );
	static readonly T renderCpu = T.Get( "Borealis render thread CPU" );
	static readonly T draw = T.Get( "Borealis render thread draw" );
	// These CPU scopes overlap draw and join. They describe wall time, not exclusive GPU time.
	static readonly T prepare = T.Get( "Borealis.Vulkan camera prepare" );
	static readonly T scene = T.Get( "Borealis.Vulkan camera scene" );
	static readonly T post = T.Get( "Borealis.Vulkan camera post" );
	static readonly T output = T.Get( "Borealis.Vulkan camera output" );
	static readonly T acquire = T.Get( "Borealis.Vulkan window acquire ahead" );
	static readonly T start = T.Get( "Borealis.Vulkan frame start" );
	internal static readonly T StagedWrites = T.Get( "Borealis.Vulkan staged writes" );
	internal static readonly T FrameCleanup = T.Get( "Borealis.Vulkan frame cleanup" );
	internal static readonly T FrameServices = T.Get( "Borealis.Vulkan frame services" );
	internal static readonly T TextureStreaming = T.Get( "Borealis.Vulkan texture streaming" );
	internal static readonly T Publish = T.Get( "Borealis.Vulkan publish and readback" );
	static int next, count;
	static string step;
	static double stepMs;
	static double terrainMs, townMs, actorMs;
	internal static float Allowance = 1;
	static bool dumped;
	internal static readonly bool Trace = CommandLine.HasSwitch( "-romavium-hitches" );
	// Reporting only reads the regular counters. File/log work starts after the route has finished.
	static readonly bool report = Trace || CommandLine.HasSwitch( "-romavium-report" );
	internal static bool Reporting => report;
	internal static double? ScriptCompileMs;
	static uint lastGpuFrame;
	static double previousWaitMs;
	static long previousMainJit, previousProcessJit, previousBytes;
	static int previousGen0, previousGen1, previousGen2;
	static bool haveCounters;
	static string componentType, componentPhase;
	static double componentMs, componentAllocKiB;
	internal static double LastStreamingMs { get; private set; }

	// Only used by the diagnostic component loop. Keep a name, never a reference to an unloaded scene or assembly.
	internal static void NoteComponent( Component component, string phase, long start, long bytesAtStart )
	{
		double ms = System.Diagnostics.Stopwatch.GetElapsedTime( start ).TotalMilliseconds;
		if ( ms < 0.5 || ms <= componentMs ) return;
		componentAllocKiB = Math.Max( 0, GC.GetAllocatedBytesForCurrentThread() - bytesAtStart ) / 1024.0;
		componentMs = ms;
		componentType = component.GetType().Name;
		componentPhase = phase;
	}

	[ConVar( "rom_slow_ms", Min = 0, Max = 1000, Help = "Record frames over this many milliseconds, 0 disables capture" )]
	internal static float Threshold { get; set; } = 20;

	static SlowFrames()
	{
		records = new Sample[report ? 16384 : 512];
		if ( report ) Threshold = 1000f / 60;
	}

	internal static long Total { get; private set; }
	internal static Sample Latest => count == 0 ? default : records[(next + Capacity - 1) % Capacity];

	internal static void Note( string name, double ms, double terrain, double towns, double actors )
	{
		terrainMs += terrain;
		townMs += towns;
		actorMs += actors;
		if ( ms <= stepMs ) return;
		step = name;
		stepMs = ms;
	}

	internal static void Capture( DevTools.FrameHistory frames, long allocated, int gen0, int gen1, int gen2 )
	{
		var services = (RenderBackend.Default as BorealisVulkanRenderBackend)?.Services;
		// A paused or unloaded game cannot leave the renderer throttled.
		if ( services != null ) services.GameLoadFraction = Allowance;
		LastStreamingMs = terrainMs + townMs;
		if ( services != null && lastGpuFrame != PerformanceStats.GpuFrameNumber )
		{
			lastGpuFrame = PerformanceStats.GpuFrameNumber;
			MatchGpu( lastGpuFrame, PerformanceStats.GpuFrametime );
		}
		var waitMs = services?.Gpu.PipelineWaitMs ?? 0;
		if ( Threshold > 0 )
		{
			// Deltas need an adjacent baseline even when the previous frame wasn't slow.
			// Process time can exceed wall time and includes main-thread compilation.
			long main = System.Runtime.JitInfo.GetCompilationTime( true ).Ticks;
			long process = System.Runtime.JitInfo.GetCompilationTime( false ).Ticks;
			long bytes = GC.GetAllocatedBytesForCurrentThread();
			if ( frames.FrameMs( 0 ) > Threshold )
				Store( frames, services, Math.Max( 0, waitMs - previousWaitMs ),
					haveCounters && main >= previousMainJit ? (main - previousMainJit) / (double)TimeSpan.TicksPerMillisecond : null,
					haveCounters && process >= previousProcessJit ? (process - previousProcessJit) / (double)TimeSpan.TicksPerMillisecond : null,
					haveCounters && bytes >= previousBytes ? (bytes - previousBytes) / 1024.0 : null,
					report && haveCounters ? gen0 - previousGen0 : null,
					report && haveCounters ? gen1 - previousGen1 : null,
					report && haveCounters ? gen2 - previousGen2 : null, allocated );
			previousGen0 = gen0;
			previousGen1 = gen1;
			previousGen2 = gen2;
			previousMainJit = main;
			previousProcessJit = process;
			previousBytes = bytes;
			haveCounters = true;
		}
		else haveCounters = false;
		joinedDraw = null;
		componentType = componentPhase = null;
		componentMs = 0;
		previousWaitMs = waitMs;
		step = null;
		terrainMs = townMs = actorMs = stepMs = 0;
		Allowance = 1;
	}

	// Borealis stamps the timer with the engine frame at FollowFrame / handover.
	// A skipped timestamp is missing evidence. Never substitute a nearby sample.
	static void MatchGpu( uint frame, float ms )
	{
		if ( frame == 0 || ms <= 0 || !float.IsFinite( ms ) ) return;
		for ( int age = 0; age < count; age++ )
		{
			ref var sample = ref records[(next + Capacity - 1 - age) % Capacity];
			if ( sample.Frame < frame ) break;
			if ( sample.Frame != frame ) continue;
			sample = sample with { MatchedGpuMs = ms };
			break;
		}
	}

	static void Store( DevTools.FrameHistory frames, Borealis.Backend.BackendDevice services, double pipelineWaitMs,
		double? mainJitMs, double? processJitMs, double? mainAllocKiB, int? gen0, int? gen1, int? gen2, long allocated )
	{
		var uploads = services?.Uploads;
		var pipelines = services?.Gpu.DeferredPipelines ?? default;
		records[next] = new Sample( Application.FrameCount, RealTime.NowDouble, DateTime.UtcNow, LoadingScreen.IsVisible,
			frames.FrameMs( 0 ), frames.IdleMs( 0 ), mainCpu.CurrentMs, renderCpu.CurrentMs, draw.CurrentMs, ScriptCompileMs,
			T.Update.CurrentMs, T.Render.CurrentMs,
			T.Async.CurrentMs, T.Physics.CurrentMs, T.Animation.CurrentMs,
			join.CurrentMs, wait.CurrentMs, present.CurrentMs, compile.CurrentMs,
			T.Ui.CurrentMs, prepare.CurrentMs, scene.CurrentMs, post.CurrentMs, output.CurrentMs, acquire.CurrentMs, start.CurrentMs,
			frames.GcMs( 0 ), frames.AllocKb( 0 ), step, stepMs, terrainMs, townMs, actorMs, Allowance,
			PerformanceStats.GpuFrameNumber, PerformanceStats.GpuFrametime, null,
			uploads?.Frames ?? 0, uploads?.FrameSpent ?? 0, services?.ModelReadsPending ?? 0,
			Borealis.Backend.RuntimeShaderCompiles.Total, pipelines.Made, pipelines.Pending, pipelineWaitMs,
			mainJitMs, processJitMs, mainAllocKiB, services == null ? 0 : BorealisVulkanRenderBackend.TreeDispatches,
			componentType, componentPhase, componentMs > 0 ? componentMs : null, componentMs > 0 ? componentAllocKiB : null,
			gen0, gen1, gen2, report ? allocated / 1048576.0 : null,
			StagedWrites.CurrentMs, FrameCleanup.CurrentMs, FrameServices.CurrentMs, TextureStreaming.CurrentMs, Publish.CurrentMs,
			services?.ModelsFreed ?? 0, services?.IdleTexturesShrunk ?? 0, services?.FinerTexturesShrunk ?? 0,
			services?.LastModelsFreed ?? 0, services?.LastRetirementMs ?? 0, joinedDraw );
		next = (next + 1) % Capacity;
		count = Math.Min( count + 1, Capacity );
		Total++;
	}

	internal static Sample[] Recent( int limit )
	{
		var samples = new Sample[Math.Clamp( limit, 0, count )];
		for ( int i = 0; i < samples.Length; ++i )
			samples[i] = records[(next + Capacity - 1 - i) % Capacity];
		return samples;
	}

	[ConCmd( "rom_slow_reset", Help = "Clear recorded slow frames before a new run" )]
	internal static void Reset()
	{
		Array.Clear( records );
		next = count = 0;
		Total = 0;
		joinedDraw = null;
		haveCounters = false;
		componentType = componentPhase = null;
		componentMs = 0;
		step = null;
		terrainMs = townMs = actorMs = stepMs = 0;
	}

	[ConCmd( "rom_slow_dump", Help = "Log recent slow frames as JSON, newest first" )]
	internal static void Dump( int limit = 20 )
	{
		int length = Math.Clamp( limit, 0, count );
		Log.Info( $"rom slow frames: {length} of {Total} recorded" );
		for ( int i = 0; i < length; ++i )
			Log.Info( "rom slow: " + System.Text.Json.JsonSerializer.Serialize( records[(next + Capacity - 1 - i) % Capacity] ) );
	}

	internal static void OnQuit()
	{
		if ( dumped || !report ) return;
		dumped = true;
		Log.Info( $"rom tree depth dispatches: {BorealisVulkanRenderBackend.TreeDispatches}" );
		Dump( Capacity );
	}
}
