// HEADER: Description = "Romavium Fjordlight film";
// Camera-local HDR curve for the owner's Fjordlight scene. Output stays linear
// until the engine writes its display target. The scene disables its own vignette.
#include "sbox/pass.slangh"

Mode( Default );
Mode( Forward );

#include "sbox/post/shared.slangh"


struct VertexInput
{
    float3 vPositionOs : POSITION < Semantic( PosXyz ); >;
    float2 vTexCoord : TEXCOORD0 < Semantic( LowPrecisionUv ); >;
};

struct PixelInput
{
    float2 vTexCoord : TEXCOORD0;

	float4 vPositionPs : SV_Position;
	property float4 vPositionSs { get { return vPositionPs; } }
};

[shader( "vertex" )] PixelInput MainVs( VertexInput i )
{
    PixelInput o;

    o.vPositionPs = float4( i.vPositionOs.xy, 0.0f, 1.0f );
    o.vTexCoord = i.vTexCoord;
    return o;
}


#include "sbox/post/common.slangh"

RenderState( DepthEnable, false );
RenderState( DepthWriteEnable, false );
Texture2D g_tColorBuffer < Attribute( "ColorBuffer" ); SrgbRead( true ); >;
float4 FjordView < Attribute( "FjordView" ); Default4( 0, 0, 0, 0 ); >;

// FjordView.w selects world rendering. DurateSolarDir points toward the
// sun in Source axes. A missing or below-horizon sun has no shaft contribution.
float3 WorldSun < Attribute( "DurateSolarDir" ); Default3( 0, 0, -1 ); >;

float3 FilmSample( float2 uv )
{
    float3 hdr = g_tColorBuffer.SampleLevel( g_sBilinearClamp, uv, 0 ).rgb;
    return FjordView.w > 0.5 ? ToneMapLinear( hdr ) : hdr;
}

// Unit direction in Source axes, formerly (-z,-x,y) in the supplied scene.
// A homogeneous direction removes camera translation from the projection.
float4 SunClip()
{
    if ( FjordView.w > 0.5 ) return Position4WsToPs( float4( WorldSun, 0 ) );
    bool sunset = FjordView.y < 0.5;
    bool field = sunset && FjordView.x == 6;
    float x = field ? 0.214 : 0.36;
    float y = field ? 0.224 : sunset ? 0.27 : FjordView.y > 1.5 ? 0.38 : 0.86;
    return Position4WsToPs( float4( 1, -x, y, 0 ) );
}

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
    float2 uv = CalculateViewportUv( i.vPositionSs.xy );
    float3 c = FilmSample( uv );
    float4 sun = SunClip();
    bool visible = FjordView.w > 0.5 ? WorldSun.z > 0 : FjordView.x != 2;
    if ( visible && sun.w > 0 )
    {
        float2 delta = 0.5 + float2( 0.5, -0.5 ) * sun.xy / sun.w - uv;
        float weight = 1.0 - length( delta ) * 1.1;
        // The reference also tests radius 1.2. Weight reaches zero sooner.
        [branch] if ( weight > 0 )
        {
            float3 shaft = max( c - 0.72, 0 ) * 0.018;
            [unroll] for ( int k = 1; k < 24; ++k )
                shaft += max( FilmSample( uv + delta * ( k * 0.034 ) ) - 0.72, 0 ) * 0.018;
            c += shaft * weight;
        }
    }

    // Original spiral taps with y inverted for top-left UV coordinates.
    float3 bloom = 0;
    bloom += max( FilmSample( uv + float2( 0.00124000000, -0.00000000000 ) ) - 0.58, 0 ) * 0.038;
    bloom += max( FilmSample( uv + float2( -0.00173729959, -0.00256676009 ) ) - 0.58, 0 ) * 0.038;
    bloom += max( FilmSample( uv + float2( 0.00030379647, 0.00557852181 ) ) - 0.58, 0 ) * 0.038;
    bloom += max( FilmSample( uv + float2( 0.00279111583, -0.00587314219 ) ) - 0.58, 0 ) * 0.038;
    bloom += max( FilmSample( uv + float2( -0.00561665953, 0.00160380639 ) ) - 0.58, 0 ) * 0.038;
    bloom += max( FilmSample( uv + float2( 0.00575508400, 0.00590230210 ) ) - 0.58, 0 ) * 0.038;
    bloom += max( FilmSample( uv + float2( -0.00206191054, -0.01236041954 ) ) - 0.58, 0 ) * 0.038;
    bloom += max( FilmSample( uv + float2( -0.00417006257, 0.01295847869 ) ) - 0.58, 0 ) * 0.038;
    bloom += max( FilmSample( uv + float2( 0.00954999249, -0.00563036483 ) ) - 0.58, 0 ) * 0.038;
    bloom += max( FilmSample( uv + float2( -0.01043173951, -0.00693875895 ) ) - 0.58, 0 ) * 0.038;
    bloom += max( FilmSample( uv + float2( 0.00525981969, 0.01811156724 ) ) - 0.58, 0 ) * 0.038;
    bloom += max( FilmSample( uv + float2( 0.00403990410, -0.02080341506 ) ) - 0.58, 0 ) * 0.038;

    float2 offset = uv - 0.5;
    c = ( c + bloom ) * ( 1.04 - 0.87 * dot( offset, offset ) );
    c = pow( max( c, 0 ), float3( 1.06, 1.03, 0.99 ) ) + float3( 0.006, 0.009, 0.014 );
    return float4( c, 1 );
}
