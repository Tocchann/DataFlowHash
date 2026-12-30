using System.IO;
using System.Threading.Tasks.Dataflow;
using System.Windows.Media.Imaging;
using UniqueCopyFile.Services.Interfaces;

namespace UniqueCopyFile.Services;

public class DataflowUniqueCopyFile : IUniqueCopyFile
{
	public async Task ExecuteAsync( string baseFolder, IProgress<int> progress, CancellationToken cancellationToken )
	{
		IUniqueCopyFile.CreateDestFolders( baseFolder, "DataFlow", out var contentsFolder, out var thumbFolder );
		var parallelOptions = new ExecutionDataflowBlockOptions
		{
			EnsureOrdered = false,
			CancellationToken = cancellationToken
		};
		var srcFolder = Path.Combine( baseFolder, "Source" );
		var allFiles = EnumAllFiles.EnumerateAllFiles( srcFolder, true ).ToArray();
		var totalCount = allFiles.Length;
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
		var generateThumbnailBlock = new TransformBlock<CopyRequest, (CopyRequest request, BitmapSource bitmap)>( request =>
		{
			var bitmap = GenerateThumbnail.Generate( request.SourcePath );
			return (request, bitmap);
		}, parallelOptions );
		var saveThumbnailBlock = new TransformBlock<(CopyRequest request, BitmapSource bitmap),
												(CopyRequest request, byte[] thumbImage)>( tuple =>
		{
			var (request, bitmap) = tuple;
			var thumbImage = GenerateThumbnail.SaveToBytes( bitmap );
			return (request, thumbImage);
		}, parallelOptions );
		var hashThumbnailBlock = new TransformBlock<(CopyRequest request, byte[] thumbImage),
													(CopyRequest request, byte[] thumbImage, string hashValue )>( tuple =>
		{
			var (request, thumbImage) = tuple;
			var hashValue = HashService.ComputeHash( thumbImage );
			return (request, thumbImage, hashValue);
		}, parallelOptions );
		var writeThumbnailBlock = new ActionBlock<(CopyRequest request, byte[] thumbImage, string hashValue)>( tuple =>
		{
			var (request, thumbImage, hashValue) = tuple;
			var thumbPath = Path.Combine( thumbFolder, hashValue + ".png" );
			File.WriteAllBytes( thumbPath, thumbImage );
			ReportBranchCompleted( request );
		}, parallelOptions );
		var skippedBlock = new ActionBlock<CopyRequest>( _ =>
		{
			progress.Report( totalCount );
		}, parallelOptions );

		var links = new DataflowLinkOptions { PropagateCompletion = true };
		hashBlock.LinkTo( broadcastBlock, links );
		generateThumbnailBlock.LinkTo( saveThumbnailBlock, links );
		saveThumbnailBlock.LinkTo( hashThumbnailBlock, links );
		hashThumbnailBlock.LinkTo( writeThumbnailBlock, links );

		broadcastBlock.LinkTo( copyBlock, links, static request => request.RequiresCopy );
		broadcastBlock.LinkTo( generateThumbnailBlock, links, static request => request.RequiresCopy );
		broadcastBlock.LinkTo( skippedBlock, links, static request => !request.RequiresCopy );

		foreach( var srcPath in allFiles )
		{
			if( !await hashBlock.SendAsync( srcPath, cancellationToken ) )
			{
				throw new InvalidOperationException( "ハッシュ処理へ入力できませんで���た。" );
			}
		}
		hashBlock.Complete();
		await Task.WhenAll( copyBlock.Completion, writeThumbnailBlock.Completion, skippedBlock.Completion );

		void ReportBranchCompleted( CopyRequest request )
		{
			if( request.CompleteBranch() )
			{
				progress.Report( totalCount );
			}
		}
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
