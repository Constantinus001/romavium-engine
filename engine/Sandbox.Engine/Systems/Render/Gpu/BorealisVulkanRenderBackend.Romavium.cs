namespace Sandbox;

internal sealed partial class BorealisVulkanRenderBackend
{
	enum RenderProfile
	{
		Standard,
		Laptop,
		Low
	}

	RenderProfile romaviumProfile;

	// Query the adapter actually selected by Vulkan. An integrated adapter can report a large
	// system-memory heap that should not be treated as dedicated graphics memory.
	static RenderProfile ChooseProfile( Borealis.Vulkan.AdapterInfo adapter )
	{
		const ulong GiB = 1UL << 30;
		if ( Utility.CommandLine.HasSwitch( "-romavium-standard" ) ) return RenderProfile.Standard;
		if ( Utility.CommandLine.HasSwitch( "-romavium-low" ) ) return RenderProfile.Low;
		if ( Utility.CommandLine.HasSwitch( "-romavium-laptop" ) ) return RenderProfile.Laptop;
		if ( adapter.Software ) return RenderProfile.Standard;
		if ( adapter.Integrated ) return RenderProfile.Low;
		if ( !adapter.Discrete || adapter.DeviceLocalBytes == 0 ) return RenderProfile.Standard;
		// Vulkan's device-local total includes small auxiliary heaps on some drivers.
		// A 6 GiB Quadro P3200 reports 6237 MiB. Allow for those heaps at the
		// laptop boundary without changing which cards get Low's texture cap.
		const ulong heapAllowance = 128UL << 20;
		if ( adapter.DeviceLocalBytes <= 4 * GiB ) return RenderProfile.Low;
		return adapter.DeviceLocalBytes <= 6 * GiB + heapAllowance ? RenderProfile.Laptop : RenderProfile.Standard;
	}

	/// <summary>Apply the selected streaming limits once, before the first scene starts loading.</summary>
	internal void ConfigureRomavium()
	{
		var adapter = Device.Adapter;
		romaviumProfile = ChooseProfile( adapter );
		Log.Info( $"Romavium renderer: {romaviumProfile} on {adapter.Name} ({adapter.DeviceLocalBytes >> 20} MiB device local)" );
		if ( romaviumProfile == RenderProfile.Standard ) return;

		// Protect time for simulation and leave room for render targets, dynamic geometry and editor
		// viewports. Loading screens have separate budgets and can still use all available throughput.
		bool low = romaviumProfile == RenderProfile.Low;
		Services.LoadBudgetMs = low ? 2 : 3;
		Services.LoadBudgetShare = low ? 0.10 : 0.15;
		Services.LoadBudgetMaxMs = low ? 5 : 8;
		Services.ModelRetirementsPerFrame = low ? 8 : 16;
		Services.LoadUploadBytes = (low ? 8L : 16L) << 20;
		Services.Uploads.HeadroomBytes = (low ? 384L : 768L) << 20;

		// Leave at least three quarters of a small heap for everything except streamed textures.
		// Honour the user's explicit texture budget and any stricter texture-quality setting.
		if ( low && Services.StreamTextures )
		{
			Services.Streamer.PreferVisibleDetail = true;
			Services.Streamer.IdleSeconds = 8;
			if ( Services.TextureBudgetBytes == 0 )
			{
				ulong bytes = adapter.DeviceLocalBytes;
				Services.TextureBudgetBytes = bytes == 0 ? 512L << 20 : (long)Math.Min( bytes / 4, 1024UL << 20 );
			}
		}

		LimitTextureSize();
	}
}
