using System.Collections.Concurrent;
using System.IO;
using UniqueCopyFile.Services.Interfaces;

namespace UniqueCopyFile.Services;

public class ParallelUniqueCopyFile : IUniqueCopyFile
{
	public async Task ExecuteAsync( string baseFolder, IProgress<int> progress, CancellationToken cancellationToken )
	{
		IUniqueCopyFile.CreateDestFolders( baseFolder, "Parallel", out var contentsFolder, out var thumbFolder );
		string[] allFiles;
		// ここでカーソルを砂時計に変えておく(ファイルの列挙は時間がかかるので、砂時計を出して待機してもらう)
		using( var keepCursor = new KeepWaitCursor() )
		{
			var srcFolder = Path.Combine( baseFolder, "Source" );
			allFiles = EnumAllFiles.EnumerateAllFiles( srcFolder, true ).ToArray();
		}
		int totalCount = allFiles.Length;
		var preparedPaths = new ConcurrentDictionary<string, byte>( StringComparer.OrdinalIgnoreCase );
		var preparedThumbnailPaths = new ConcurrentDictionary<string, byte>( StringComparer.OrdinalIgnoreCase );
		await Parallel.ForEachAsync( allFiles, cancellationToken, async ( srcPath, token ) =>
		{
			progress.Report( totalCount );
			token.ThrowIfCancellationRequested();

			var hashValue = HashService.ComputeHash( srcPath );
			token.ThrowIfCancellationRequested();
			var destPath = Path.Combine( contentsFolder, hashValue );
			destPath += Path.GetExtension( srcPath );
			if( !File.Exists( destPath ) && preparedPaths.TryAdd( destPath, 0 ) )
			{
				File.Copy( srcPath, destPath, true );
				var bitmap = GenerateThumbnail.Generate( srcPath );
				var thumbImage = GenerateThumbnail.SaveToBytes( bitmap );
				var thumbHash = HashService.ComputeHash( thumbImage );
				var thumbPath = Path.Combine( thumbFolder, thumbHash + ".png" );
				if( preparedThumbnailPaths.TryAdd( thumbPath, 0 ) )
				{
					File.WriteAllBytes( thumbPath, thumbImage );
				}
			}
		} );
	}
}
