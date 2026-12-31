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
		var preparedPaths = new HashSet<string>( StringComparer.OrdinalIgnoreCase );

		var hashBlock = new TransformBlock<string, CopyRequest>( srcPath =>
		{
			var hashValue = HashService.ComputeHash( srcPath );
			var destPath = Path.Combine( contentsFolder, hashValue + Path.GetExtension( srcPath ) );
			var requiresCopy = /*!File.Exists( destPath ) &&*/ preparedPaths.Add( destPath );
			return new CopyRequest( srcPath, destPath, requiresCopy );
		}, parallelOptions );
		var broadcastBlock = new BroadcastBlock<CopyRequest>( request => request, parallelOptions );
		var copyBlock = new ActionBlock<CopyRequest>( request =>
		{
			File.Copy( request.SourcePath, request.DestinationPath, true );
			ReportBranchCompleted( request );
		}, parallelOptions );
		// WICデコード中に次の入力を保持しすぎないよう、有界なデコード段階で並列化する。
		var decodeThumbnailBlock = new TransformBlock<CopyRequest, (CopyRequest request, BitmapSource bitmap)>( request =>
		{
			var bitmap = GenerateThumbnail.Generate( request.SourcePath );
			return (request, bitmap);
		}, parallelOptions );
		// PNGエンコードと軽量な後処理をまとめ、独立したデコードスロットを解放する。
		var finishThumbnailBlock = new ActionBlock<(CopyRequest request, BitmapSource bitmap)>( async tuple =>
		{
			var (request, bitmap) = tuple;
			var thumbImage = GenerateThumbnail.SaveToBytes( bitmap );
			var hashValue = HashService.ComputeHash( thumbImage );
			var thumbPath = Path.Combine( thumbFolder, hashValue + ".png" );
			File.WriteAllBytes( thumbPath, thumbImage );
			ReportBranchCompleted( request );
		}, parallelOptions );
		//var decodeThumbnailBlock = new TransformBlock<CopyRequest, (CopyRequest request, BitmapSource bitmap)>( request =>
		//{
		//	var bitmap = GenerateThumbnail.Generate( request.SourcePath );
		//	return (request, bitmap);
		//}, parallelOptions );
		//var saveThumbnailBlock = new TransformBlock<(CopyRequest request, BitmapSource bitmap),
		//										(CopyRequest request, byte[] thumbImage)>( tuple =>
		//{
		//	var (request, bitmap) = tuple;
		//	var thumbImage = GenerateThumbnail.SaveToBytes( bitmap );
		//	return (request, thumbImage);
		//}, parallelOptions );
		//var hashThumbnailBlock = new TransformBlock<(CopyRequest request, byte[] thumbImage),
		//											(CopyRequest request, byte[] thumbImage, string hashValue )>( tuple =>
		//{
		//	var (request, thumbImage) = tuple;
		//	var hashValue = HashService.ComputeHash( thumbImage );
		//	return (request, thumbImage, hashValue);
		//}, parallelOptions );
		//var writeThumbnailBlock = new ActionBlock<(CopyRequest request, byte[] thumbImage, string hashValue)>( tuple =>
		//{
		//	var (request, thumbImage, hashValue) = tuple;
		//	var thumbPath = Path.Combine( thumbFolder, hashValue + ".png" );
		//	File.WriteAllBytes( thumbPath, thumbImage );
		//	ReportBranchCompleted( request );
		//}, parallelOptions );
		var skippedBlock = new ActionBlock<CopyRequest>( _ =>
		{
			progress.Report( totalCount );
		}, parallelOptions );

		var links = new DataflowLinkOptions { PropagateCompletion = true };
		hashBlock.LinkTo( broadcastBlock, links );
		decodeThumbnailBlock.LinkTo( finishThumbnailBlock, links );
		//decodeThumbnailBlock.LinkTo( saveThumbnailBlock, links );
		//saveThumbnailBlock.LinkTo( hashThumbnailBlock, links );
		//hashThumbnailBlock.LinkTo( writeThumbnailBlock, links );

		broadcastBlock.LinkTo( copyBlock, links, static request => request.RequiresCopy );
		broadcastBlock.LinkTo( decodeThumbnailBlock, links, static request => request.RequiresCopy );
		broadcastBlock.LinkTo( skippedBlock, links, static request => !request.RequiresCopy );

		// 再送しつつもれなく送信する(キューがパンクする可能性も０ではないので…)
		totalCount = await SendWithRetryAsync( hashBlock, EnumAllFiles.EnumerateAllFiles( srcFolder, true ), cancellationToken );
		hashBlock.Complete();
		await Task.WhenAll( copyBlock.Completion, finishThumbnailBlock.Completion, skippedBlock.Completion );
		//await Task.WhenAll( copyBlock.Completion, writeThumbnailBlock.Completion, skippedBlock.Completion );

		void ReportBranchCompleted( CopyRequest request )
		{
			if( request.CompleteBranch() )
			{
				progress.Report( totalCount );
			}
		}
	}
	private static async Task<int> SendWithRetryAsync<T>( ITargetBlock<T> target, IEnumerable<T> allFiles, CancellationToken cancellationToken )
	{
		int count = 0;
		List<T>? retryFiles = null;
		foreach( var item in allFiles )
		{
			var result = await target.SendAsync( item, cancellationToken ).ConfigureAwait( false );
			if( result )
			{
				count++;
			}
			else
			{
				retryFiles ??= new List<T>();
				retryFiles.Add( item );
			}
		}
		// 再送を繰り返すようならここでリトライして再処理する
		if( retryFiles is not null )
		{
			await Task.Delay( 1000/retryFiles.Count() ).ConfigureAwait( false );
			count += await SendWithRetryAsync( target, retryFiles, cancellationToken );
		}
		return count;
	}

	private sealed class CopyRequest( string sourcePath, string destinationPath, bool requiresCopy )
	{
		private int _remainingBranches = 2;

		public string SourcePath { get; } = sourcePath;
		public string DestinationPath { get; } = destinationPath;
		public bool RequiresCopy { get; } = requiresCopy;

		public bool CompleteBranch() => Interlocked.Decrement( ref _remainingBranches ) == 0;
	}
}
