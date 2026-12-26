namespace Sandbox;

/// <summary>
/// Place on a child of a SailingShip at the muzzle. Aim its local +X along the barrel.
/// Each gun handles one round at a time, with swept collision and no projectile object.
/// Host code can use the callbacks and ShotPosition to drive visuals or replicate effects.
/// </summary>
[Expose, Title( "Marine Cannon" ), Category( "Romavium/Ships" ), Icon( "gps_fixed" )]
public sealed class MarineCannon : Component
{
	/// <summary>Muzzle velocity relative to the moving ship in inches per second.</summary>
	[Property, Range( 1, 20000 )] public float MuzzleSpeed { get; set; } = 4000;

	/// <summary>Radius of the swept shot in inches.</summary>
	[Property, Range( 0, 24 )] public float Radius { get; set; } = 3;

	/// <summary>Momentum uses kilograms and world inches per second.</summary>
	[Property, Range( 0.1f, 50 )] public float ShotMass { get; set; } = 4;

	[Property, Range( 0, 10000 )] public float Damage { get; set; } = 120;
	[Property, Range( 0, 120 )] public float ReloadSeconds { get; set; } = 6;
	[Property, Range( 0.1f, 30 )] public float FlightSeconds { get; set; } = 10;

	/// <summary>Host callback with the muzzle position and initial world velocity.</summary>
	[Property] public Action<Vector3, Vector3> OnFired { get; set; }

	/// <summary>Host callback with impact position and whether this was a splash.</summary>
	[Property] public Action<Vector3, bool> OnImpact { get; set; }

	public bool InFlight { get; private set; }
	public Vector3 ShotPosition { get; private set; }
	public float ReloadRemaining => (float)Math.Max( 0, reloadAt - Time.NowDouble );

	double reloadAt;
	float remaining, radius, damage, mass;
	Vector3 velocity;
	SailingShip source;

	/// <summary>Call on the host after checking who may fire this gun. False when unavailable.</summary>
	[ActionGraphInclude]
	public bool Fire()
	{
		if ( !Networking.IsHost || IsProxy || !Active || InFlight || ReloadRemaining > 0 ) return false;
		var ship = GetComponentInParent<SailingShip>();
		if ( !ship.IsValid() || !ship.Active || ship.IsProxy || ship.Health <= 0 ) return false;
		var body = ship.Body;
		if ( !body.IsValid() || !body.Active || body.IsProxy || !body.MotionEnabled ) return false;
		if ( !float.IsFinite( MuzzleSpeed ) || !float.IsFinite( ShotMass ) || !float.IsFinite( Damage )
			|| !float.IsFinite( ReloadSeconds ) || !float.IsFinite( FlightSeconds ) || !float.IsFinite( Radius ) )
			return false;

		source = ship;
		ShotPosition = WorldPosition;
		var launch = WorldRotation.Forward * Math.Clamp( MuzzleSpeed, 1, 20000 );
		velocity = body.GetVelocityAtPoint( ShotPosition ) + launch;
		damage = Math.Clamp( Damage, 0, 10000 );
		radius = Math.Clamp( Radius, 0, 24 );
		mass = Math.Clamp( ShotMass, 0.1f, 50 );
		remaining = Math.Clamp( FlightSeconds, 0.1f, 30 );
		reloadAt = Time.NowDouble + Math.Clamp( ReloadSeconds, 0, 120 );
		InFlight = true;
		body.ApplyImpulseAt( ShotPosition, -launch * mass );
		OnFired?.Invoke( ShotPosition, velocity );
		return true;
	}

	protected override void OnDisabled() => EndShot();

	void EndShot()
	{
		InFlight = false;
		source = null;
	}

	protected override void OnFixedUpdate()
	{
		if ( !InFlight ) return;
		if ( !Networking.IsHost || IsProxy || !source.IsValid() || source.IsProxy )
		{
			EndShot();
			return;
		}

		float dt = Math.Min( Time.Delta, remaining );
		if ( dt <= 0 ) return;
		var start = ShotPosition;
		var gravity = Scene.PhysicsWorld.Gravity;
		var end = start + (velocity + gravity * (0.5f * dt)) * dt;
		var hit = Scene.Trace.Ray( start, end )
			.IgnoreGameObjectHierarchy( source.GameObject )
			.WithoutTags( "trigger", "playerclip", WaterBody.SurfaceTag )
			.Radius( radius )
			.UseHitboxes()
			.Run();

		// A submerged collider may lie behind the waterline. Stop at the surface first.
		var stop = hit.Hit ? hit.HitPosition : end;
		var water = source.Water.IsValid() ? source.Water : WaterBody.Find( Scene, stop );
		if ( water.IsValid() && (!source.Water.IsValid() || water.Contains( stop )) )
		{
			float above = Math.Max( 0, water.WaveDistance( start ) );
			float below = Math.Max( 0, -water.WaveDistance( stop ) );
			ShotPosition = start + (stop - start) * (above / Math.Max( 0.001f, above + below ));
			EndShot();
			OnImpact?.Invoke( ShotPosition, true );
			return;
		}

		ShotPosition = stop;
		remaining -= dt;
		velocity += gravity * dt;
		if ( hit.Hit )
		{
			var attacker = source.GameObject;
			EndShot();
			var tags = new TagSet();
			tags.Add( "cannon" );
			BaseCombatWeapon.ShootBullet( hit, damage, velocity.Length * mass, attacker, GameObject, tags );
			if ( IsValid ) OnImpact?.Invoke( stop, false );
			return;
		}

		if ( remaining <= 0 ) EndShot();
	}
}
