namespace Sandbox;

/// <summary>
/// Shared wind sample for a fleet on a local horizontal plane. Use one per weather region
/// and simulation step. A game supplies its own rig coefficients and hull dynamics.
/// </summary>
[Expose]
public readonly struct SailingWind
{
	/// <summary>Direction of flow in degrees counterclockwise from +X.</summary>
	public float Toward { get; }

	/// <summary>Wind speed in metres per second, also available to instruments.</summary>
	public float Speed { get; }

	/// <summary>Horizontal wind velocity in metres per second.</summary>
	public Vector2 Velocity { get; }

	/// <summary>Dynamic pressure in pascals.</summary>
	public float Pressure { get; }

	public SailingWind( float toward, float speed, float density = 1.225f )
	{
		Toward = float.IsFinite( toward ) ? toward : 0;
		if ( !float.IsFinite( speed ) || speed <= 0 ) return;
		Speed = speed;
		float radians = Toward * (MathF.PI / 180);
		Velocity = new Vector2( MathF.Cos( radians ), MathF.Sin( radians ) ) * speed;
		float pressure = 0.5f * density * speed * speed;
		Pressure = float.IsFinite( pressure ) && pressure > 0 ? pressure : 0;
	}

	/// <summary>
	/// Combine two exposed sail groups with different drive coefficients and common side load.
	/// Pressure in pascals and area in square metres give forward and lateral forces in newtons.
	/// A signed side coefficient selects the tack.
	/// </summary>
	public static Vector2 Resolve( float pressure, float area, float drive, float side,
		float secondArea = 0, float secondDrive = 0 )
	{
		if ( !(pressure > 0) ) return Vector2.Zero;
		float forward = pressure * area * drive + pressure * secondArea * secondDrive;
		float lateral = pressure * (area + secondArea) * side;
		return float.IsFinite( forward ) && float.IsFinite( lateral )
			? new Vector2( forward, lateral ) : Vector2.Zero;
	}
}
