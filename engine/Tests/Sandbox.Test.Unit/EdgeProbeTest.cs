using System;
using System.IO;

namespace EngineTests;

[TestClass]
public class EdgeProbeTest
{
	[TestMethod]
	public void GreenPlanePreservesRawSecondChannelAcrossBufferBoundary()
	{
		const int count = 2048 * 2 + 11;
		var rgba = new byte[count * 8];
		var expected = new byte[count * 2];
		new Random( 7613 ).NextBytes( rgba );
		for ( int i = 0; i < count; ++i )
		{
			expected[i * 2] = rgba[i * 8 + 2];
			expected[i * 2 + 1] = rgba[i * 8 + 3];
		}

		using var output = new MemoryStream();
		EdgeProbe.WriteGreenPlane( output, rgba );
		CollectionAssert.AreEqual( expected, output.ToArray() );
	}

	[TestMethod]
	public void GreenPlaneRejectsPartialPixelsBeforeWriting()
	{
		using var output = new MemoryStream();
		Assert.ThrowsException<ArgumentException>( () => EdgeProbe.WriteGreenPlane( output, new byte[15] ) );
		Assert.AreEqual( 0L, output.Length );
	}
}
