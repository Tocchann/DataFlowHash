//#define THUMB_WORK_TWO_BLOCK
using System.Collections.Concurrent;
using System.IO;
using System.Threading.Tasks.Dataflow;
using System.Windows.Media.Imaging;
using UniqueCopyFile.Services.Interfaces;

namespace UniqueCopyFile.Services;

public class SimpleDataflowUniqueCopyFile : IUniqueCopyFile
{
	public async Task ExecuteAsync( string baseFolder, IProgress<int> progress, CancellationToken cancellationToken )
	{
		IUniqueCopyFile.CreateDestFolders( baseFolder, "SimpleDataFlow", out var contentsFolder, out var thumbFolder );
		var parallelOptions = new ExecutionDataflowBlockOptions
		{
			EnsureOrdered = false,
			CancellationToken = cancellationToken
		};
		var srcFolder = Path.Combine( baseFolder, "Source" );
		var totalCount = 0;
		var preparedPaths = new ConcurrentDictionary<string, byte>( StringComparer.OrdinalIgnoreCase );
		var preparedThumbnailPaths = new ConcurrentDictionary<string, byte>( StringComparer.OrdinalIgnoreCase );

		// オリジナルファイルのハッシュかを行う
		var hashBlock = new TransformBlock<string, (string srcPath, string destPath)>( srcPath =>
		{
			var hashValue = HashService.ComputeHash( srcPath );
			var destPath = Path.Combine( contentsFolder, hashValue + Path.GetExtension( srcPath ) );
			return (srcPath, destPath);
		}, parallelOptions );
		var copyBlock = new TransformBlock<(string srcPath, string destPath), string>( request =>
		{
			var (srcPath, destPath) = request;
			var requiresCopy = preparedPaths.TryAdd( destPath, 0 );
			if( requiresCopy && !File.Exists( destPath ) )
			{
				File.Copy( srcPath, destPath, true );
			}
			return  srcPath;
		}, parallelOptions );
		// WICデコード中に次の入力を保持しすぎないよう、有界なデコード段階で並列化する。
		var decodeThumbnailBlock = new TransformBlock<string, BitmapSource>( request =>
		{
			var bitmap = GenerateThumbnail.Generate( request );
			return bitmap;
		}, parallelOptions );
		// PNGエンコードと軽量な後処理をまとめ、独立したデコードスロットを解放する。
#if THUMB_WORK_TWO_BLOCK
		var finishThumbnailBlock = new ActionBlock<BitmapSource>( async bitmap =>
		{
			var thumbImage = GenerateThumbnail.SaveToBytes( bitmap );
			var hashValue = HashService.ComputeHash( thumbImage );
			var thumbPath = Path.Combine( thumbFolder, hashValue + ".png" );
			var requiresWrite = preparedThumbnailPaths.TryAdd( thumbPath, 0 );
			if( requiresWrite && !File.Exists( thumbPath ) )
			{
				File.WriteAllBytes( thumbPath, thumbImage );
			}
			progress.Report( totalCount );
		}, parallelOptions );
#else
		var saveThumbnailBlock = new TransformBlock<BitmapSource, byte[]>( bitmap =>
		{
			var thumbImage = GenerateThumbnail.SaveToBytes( bitmap );
			return thumbImage;
		}, parallelOptions );
		var hashThumbnailBlock = new TransformBlock<byte[], (byte[] thumbImage, string hashValue )>( thumbImage =>
		{
			var hashValue = HashService.ComputeHash( thumbImage );
			return (thumbImage, hashValue);
		}, parallelOptions );
		var finishThumbnailBlock = new ActionBlock<(byte[] thumbImage, string hashValue )>( tuple =>
		{
			var (thumbImage, hashValue) = tuple;
			var thumbPath = Path.Combine( thumbFolder, hashValue + ".png" );
			var requiresWrite = preparedThumbnailPaths.TryAdd( thumbPath, 0 );
			if( requiresWrite && !File.Exists( thumbPath ) )
			{
				File.WriteAllBytes( thumbPath, thumbImage );
			}
			progress.Report( totalCount );
		}, parallelOptions );
#endif
		var links = new DataflowLinkOptions { PropagateCompletion = true };
		hashBlock.LinkTo( copyBlock, links );
		copyBlock.LinkTo( decodeThumbnailBlock, links );
#if THUMB_WORK_TWO_BLOCK
		decodeThumbnailBlock.LinkTo( finishThumbnailBlock, links );
#else
		decodeThumbnailBlock.LinkTo( saveThumbnailBlock, links );
		saveThumbnailBlock.LinkTo( hashThumbnailBlock, links );
		hashThumbnailBlock.LinkTo( finishThumbnailBlock, links );
#endif

		// 再送しつつもれなく送信する(キューがパンクする可能性も０ではないので…)
		int accumulatedCount = 0;
		foreach( var srcPath in EnumAllFiles.EnumerateAllFiles( srcFolder, true ) )
		{
			await hashBlock.SendAsync( srcPath, cancellationToken ).ConfigureAwait( false );
			accumulatedCount++;
		}
		totalCount = accumulatedCount;
		hashBlock.Complete();
		await finishThumbnailBlock.Completion;
	}
}
