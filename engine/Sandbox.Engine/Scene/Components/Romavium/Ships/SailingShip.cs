namespace Sandbox;

/// <summary>
/// Sail and rudder forces for a host-owned dynamic hull. Put the origin on the waterline, bow
/// along local +X, with a solid collider displacing more water than the loaded hull weighs.
/// WaterBody supplies the wave plane, buoyancy and damping. All distances are world inches.
/// </summary>
[Expose, Title( "Sailing Ship" ), Category( "Romavium/Ships" ), Icon( "sailing" )]
public sealed partial class SailingShip : Component, Component.IDamageable
{
	[RequireComponent] public Rigidbody Body { get; set; }

	/// <summary>Optional explicit sea. Leave empty to find the fluid containing the keel.</summary>
	[Property] public WaterBody Water { get; set; }

	/// <summary>World air velocity in inches per second. A weather controller may change it every tick.</summary>
	[Property] public Vector3 WindVelocity { get; set; } = new( 400, 0, 0 );

	/// <summary>How far below the origin to check for water.</summary>
	[Property, Range( 1, 256 )] public float KeelDepth { get; set; } = 24;

	/// <summary>Distance aft from the origin at which the rudder acts.</summary>
	[Property, Range( 1, 2048 )] public float RudderArm { get; set; } = 160;

	/// <summary>Drive acceleration in inches per second squared at 400 in/s of apparent tailwind.</summary>
	[Property, Range( 0, 500 )] public float SailPower { get; set; } = 100;

	/// <summary>Exposed sail fraction. Zero furls the sails, leaving the hull free to coast.</summary>
	[Property, Range( 0, 1 )] public float Throttle { get; set; }

	/// <summary>Positive turns toward port at forward speed. The rudder reverses when backing.</summary>
	[Property, Range( -1, 1 )] public float Steering { get; set; }

	[Property, Range( 1, 10000 )] public float MaxHealth
	{
		get;
		set => field = float.IsFinite( value ) ? Math.Max( 1, value ) : 500;
	} = 500;

	// A fresh hull starts full even if a prefab customizes MaxHealth.
	[Sync( SyncFlags.FromHost )] private float HullHealth { get; set; } = -1;

	/// <summary>Host may repair the ship by assigning positive health.</summary>
	public float Health
	{
		get => HullHealth < 0 ? MaxHealth : Math.Min( HullHealth, MaxHealth );
		set
		{
			if ( !Networking.IsHost || IsProxy || !float.IsFinite( value ) ) return;
			HullHealth = Math.Clamp( value, 0, MaxHealth );
			UpdateFlooding();
		}
	}

	[Property] public Action OnSunk { get; set; }

	/// <summary>Set both helm controls from host-side input or AI. No client requests are accepted here.</summary>
	public void SetHelm( float throttle, float steering )
	{
		if ( !Networking.IsHost || IsProxy || Health <= 0 ) return;
		Throttle = Control( throttle, 0 );
		Steering = Control( steering, -1 );
	}

	static float Control( float input, float min ) => float.IsFinite( input ) ? Math.Clamp( input, min, 1 ) : 0;

	public void OnDamage( in DamageInfo damage )
	{
		if ( !Networking.IsHost || IsProxy || Health <= 0 || damage is null || damage.Damage <= 0 || !float.IsFinite( damage.Damage ) )
			return;

		Health -= damage.Damage;
		if ( Health > 0 ) return;
		Throttle = Steering = 0;
		OnSunk?.Invoke();
	}

	// Only undo suppression we acquired. Gravity and collisions keep working on the wreck.
	Rigidbody floodedBody;

	void UpdateFlooding()
	{
		if ( floodedBody.IsValid() && (Health > 0 || Body != floodedBody || !Active || IsProxy || !Networking.IsHost) )
			ReleaseFlooding();

		if ( Health <= 0 && Active && Networking.IsHost && !IsProxy && Body.IsValid() && !Body.SuppressBuoyancy )
		{
			Body.SuppressBuoyancy = true;
			floodedBody = Body;
		}
	}

	void ReleaseFlooding()
	{
		if ( floodedBody.IsValid() ) floodedBody.SuppressBuoyancy = false;
		floodedBody = null;
	}

	protected override void OnDisabled() => ReleaseFlooding();

	protected override void OnFixedUpdate()
	{
		UpdateFlooding();
		if ( !Networking.IsHost || IsProxy || !Body.IsValid() || !Body.Active || Body.IsProxy || Health <= 0 ) return;

		var position = WorldPosition;
		var rotation = WorldRotation;
		var keel = position - rotation.Up * Math.Clamp( KeelDepth, 1, 256 );
		var sea = Water.IsValid() ? Water : WaterBody.Find( Scene, keel );
		if ( !sea.IsValid() || (Water.IsValid() && !sea.Contains( keel )) ) return;

		// Restrict drive to the mean surface plane. The existing buoyancy solver applies
		// pitch, roll and heave using the same animated surface the water shader draws.
		var up = sea.WorldRotation.Up;
		var bow = rotation.Forward;
		var forward = (bow - up * Vector3.Dot( up, bow )).Normal;
		var port = Vector3.Cross( up, forward );
		var velocity = Body.Velocity;
		float speed = Vector3.Dot( velocity, forward );
		float slip = Vector3.Dot( velocity, port );
		var load = Vector2.Zero;
		float exposed = Control( Throttle, 0 );
		if ( exposed > 0 && SailPower > 0 )
		{
			var apparent = WindVelocity - velocity;
			float along = Vector3.Dot( apparent, forward );
			float across = Vector3.Dot( apparent, port );
			float airSquared = along * along + across * across;
			// The calibrated hull uses pressure relative to 400 in/s and power per unit mass.
			// All downwind angles saturate the reach curve. Only upwind needs normalization.
			float reach = along >= 0 ? 1 : Math.Clamp( (along / MathF.Sqrt( Math.Max( 1, airSquared ) ) + 0.8f) * 1.5f, 0, 1 );
			float pressure = Math.Min( 4, airSquared / (400 * 400) ) * exposed * Math.Min( SailPower, 500 );
			if ( float.IsFinite( airSquared ) )
				load = SailingWind.Resolve( pressure, 1, reach, Math.Clamp( across / 400, -1, 1 ) * 0.2f );
		}
		float drive = load.x - speed * MathF.Abs( speed ) * 0.0006f;
		float lateral = load.y - slip * 1.4f;
		float mass = Body.Mass;
		Body.ApplyForce( (forward * drive + port * lateral) * mass );

		// Push the stern away from the requested turn. Local flow at the rudder damps yaw.
		var stern = position - forward * Math.Clamp( RudderArm, 1, 2048 );
		float flow = Vector3.Dot( Body.GetVelocityAtPoint( stern ), port );
		float deflection = Control( Steering, -1 ) * speed * 0.45f;
		Body.ApplyForceAt( stern, -port * (flow + deflection) * mass * 0.75f );
	}
}
