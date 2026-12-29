using Sandbox.Utility;
using static Sandbox.Component;

namespace Sandbox;

public partial class Scene
{
	/// <summary>
	/// The component tick loop while a profiler capture records, with a scope per component type.
	/// </summary>
	void TickComponentsProfiled( HashSetEx<Component> components, TickPhase phase )
	{
		foreach ( var c in components.EnumerateLocked( phase == TickPhase.Update ) )
		{
			if ( phase == TickPhase.FixedUpdate && !c.IsValid() ) continue;

			using var cpu = Profiler.ScopesActive ? c.GetTickProfileScope( phase ).Start() : default;
			long bytes = Diagnostics.SlowFrames.Trace ? GC.GetAllocatedBytesForCurrentThread() : 0;
			long start = Diagnostics.SlowFrames.Trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
			switch ( phase )
			{
				case TickPhase.Update: c.InternalUpdate(); break;
				case TickPhase.FixedUpdate: c.InternalFixedUpdate(); break;
				case TickPhase.PreRender: c.OnPreRenderInternal(); break;
			}
			if ( Diagnostics.SlowFrames.Trace )
				Diagnostics.SlowFrames.NoteComponent( c, phase switch
				{
					TickPhase.Update => "Update",
					TickPhase.FixedUpdate => "FixedUpdate",
					_ => "PreRender"
				}, start, bytes );
		}
	}
}
