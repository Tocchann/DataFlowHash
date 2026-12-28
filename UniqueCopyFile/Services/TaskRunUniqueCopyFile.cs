using System.IO;
using UniqueCopyFile.Services.Interfaces;

namespace UniqueCopyFile.Services;

public class TaskRunUniqueCopyFile : IUniqueCopyFile
{
	public async Task ExecuteAsync( string baseFolder, IProgress<(int progress, int total)> progress, CancellationToken cancellationToken )
	{
		await Task.Run( () =>
		{
			IUniqueCopyFile.CreateDestFolders( baseFolder, out var contentsFolder, out var thumbFolder );
			// 処理総数を算出する
			// ここでカーソルを砂時計に変えておく(ファイルの列挙は時間がかかるので、砂時計を出して待機してもらう)
			var srcFolder = Path.Combine( baseFolder, "Source" );
			var allFiles = EnumAllFiles.EnumerateAllFiles( srcFolder, true ).ToArray();
			int copyCount = 0;
			int totalCount = allFiles.Length;
			var prevTime = DateTime.Now;
			var refreshTime = TimeSpan.FromTicks( TimeSpan.TicksPerSecond / 2 ); // 0.5秒ごとに進捗を更新する
			foreach( var srcPath in allFiles )
			{
				progress.Report( (copyCount, totalCount) );
				cancellationToken.ThrowIfCancellationRequested();
				// ユニークコンテンツとしてファイルをコピー
				var hashValue = HashService.ComputeHash( srcPath );
				var destPath = Path.Combine( contentsFolder, hashValue );
				destPath += Path.GetExtension( srcPath );
				if( !File.Exists( destPath ) )
				{
					File.Copy( srcPath, destPath, true );
					// サムネイルを作成
					GenerateThumbnail.Generate( srcPath, thumbFolder );
				}
				copyCount++;
			}
			progress.Report( (copyCount, totalCount) );
		}, cancellationToken );
	}
}
