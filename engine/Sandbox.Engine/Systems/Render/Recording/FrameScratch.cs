using System.Runtime.CompilerServices;

namespace Sandbox.Rendering;

/// <summary>
/// Keep hot scratch storage, but give a battle or a large editor preview's high-water mark back
/// after sustained low demand. Only call after the last reader has finished with the array.
/// </summary>
internal struct FrameScratch
{
	internal const int QuietUses = 240;
	const int FloorBytes = 1 << 20;
	int quiet, peak;

	internal void Retire<T>( ref T[] storage, int used ) where T : unmanaged
	{
		if ( storage.Length < FloorBytes / Unsafe.SizeOf<T>() || used > storage.Length / 4 )
		{
			quiet = peak = 0;
			return;
		}

		peak = Math.Max( peak, used );
		if ( ++quiet < QuietUses ) return;

		// None of the old contents survive retirement. Keep headroom for the normal variation
		// between frames, without copying or clearing several megabytes of unused capacity.
		storage = peak == 0 ? [] : GC.AllocateUninitializedArray<T>( peak * 2 );
		quiet = peak = 0;
	}
}
