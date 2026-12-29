using System.Diagnostics;
using System.IO;
using System.Threading.Tasks.Dataflow;
using System.Windows.Media.Imaging;
using UniqueCopyFile.Services.Interfaces;

namespace UniqueCopyFile.Services;

public class DataflowUniqueCopyFile : IUniqueCopyFile
{
	public async Task ExecuteAsync( string baseFolder, IProgress<int> progress, CancellationToken cancellationToken )
	{
		IUniqueCopyFile.CreateDestFolders( baseFolder, out var contentsFolder, out var thumbFolder );
		// 同時に処理してよいものは
		var ParallelOptions = new ExecutionDataflowBlockOptions
		{
			EnsureOrdered = false,
			CancellationToken = cancellationToken
		};
		int totalCount = 0;
		// 各処理のフローを構築
		var hashBlock = new TransformBlock<string, (string srcPath, string hashValue)>( srcPath =>
		{
			//	カウントが上がらないと判断できない
			progress.Report( totalCount );
			var hashValue = HashService.ComputeHash( srcPath );
			return (srcPath, hashValue);
		}, ParallelOptions );
		var copyBlock = new TransformBlock<(string srcPath, string hashValue), string>( tuple =>
		{
			var (srcPath, hashValue) = tuple;
			var destPath = Path.Combine( contentsFolder, hashValue );
			destPath += Path.GetExtension( srcPath );
			if( !File.Exists( destPath ) )
			{
				File.Copy( srcPath, destPath, true );
				// 後続処理としてサムネイルを作成する(ファイルコピー同様一度やればよい)
				return srcPath;
			}
			// サムネイルを作らなくてよい場合は、空文字列を返す(後続処理が流れないようになっている)
			return string.Empty;
		}, ParallelOptions );
		// サムネイル生成シーケンス
		var thumbImageBlock = new TransformBlock<string, BitmapImage>( srcPath =>
		{
			var bitmap = GenerateThumbnail.Generate( srcPath );
			return bitmap;
		}, ParallelOptions );
		var thumbBytesBlock = new TransformBlock<BitmapImage, byte[]>( bitmap =>
		{
			var thumbImage = GenerateThumbnail.SaveToBytes( bitmap );
			return thumbImage;
		}, ParallelOptions );
		var thumbHashBlock = new TransformBlock<byte[], (string hashValue, byte[] thumbImage)>( thumbImage =>
		{
			var hashValue = HashService.ComputeHash( thumbImage );
			return (hashValue, thumbImage);
		}, ParallelOptions );
		var saveThumbBlock = new ActionBlock<(string hashValue, byte[] thumbImage)>( tuple =>
		{
			var (hashValue, thumbImage) = tuple;
			var thumbPath = Path.Combine( thumbFolder, hashValue + ".png" );
			if( !File.Exists( thumbPath ) )
			{
				File.WriteAllBytes( thumbPath, thumbImage );
			}
		}, ParallelOptions );
		var links = new DataflowLinkOptions { PropagateCompletion = true };
		hashBlock.LinkTo( copyBlock, links );
		copyBlock.LinkTo( thumbImageBlock, links, srcPath => !string.IsNullOrEmpty( srcPath ) );
		thumbImageBlock.LinkTo( thumbBytesBlock, links );
		thumbBytesBlock.LinkTo( thumbHashBlock, links );
		thumbHashBlock.LinkTo( saveThumbBlock, links );
		var srcFolder = Path.Combine( baseFolder, "Source" );
		int count = 0;
		foreach( var srcPath in EnumAllFiles.EnumerateAllFiles( srcFolder, true ) )
		{
			count++;
			hashBlock.Post( srcPath );
		}
		// 一通り流し終わったので、完了通知を投げて処理が終わるのを待つ
		totalCount = count;
		hashBlock.Complete();
		await saveThumbBlock.Completion;
	}
}
