namespace Sandbox;

[Expose]
public enum MeleePhase { Ready, Guard, Windup, Recovery, Stagger }

[Expose]
public enum MeleeResult { Miss, Hit, Block, Parry, GuardBreak }

/// <summary>Shared guard decision for individual fighters and batched simulations. Facing is a unit-vector dot product.</summary>
[Expose]
public static class DirectionalRules
{
	public static MeleeResult Resolve( CombatLane incoming, CombatLane guard, bool guarding, float facing,
		bool parrying, float stamina, float guardCost ) =>
		ResolveContact( incoming, guard, guarding, facing, 0.5, parrying, stamina, parrying ? 0 : guardCost );

	/// <summary>
	/// Resolve an existing contact without a scene trace. Pass the cosine of the guard half-angle,
	/// and the final stamina cost for this particular block or timed parry. This never spends stamina.
	/// </summary>
	public static MeleeResult ResolveContact( CombatLane incoming, CombatLane guard, bool guarding,
		double facing, double minimumFacing, bool parrying, float stamina, float cost, bool includeEdge = true )
	{
		if ( !guarding || incoming != guard || !(includeEdge ? facing >= minimumFacing : facing > minimumFacing) )
			return MeleeResult.Hit;
		if ( !(stamina >= cost) ) return MeleeResult.GuardBreak;
		return parrying ? MeleeResult.Parry : MeleeResult.Block;
	}
}

/// <summary>Optional host-side contact adapter. Place on the fighter root with +X forward.</summary>
[Expose, Title( "Directional Combat" ), Category( "Romavium/Combat" ), Icon( "shield" )]
public sealed class DirectionalCombat : Component
{
	[Property] public CombatStyle Style { get; set; }
	[Property, Range( 0, 200 )] public float StrikeHeight { get; set; } = 45;
	[Property] public Action<CombatLane, string> OnSwing { get; set; }
	[Property] public Action<MeleeResult, GameObject> OnResolved { get; set; }
	public MeleePhase Phase { get; private set; }
	public CombatLane Lane { get; private set; }
	public float Stamina { get; private set; } = 100;
	public CombatMove CurrentMove => swing;

	CombatMove swing;
	double deadline, feintUntil, parryUntil, nextParry;
	bool Authoritative => Active && Networking.IsHost && !IsProxy;
	static float Tune( float value, float min, float max, float fallback ) =>
		float.IsFinite( value ) ? Math.Clamp( value, min, max ) : fallback;

	[ActionGraphInclude]
	public bool Attack( CombatLane lane )
	{
		if ( !Authoritative || Phase is not (MeleePhase.Ready or MeleePhase.Guard) || !Style.IsValid() ) return false;
		var move = Style.Move( lane );
		if ( !move.IsUsable() || Stamina < move.Cost ) return false;

		swing = move;
		Lane = lane;
		Phase = MeleePhase.Windup;
		Stamina -= move.Cost;
		deadline = Time.NowDouble + move.Windup;
		feintUntil = Time.NowDouble + move.Windup * Tune( Style.FeintFraction, 0, 1, 0.6f );
		OnSwing?.Invoke( lane, move.Animation ?? "" );
		return true;
	}

	/// <summary>Guard during early windup to feint. Repeating the same lane never refreshes a parry.</summary>
	[ActionGraphInclude]
	public bool Guard( CombatLane lane )
	{
		if ( !Authoritative || !Style.IsValid() || !Style.Move( lane ).IsUsable() ) return false;
		var now = Time.NowDouble;
		if ( Phase == MeleePhase.Guard && Lane == lane ) return true;
		if ( Phase is not (MeleePhase.Ready or MeleePhase.Guard) &&
			!(Phase == MeleePhase.Windup && now < feintUntil) ) return false;

		Lane = lane;
		Phase = MeleePhase.Guard;
		parryUntil = now;
		if ( now >= nextParry )
		{
			parryUntil += Style.ParryWindow();
			nextParry = now + Style.ParryRetry();
		}
		return true;
	}

	[ActionGraphInclude]
	public void LowerGuard()
	{
		if ( Authoritative && Phase == MeleePhase.Guard ) Phase = MeleePhase.Ready;
	}

	protected override void OnDisabled() => Phase = MeleePhase.Ready;

	protected override void OnFixedUpdate()
	{
		if ( Phase == MeleePhase.Ready && Stamina >= 100 ) return;
		if ( !Authoritative )
		{
			Phase = MeleePhase.Ready;
			return;
		}

		if ( Phase == MeleePhase.Ready )
		{
			float rate = Style.IsValid() ? Tune( Style.RegenPerSecond, 0, 100, 18 ) : 18;
			Stamina = Math.Min( 100, Stamina + Time.Delta * rate );
			return;
		}

		if ( Phase == MeleePhase.Guard || Time.NowDouble < deadline ) return;
		if ( Phase != MeleePhase.Windup )
		{
			Phase = MeleePhase.Ready;
			return;
		}

		// Commit before tracing or dispatching game callbacks. A hitch cannot repeat the hit.
		Phase = MeleePhase.Recovery;
		deadline = Time.NowDouble + swing.Recovery;
		Strike();
	}

	void Stagger()
	{
		Phase = MeleePhase.Stagger;
		deadline = Time.NowDouble + (Style.IsValid() ? Tune( Style.StaggerSeconds, 0.05f, 5, 0.65f ) : 0.65f);
	}

	void Strike()
	{
		var start = WorldPosition + Vector3.Up * Tune( StrikeHeight, 0, 200, 45 );
		var rotation = WorldRotation;
		var offset = Lane switch
		{
			CombatLane.Left => rotation.Right,
			CombatLane.Right => rotation.Left,
			CombatLane.Overhead => rotation.Up,
			_ => Vector3.Zero
		};
		var direction = (rotation.Forward + offset * 0.08f).Normal;
		var trace = Scene.Trace.Ray( start, start + direction * swing.Reach )
			.IgnoreGameObjectHierarchy( GameObject )
			.WithoutTags( "trigger", "playerclip", WaterBody.SurfaceTag )
			.Radius( swing.Radius ).UseHitboxes().Run();

		var target = trace.GameObject;
		if ( !trace.Hit || !target.IsValid() )
		{
			OnResolved?.Invoke( MeleeResult.Miss, null );
			return;
		}

		var result = MeleeResult.Hit;
		var other = target.GetComponentInParent<DirectionalCombat>();
		if ( other.IsValid() && other != this && other.Authoritative && other.Style.IsValid() )
		{
			var facing = Vector3.Dot( other.WorldRotation.Forward, (WorldPosition - other.WorldPosition).Normal );
			result = DirectionalRules.Resolve( Lane, other.Lane, other.Phase == MeleePhase.Guard,
				facing, Time.NowDouble < other.parryUntil, other.Stamina, swing.GuardCost );
			if ( result == MeleeResult.Parry )
			{
				other.parryUntil = Time.NowDouble;
				Stagger();
			}
			else if ( result == MeleeResult.Block ) other.Stamina -= swing.GuardCost;
			else if ( result == MeleeResult.GuardBreak )
			{
				other.Stamina = 0;
				other.Stagger();
			}
		}

		if ( result is MeleeResult.Hit or MeleeResult.GuardBreak )
		{
			var tags = new TagSet();
			tags.Add( "melee" );
			BaseCombatWeapon.ShootBullet( trace, swing.Damage, 0, GameObject, GameObject, tags );
		}
		if ( IsValid ) OnResolved?.Invoke( result, target );
	}
}
