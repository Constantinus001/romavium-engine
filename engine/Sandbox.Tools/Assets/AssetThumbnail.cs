using Native;
using System;
using System.IO;

namespace Editor;

static class AssetThumbnail
{
	// Bound decoded previews by both pixel storage and count. The list never owns an Asset,
	// and dropping an entry does not dispose a pixmap that Qt or a preview widget still uses.
	const long PreviewBudget = 64L << 20;
	const int MaxPreviews = 512;
	static readonly LinkedList<Preview> recent = new();
	static long previewBytes;

	internal sealed class Preview
	{
		LinkedListNode<Preview> node;
		readonly long bytes;
		internal Pixmap Pixels { get; private set; }

		internal Preview( Pixmap pixels )
		{
			Pixels = pixels;
			bytes = pixels.ptr.IsNull ? 0 : 4L * Math.Max( 1, pixels.Width ) * Math.Max( 1, pixels.Height );
			node = recent.AddFirst( this );
			previewBytes += bytes;
			// Even an oversized current image must survive the caller's read.
			while ( recent.Count > 1 && (previewBytes > PreviewBudget || recent.Count > MaxPreviews) )
				recent.Last.Value.Release();
		}

		internal void Touch()
		{
			if ( node is null || node == recent.First ) return;
			recent.Remove( node );
			recent.AddFirst( node );
		}

		internal void Release()
		{
			if ( node is null ) return;
			recent.Remove( node );
			node = null;
			previewBytes -= bytes;
			Pixels = null;
		}
	}

	static bool shuttingDown;
	internal static void Initialize() => shuttingDown = false;

	internal static void Shutdown()
	{
		shuttingDown = true;
		queue.Clear();
		queued.Clear();
		foreach ( var request in requestedFiles.Values )
			request.TrySetResult( null );
		requestedFiles.Clear();

		// Invalidate the outstanding render before the native asset system goes away. Its
		// continuation must never publish to another session, even for the same asset.
		FinishRender( null );
		while ( recent.Last is { } last )
			last.Value.Release();
	}

	internal static string GetThumbnailFile( Asset asset, bool createDirectory )
	{
		bool isCloud = asset.AbsolutePath?.Contains( ".sbox/cloud/" ) == true;
		var cacheFolder = $"/{(isCloud ? "thumbnails/.cloud" : "thumbnails")}/{System.IO.Path.GetDirectoryName( asset.Path )}";
		cacheFolder = cacheFolder.Replace( ":", "" );

		var cacheName = $"{cacheFolder}/{System.IO.Path.GetFileName( asset.Path )}.png";
		var fullPath = FileSystem.ProjectTemporary.GetFullPath( cacheName );

		if ( createDirectory )
			FileSystem.ProjectTemporary.CreateDirectory( cacheFolder );

		return fullPath;
	}

	internal static QPixmap GetAssetThumb( uint assetId )
	{
		var asset = AssetSystem.Get( assetId );
		return GetAssetThumb( asset )?.ptr ?? default;
	}

	internal static Pixmap GetAssetThumb( Asset asset, bool generateIfNotInCache = true )
	{
		ArgumentNullException.ThrowIfNull( asset, nameof( asset ) );
		if ( shuttingDown || asset.IsDeleted ) return null;

		if ( asset.HasCachedThumbnail )
		{
			asset.TouchThumbnail();
			return asset.CachedThumbnail;
		}

		var fullPath = GetThumbnailFile( asset, false );
		if ( System.IO.File.Exists( fullPath ) )
		{
			asset.CachedThumbnail = Pixmap.FromFile( fullPath );
			if ( asset.CachedThumbnail is not null ) return asset.CachedThumbnail;
		}

		if ( asset.AssetType != null && asset.CachedThumbnail != asset.AssetType.Icon256 )
		{
			asset.CachedThumbnail = asset.AssetType.Icon256;
		}

		if ( generateIfNotInCache )
		{
			// start an async render
			QueueThumbBuild( asset );
		}

		return asset.CachedThumbnail;
	}

	internal static void RefreshThumbnail( uint assetId )
	{
		var asset = AssetSystem.Get( assetId );
		if ( asset is null || shuttingDown || asset.IsDeleted ) return;
		// An explicit refresh can request another pass while this asset is rendering.
		Enqueue( asset, first: true, add: true );
	}

	static readonly LinkedList<Asset> queue = new();
	static readonly Dictionary<Asset, LinkedListNode<Asset>> queued = new();
	static LinkedListNode<Asset> rendering;
	static bool cacheStarted;
	static readonly Dictionary<Asset, TaskCompletionSource<string>> requestedFiles = new();

	// Scrolling reprioritizes many assets each frame. Reuse each queued node and preserve the
	// distinction between moving an existing request and adding a brand new one.
	static void Enqueue( Asset asset, bool first, bool add )
	{
		if ( queued.TryGetValue( asset, out var node ) )
		{
			if ( node == (first ? queue.First : queue.Last) ) return;
			queue.Remove( node );
		}
		else
		{
			if ( !add ) return;
			node = new( asset );
			queued.Add( asset, node );
		}

		if ( first ) queue.AddFirst( node );
		else queue.AddLast( node );
	}

	/// <summary>
	/// Gets the cached PNG or waits for the editor's render queue to create it.
	/// A file-list preview can check the cache without scheduling a render.
	/// </summary>
	internal static Task<string> GetThumbnailFileAsync( Asset asset, bool generateIfMissing )
	{
		if ( shuttingDown || asset.IsDeleted ) return Task.FromResult<string>( null );
		var path = GetThumbnailFile( asset, false );
		if ( File.Exists( path ) ) return Task.FromResult( path );
		if ( !generateIfMissing ) return Task.FromResult<string>( null );

		if ( !requestedFiles.TryGetValue( asset, out var request ) )
		{
			request = new( TaskCreationOptions.RunContinuationsAsynchronously );
			requestedFiles.Add( asset, request );
			QueueThumbBuild( asset );
		}

		return request.Task;
	}

	internal static void DequeueThumbBuild( Asset asset )
	{
		// Scrolling an asset out of view can cancel a browser request, but a publisher still needs its file.
		if ( asset == rendering?.Value || requestedFiles.ContainsKey( asset ) ) return;

		if ( queued.Remove( asset, out var node ) ) queue.Remove( node );
	}

	internal static void OnRemoved( Asset asset )
	{
		if ( queued.Remove( asset, out var node ) ) queue.Remove( node );
		if ( requestedFiles.Remove( asset, out var request ) ) request.TrySetResult( null );
		if ( rendering?.Value == asset ) FinishRender( null );
	}

	internal static void QueueThumbBuild( Asset asset, bool add = true )
	{
		if ( shuttingDown || asset.IsDeleted || asset == rendering?.Value ) return;
		Enqueue( asset, first: false, add: add );
	}

	internal static void Frame()
	{
		if ( rendering is not null || queue.First is null ) return;

		rendering = queue.First;
		queue.RemoveFirst();
		queued.Remove( rendering.Value );
		_ = RenderThumbnailAsync( rendering );
	}

	static void FinishRender( string savedPath )
	{
		if ( rendering is null ) return;
		var asset = rendering.Value;
		rendering = null;
		if ( requestedFiles.Remove( asset, out var request ) )
			request.TrySetResult( savedPath );

		if ( !cacheStarted ) return;
		cacheStarted = false;
		asset.Uncache();
	}

	static async Task RenderThumbnailAsync( LinkedListNode<Asset> job )
	{
		var asset = job.Value;
		//
		// We always yield when calling this, so it'll be called
		// in the next frame, instead of RIGHT NOW. This prevents
		// issues with Qt, where we'd end up with recursive paint
		// errors and crashes.
		//
		await Task.Yield();

		string savedPath = null;
		try
		{
			if ( job != rendering || asset.IsDeleted ) return;
			using ( EditorUtility.DisableTextureStreaming() )
			{
				cacheStarted = true;
				await asset.CacheAsync();
			}

			if ( job != rendering || asset.IsDeleted ) return;
			var pix = await RenderAssetThumb( asset );
			if ( job != rendering || asset.IsDeleted ) return;
			if ( pix != null && pix != asset.AssetType?.Icon256 )
			{
				asset.CachedThumbnail = pix;

				if ( asset is NativeAsset nativeAsset )
				{
					IAssetPreviewSystem.OnThumbnailGenerated( nativeAsset.native, pix.ptr );
				}

				var fullPath = GetThumbnailFile( asset, true );

				// Publish and preview readers should only see a complete PNG.
				await Task.Run( () =>
				{
					var temporary = fullPath + ".tmp";
					if ( !pix.SavePng( temporary ) ) throw new IOException( $"Couldn't save thumbnail {fullPath}" );
					File.Move( temporary, fullPath, overwrite: true );
				} );
				if ( job != rendering || asset.IsDeleted ) return;
				savedPath = fullPath;

				EditorEvent.RunInterface<AssetSystem.IEventListener>( x => x.OnAssetThumbGenerated( asset ) );
			}
		}
		catch ( System.Exception e )
		{
			Log.Warning( e, $"Exception when compiling thumbnail for {asset.Path}" );
		}
		finally
		{
			if ( job == rendering ) FinishRender( savedPath );
		}
	}

	internal static async Task<Pixmap> RenderAssetThumb( Asset asset )
	{
		ThreadSafe.AssertIsMainThread();

		//
		// The type would rather show its icon than anything we could render, so
		// leave the thumbnail unset and let the callers fall back to the icon
		//
		if ( asset.AssetType.PrefersIconThumbnail )
			return null;

		if ( asset.thumbnailOverride != null )
		{
			return asset.thumbnailOverride;
		}

		var methods = EditorTypeLibrary.GetMethodsWithAttribute<Asset.ThumbnailRendererAttribute>();

		foreach ( var t in methods.OrderByDescending( x => x.Attribute.Priority ) )
		{
			try
			{
				ThreadSafe.AssertIsMainThread();

				var pixmap = t.Method.InvokeWithReturn<Task<Bitmap>>( null, [asset] );
				if ( pixmap is null ) continue;

				ThreadSafe.AssertIsMainThread();

				var r = await pixmap;
				if ( r is null ) continue;

				ThreadSafe.AssertIsMainThread();

				return Pixmap.FromBitmap( r );
			}
			catch ( System.Exception e )
			{
				Log.Warning( e, $"Exception when rendering thumb via {t.Method} ({e.Message})" );
			}
		}

		// Keep editor overrides and custom previews ahead of the resource's default thumbnail.
		{
			var resource = asset.LoadResource();
			using var bitmap = resource?.RenderThumbnail( new() { Width = 256, Height = 256 } );
			if ( bitmap != null )
			{
				return Pixmap.FromBitmap( bitmap );
			}
		}

		if ( asset.AssetType.IsGameResource )
			return null;

		var pix = new Pixmap( 256, 256 );

		if ( asset is NativeAsset nativeAsset )
		{
			if ( IAssetPreviewSystem.RenderAssetThumbnail( nativeAsset.native, pix.ptr ) )
			{
				return pix;
			}
		}

		return null;
	}
}
