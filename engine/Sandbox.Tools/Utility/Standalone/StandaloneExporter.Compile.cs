namespace Editor;

partial class StandaloneExporter
{
	async Task Compile()
	{
		var generated = await CompileAssemblies( Project );
		Dictionary<string, object> extrafiles = new();
		foreach ( var (name, contents) in generated )
		{
			extrafiles[$".bin/{name}.dll"] = contents;
			Logger.Info( $"Adding: {name}.dll" );
			PeekAssembly( name, contents );
		}

		_exportConfig.AssemblyFiles = extrafiles;
	}

	/// <summary>
	/// Compile game code with the standalone settings for a local editor check.
	/// Returns assembly names and bytes. No manifest, asset copies or executable are produced.
	/// </summary>
	public static async Task<IReadOnlyDictionary<string, byte[]>> CompileAssemblies( Project project )
	{
		var compilerSettings = project.Config.GetCompileSettings();
		compilerSettings.Whitelist = false;
		if ( !compilerSettings.GetPreprocessorSymbols().Contains( "STANDALONE" ) )
			compilerSettings.DefineConstants += ";STANDALONE";

		var generated = await EditorUtility.Projects.Compile( project, compilerSettings, ( s ) => Logger.Info( $"[Compiler] {s}" ) );
		if ( generated == null )
		{
			throw new System.Exception( "Failed to compile project" );
		}

		Dictionary<string, byte[]> assemblies = new();
		foreach ( var assembly in generated )
			assemblies[assembly.Compiler.AssemblyName] = assembly.AssemblyData;
		return assemblies;
	}

	/// <summary>
	/// Look inside this assembly for anything useful we can fill the manifest with
	/// </summary>
	private void PeekAssembly( string title, byte[] contents )
	{
		var attr = AssemblyMetadata.GetCustomAttributes( contents );

		var assetAttributes = attr.Where( x => x.AttributeFullName == "Sandbox.Cloud/AssetAttribute" )
								.ToArray();

		foreach ( var a in assetAttributes )
		{
			var ident = $"{a.Arguments[0]}";

			if ( !Package.TryParseIdentParts( ident, out var parts ) )
			{
				Log.Warning( $"Couldn't parse ident {ident}" );
				continue;
			}

			// do we need to add .version here?
			_exportConfig.CodePackages.Add( $"{parts.org}.{parts.package}" );
		}
	}
}
