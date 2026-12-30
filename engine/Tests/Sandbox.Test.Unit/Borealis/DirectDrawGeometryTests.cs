using System;
using System.Runtime.InteropServices;
using Sandbox;

namespace BorealisTests;

/// <summary>
/// The draws a model's direct draws keep from its streamed mesh (<see cref="BorealisVulkanRenderBackend.KeepsGeometry"/>): kept
/// while the model is at the revision they were made at, made again once it has reloaded, so they never name buffers of a
/// mesh a reload retired.
/// </summary>
[TestClass]
public class DirectDrawGeometryTests
{
	[TestMethod]
	public void DenseUploadMatchesDecodedVerticesWithOffsetAndBothUvSets()
	{
		var vertices = new Vertex[1024];
		for ( int i = 0; i < vertices.Length; i++ )
		{
			vertices[i] = new Vertex
			{
				Position = new Vector3( -i, i * 0.125f, i ),
				Normal = new Vector3( 0, 0, 1 ),
				Tangent = new Vector4( 1, 0, 0, -1 ),
				Color = new Color32( (byte)i, (byte)(i / 2), 39, 127 ),
				TexCoord0 = new Vector4( i, 2, 3, 4 ),
				TexCoord1 = new Vector4( 5, 6, 7, -i )
			};
		}
		var source = new MeshBuffers { Vertices = VertexBufferHandle.Create<Vertex>( vertices.Length, vertices ) };
		uint[] map = Enumerable.Range( 11, 1013 ).Select( i => (uint)i ).ToArray();
		var decoded = new Vertex[map.Length];
		Assert.IsTrue( source.ReadVertices( decoded, 0, map, asDrawn: true ) );
		var data = BorealisVulkanRenderBackend.DenseVertexStorage( source, map );
		Assert.IsNotNull( data );
		var dense = MemoryMarshal.Cast<byte, Vertex>( data.Span ).Slice( (int)map[0], map.Length );
		Assert.IsTrue( MemoryMarshal.AsBytes( dense ).SequenceEqual( MemoryMarshal.AsBytes( decoded.AsSpan() ) ) );
		GC.KeepAlive( data );
	}

	[TestMethod]
	public void DenseUploadRequiresAnExactLayoutAndContiguousCompactedIndices()
	{
		var vb = VertexBufferHandle.Create<Vertex>( 8 );
		var source = new MeshBuffers { Vertices = vb };
		Assert.IsNotNull( BorealisVulkanRenderBackend.DenseVertexStorage( source, [7] ) );
		Assert.IsNull( BorealisVulkanRenderBackend.DenseVertexStorage( source, [] ) );
		Assert.IsNull( BorealisVulkanRenderBackend.DenseVertexStorage( source, [1, 2, 4] ) );
		Assert.IsNull( BorealisVulkanRenderBackend.DenseVertexStorage( source, [7, 8] ) );
		source.AdditionalStreams = [vb];
		Assert.IsNull( BorealisVulkanRenderBackend.DenseVertexStorage( source, [0, 1, 2] ) );
		source.AdditionalStreams = null;
		// A custom layout with the same stride can describe different semantics.
		var fields = vb.Fields.ToArray();
		(fields[0], fields[2]) = (fields[2], fields[0]);
		source.Vertices = VertexBufferHandle.Create( fields, vb.ElementSize, new byte[8 * vb.ElementSize] );
		Assert.IsNull( BorealisVulkanRenderBackend.DenseVertexStorage( source, [0, 1, 2] ) );
	}

	[TestMethod]
	public void PooledReadBackMatchesSortedUniqueVerticesAndRebasedIndices()
	{
		var random = new Random( 559239 );
		var map = new uint[65536];
		Array.Fill( map, uint.MaxValue );
		for ( int trial = 0; trial < 256; trial++ )
		{
			int vertices = trial == 0 ? 65536 : random.Next( 1, 2049 );
			var indices = new uint[3 * random.Next( 1, 1025 )];
			for ( int i = 0; i < indices.Length; i++ ) indices[i] = (uint)random.Next( vertices );
			indices[0] = indices[1] = (uint)vertices - 1;
			var expected = indices.Distinct().Order().ToArray();
			var rebased = Array.ConvertAll( indices, index => (uint)Array.BinarySearch( expected, index ) );

			int count = BorealisVulkanRenderBackend.CompactTriangleIndices( indices, map.AsSpan( 0, vertices ) );
			Assert.AreEqual( expected.Length, count );
			CollectionAssert.AreEqual( expected, map[..count] );
			CollectionAssert.AreEqual( rebased, indices );
		}
	}

	[TestMethod]
	public void PooledReadBackRejectsIncompleteOrOutOfRangeTriangles()
	{
		var map = new uint[3];
		Assert.AreEqual( 0, BorealisVulkanRenderBackend.CompactTriangleIndices( [], map ) );
		Assert.AreEqual( 0, BorealisVulkanRenderBackend.CompactTriangleIndices( [0, 1], map ) );
		Assert.AreEqual( 0, BorealisVulkanRenderBackend.CompactTriangleIndices( [0, 1, 3], map ) );
		Assert.AreEqual( 0, BorealisVulkanRenderBackend.CompactTriangleIndices( [0, uint.MaxValue, 2], map ) );
		Assert.AreEqual( 0, BorealisVulkanRenderBackend.CompactTriangleIndices( [0, 0, 0], [] ) );
	}

	[TestMethod]
	public void DrawsKeptFromAStreamedMeshGoWhenTheModelReloads()
	{
		var mesh = new Borealis.RenderMesh( null, new BBox( new Vector3( -1 ), new Vector3( 1 ) ), [[]] );
		Assert.IsTrue( BorealisVulkanRenderBackend.KeepsGeometry( mesh, 0, 0 ), "at the revision they were made at" );
		Assert.IsTrue( BorealisVulkanRenderBackend.KeepsGeometry( mesh, 3, 3 ) );
		Assert.IsFalse( BorealisVulkanRenderBackend.KeepsGeometry( mesh, 0, 1 ), "reloaded since" );
		Assert.IsFalse( BorealisVulkanRenderBackend.KeepsGeometry( mesh, 1, 2 ), "reloaded again" );
		Assert.IsTrue( BorealisVulkanRenderBackend.KeepsGeometry( null, 0, 5 ), "read back, nothing streamed: kept" );
	}
}
