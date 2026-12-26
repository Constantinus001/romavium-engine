using System.Runtime.CompilerServices;
namespace Sandbox;

internal static class ProjectConfigEngineExtensions
{
	internal static Compiler.Configuration GetCompileSettings( this DataModel.ProjectConfig config )
	{
		if ( !config.TryGetMeta<Compiler.Configuration>( "Compiler", out var compilerSettings ) )
		{
			compilerSettings = new Compiler.Configuration();
		}

		compilerSettings.Clean();

		// Configuration is a value copy. Include the capability in cache keys and generated
		// projects without writing a fork-only symbol into shared project metadata.
		if ( config.Type == "game" )
			compilerSettings.DefineConstants += ";ROMAVIUM_ENGINE";

		return compilerSettings;
	}

	[System.Diagnostics.CodeAnalysis.SuppressMessage( "Usage", "CA2255", Justification = "Installs engine implementations before the independent service tiers are used by game or editor code." )]
	[ModuleInitializer]
	internal static void Initialize()
	{
		ProjectDataServices.JsonOptions = static () => Json.options;
		ProjectDataServices.Serialize = static config => Json.SerializeAsObject( config ).ToJsonString( Json.options );
	}
}
