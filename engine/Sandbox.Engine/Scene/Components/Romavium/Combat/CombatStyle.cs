namespace Sandbox;

/// <summary>Left and right name the incoming lane as seen by the defender.</summary>
[Expose]
public enum CombatLane { Left, Right, Overhead, Thrust }

/// <summary>Times in seconds, distances in world inches. Animation is an optional game-defined cue.</summary>
[Expose]
public struct CombatMove
{
	public CombatMove() { }
	public string Animation { get; set; } = "";
	[Range( 0.05f, 5 )] public float Windup { get; set; } = 0.32f;
	[Range( 0.05f, 5 )] public float Recovery { get; set; } = 0.4f;
	[Range( 1, 300 )] public float Reach { get; set; } = 70;
	[Range( 0, 16 )] public float Radius { get; set; } = 6;
	[Range( 0, 10000 )] public float Damage { get; set; } = 25;
	[Range( 0, 100 )] public float Cost { get; set; } = 15;
	[Range( 0, 100 )] public float GuardCost { get; set; } = 20;

	public readonly bool IsUsable() =>
		Windup is >= 0.05f and <= 5 && Recovery is >= 0.05f and <= 5 &&
		Reach is >= 1 and <= 300 && Radius is >= 0 and <= 16 &&
		Damage is >= 0 and <= 10000 && Cost is >= 0 and <= 100 && GuardCost is >= 0 and <= 100;
}

/// <summary>Reusable weapon or fighting school. Assign to any host-controlled fighter.</summary>
[Expose, AssetType( Name = "Combat Style", Extension = "cstyle", Category = "Romavium" )]
public sealed class CombatStyle : GameResource
{
	public CombatMove Left { get; set; } = new();
	public CombatMove Right { get; set; } = new();
	public CombatMove Overhead { get; set; } = new() { Damage = 38, Windup = 0.5f, GuardCost = 35 };
	public CombatMove Thrust { get; set; } = new() { Radius = 3, Reach = 85, Damage = 20 };
	[Range( 0, 0.5f )] public float ParrySeconds { get; set; } = 0.13f;
	[Range( 0.5f, 5 )] public float ParryCooldown { get; set; } = 0.65f;
	[Range( 0, 1 )] public float FeintFraction { get; set; } = 0.6f;
	[Range( 0, 100 )] public float RegenPerSecond { get; set; } = 18;
	[Range( 0.05f, 5 )] public float StaggerSeconds { get; set; } = 0.65f;

	/// <summary>Use bounded combat timings even when loading a hand-edited resource.</summary>
	public float ParryWindow() => ParrySeconds is >= 0 and <= 0.5f ? ParrySeconds : 0.13f;
	public float ParryRetry() => ParryCooldown is >= 0.5f and <= 5 ? ParryCooldown : 0.65f;

	public CombatMove Move( CombatLane lane ) => lane switch
	{
		CombatLane.Left => Left,
		CombatLane.Right => Right,
		CombatLane.Overhead => Overhead,
		CombatLane.Thrust => Thrust,
		_ => default
	};
}
