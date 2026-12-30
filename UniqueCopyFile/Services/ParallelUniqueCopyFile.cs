using System.IO;
using System.Runtime.InteropServices;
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
		await Parallel.ForEachAsync( allFiles, cancellationToken, async ( srcPath, token ) =>
		{
			progress.Report( totalCount );
			token.ThrowIfCancellationRequested();

			var hashValue = HashService.ComputeHash( srcPath );
			var destPath = Path.Combine( contentsFolder, hashValue );
			destPath += Path.GetExtension( srcPath );
			if( !File.Exists( destPath ) )
			{
				File.Copy( srcPath, destPath, true );
				// サムネイルを作成
				GenerateThumbnail.Generate( srcPath, thumbFolder );
			}
		} );
	}
}
