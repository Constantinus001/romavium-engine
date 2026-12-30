// Opaque painted props. Preserve the original gradients at texel boundaries.
import sbox.surface.v1;

[Features( FeatureSet.Sbox ), VertexLayout( VertexLayout.Standard ), ShaderFlag( "NeedsLightProbe" )]
public struct RomaviumPainted : ISurface
{
    [Group( "Paint" ), Opacity, Pack( TextureFormat.DXT1 ), Channel( Mask.RGB, Inputs.Color ), TextureAttribute( "RepresentativeTexture" )] Texture2D Color;
    [Sampler( Filter.Anisotropic, Address.Wrap )] SamplerState g_PaintedWrap;
    [Group( "Paint" ), Color] float3 ColorTint = float3( 1, 1, 1 );
    [Group( "Paint" ), Range( 0, 1 )] float BrushStrength = 0.85;
    [Group( "Paint" ), Range( 0, 1 )] float Pigment = 0.30;
    [Group( "Paint" ), Range( 0.01, 64 )] float2 Tile = float2( 1, 1 );
    [Group( "Surface" ), Range( 0.3, 1 )] float Matte = 0.86;

    public void Evaluate( SurfaceInput<Varyings> i, inout SurfaceOutput o )
    {
        float2 size = float2( Color.Size() );
        float2 uv = i.Uv * Tile;
        float2 dx = i.UvDdx * Tile;
        float2 dy = i.UvDdy * Tile;
        // Integrate a one-pixel ramp across each magnified texel edge. The
        // widest footprint controls both axes, including on oblique surfaces.
        float2 footprint = ( abs( dx ) + abs( dy ) ) * size;
        float width = max( footprint.x, footprint.y );
        float strength = saturate( BrushStrength ) * ( 1.0 - smoothstep( 0.25, 1.0, width ) );
        float2 cell = uv * size;
        float2 edge = frac( cell + 0.5 ) - 0.5;
        // Texel centres in normalized texture space are at n + 0.5.
        float2 shaped = clamp( edge / max( width, 0.001 ), -0.5, 0.5 );
        float2 sampleUv = uv + ( shaped - edge ) * strength / size;
        float3 paint = Color.SampleGrad( g_PaintedWrap, sampleUv, dx, dy ).rgb;
        float value = dot( paint, float3( 0.2126, 0.7152, 0.0722 ) );
        float3 pigment = lerp( float3( 0.91, 0.97, 1.07 ), float3( 1.08, 1.02, 0.93 ), smoothstep( 0.06, 0.62, value ) );
        o.Albedo = paint * lerp( float3( 1, 1, 1 ), pigment, Pigment ) * SrgbGammaToLinear( ColorTint ) * i.VertexTint.rgb;
        o.Opacity = 1;
        o.Roughness = Matte;
        o.Metalness = 0;
    }
}
