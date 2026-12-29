using System.IO;

namespace Sandbox;

/// <summary>
/// Opt-in standalone motion study. Capture the finished game window before presentation, including upscaling.
/// Only the diagnostic process bypasses the selected spatial filter for the first part of each sample.
/// Never change saved settings. Exclude this process from timing comparisons.
/// </summary>
internal static class EdgeProbe
{
	internal static readonly bool Enabled = Application.IsStandalone && Utility.CommandLine.HasSwitch( "-romavium-edges" );
	internal static bool FilterRan;
	internal static bool SkipFilter => remaining > Half;
	const int Half = 12, MaxSeries = 3;
	static int remaining, series, poll;
	static string directory;

	// Capture identical pixels around the actual filter. The paired samples
	// exclude upscaling, camera motion between variants and UI changes.
	internal static void Sample( Texture color, bool after )
	{
		if ( remaining is <= 0 or > Half - 4 || FilterRan ) return;
		if ( Graphics.Backend is not BorealisVulkanRenderBackend gpu ) return;
		int w = color.Width, h = color.Height;
		if ( w <= 0 || h <= 0 || (long)w * h > 1920 * 1080 ) return;
		var path = Path.Combine( directory, $"{2 * Half - remaining:D2}-{w}x{h}-{(after ? "after" : "before")}" );
		gpu.ReadTextureAsync( color, pixels =>
		{
			if ( pixels.Length != w * h * 8 && pixels.Length != w * h * 4 ) return;
			try
			{
				string suffix = pixels.Length == w * h * 8 ? ".half" : ".unorm";
				using var file = new FileStream( path + suffix, FileMode.CreateNew, FileAccess.Write, FileShare.None );
				file.Write( pixels );
			}
			catch ( IOException e ) { Log.Warning( $"Edge pair unavailable: {e.Message}" ); }
			catch ( UnauthorizedAccessException e ) { Log.Warning( $"Edge pair denied: {e.Message}" ); }
		} );
	}

	// The camera and overlay run in order on the render thread. The next frame sees the new state.
	internal static void EndFrame()
	{
		bool filtered = FilterRan;
		FilterRan = false;
		if ( remaining == 0 )
		{
			if ( series >= MaxSeries || ++poll % 12 != 0 ) return;
			if ( !File.Exists( $"screenshots/edge-probe-{series + 1}.request" ) ) return;
			try
			{
				directory = Path.Combine( "screenshots", $"edges-{++series}-{Guid.NewGuid():N}" );
				Directory.CreateDirectory( directory );
				Log.Info( $"Edge probe started in {directory}. Timing invalid during this run." );
				remaining = 2 * Half;
			}
			catch ( Exception e )
			{
				series = MaxSeries;
				Log.Warning( $"Edge probe unavailable: {e.Message}" );
			}
			return;
		}

		int frame = 2 * Half - remaining--;
		if ( frame % Half < 4 ) return; // allow four frames after the switch
		if ( Graphics.Backend is not BorealisVulkanRenderBackend gpu || BorealisVulkanWindow.Drawing?.Target is not { } target ) return;
		int w = target.Width, h = target.Height;
		if ( w <= 0 || h <= 0 || (long)w * h > 1920 * 1080 ) return;
		string path = Path.Combine( directory, $"{frame:D2}-{w}x{h}-{(filtered ? "cmaa2" : "off")}.rgba" );
		gpu.ReadTextureAsync( target, pixels =>
		{
			if ( pixels.Length != w * h * 4 ) return;
			try
			{
				using var file = new FileStream( path, FileMode.CreateNew, FileAccess.Write, FileShare.None );
				file.Write( pixels );
			}
			catch ( IOException e ) { Log.Warning( $"Edge probe readback failed: {e.Message}" ); }
			catch ( UnauthorizedAccessException e ) { Log.Warning( $"Edge probe write denied: {e.Message}" ); }
		} );
	}
}
