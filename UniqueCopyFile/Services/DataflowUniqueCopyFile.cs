using System.Collections.Concurrent;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks.Dataflow;
using UniqueCopyFile.Services.Interfaces;

namespace UniqueCopyFile.Services;

public class DataflowUniqueCopyFile : IUniqueCopyFile
{
	private readonly int _hashDegree;
	private readonly int _copyDegree;
	private readonly int _thumbnailDegree;
	private readonly int _capacity;

	// ハッシュとコピーはストレージ負荷、サムネイルはCPU負荷に合わせて別々に制限する。
	public DataflowUniqueCopyFile()
		: this(
			Math.Max( 1, Math.Min( Environment.ProcessorCount, 4 ) ),
			Math.Max( 1, Math.Min( Environment.ProcessorCount, 2 ) ),
			Math.Max( 1, Math.Min( Environment.ProcessorCount, 3 ) ),
			Math.Max( 2, Math.Min( Environment.ProcessorCount, 4 ) ) )
	{
	}

	public DataflowUniqueCopyFile( int degree, int capacity )
		: this( degree, Math.Min( degree, 2 ), degree, capacity )
	{
	}

	public DataflowUniqueCopyFile( int hashDegree, int copyDegree, int thumbnailDegree, int capacity )
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero( hashDegree );
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero( copyDegree );
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero( thumbnailDegree );
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero( capacity );

		_hashDegree = hashDegree;
		_copyDegree = copyDegree;
		_thumbnailDegree = thumbnailDegree;
		_capacity = capacity;
	}

	public async Task ExecuteAsync( string baseFolder, IProgress<int> progress, CancellationToken cancellationToken )
	{
		IUniqueCopyFile.CreateDestFolders( baseFolder, "DataFlow", out var contentsFolder, out var thumbFolder );
		// 任意ブロックの失敗や呼び出し元のキャンセルを、入力待ち中の全ブロックへ伝播する。
		using var lifetime = CancellationTokenSource.CreateLinkedTokenSource( cancellationToken );
		var token = lifetime.Token;
		var srcFolder = Path.Combine( baseFolder, "Source" );
		var progressSync = new Lock();
		var totalCount = 0;
		var pendingProgress = 0;
		var totalCountKnown = false;
		// ハッシュを並列化しても、同一宛先の先着1件だけを後段へ通す。
		var preparedPaths = new ConcurrentDictionary<string, byte>( StringComparer.OrdinalIgnoreCase );
		var preparedThumbnailPaths = new ConcurrentDictionary<string, byte>( StringComparer.OrdinalIgnoreCase );

		// 列挙結果を無制限の入口へ流し、ハッシュブロック以後のキューだけを有界化する。
		var ingress = new BufferBlock<string>( new DataflowBlockOptions
		{
			CancellationToken = token
		} );
		var hashBlock = new TransformBlock<string, CopyRequest>( async srcPath =>
		{
			token.ThrowIfCancellationRequested();
			var hashValue = await HashService.ComputeHashAsync( srcPath, token ).ConfigureAwait( false );
			var destPath = Path.Combine( contentsFolder, hashValue + Path.GetExtension( srcPath ) );
			return new CopyRequest(
				srcPath,
				destPath,
				preparedPaths.TryAdd( destPath, 0 ) );
		}, Options( _hashDegree ) );
		var copyBlock = new ActionBlock<CopyRequest>( request =>
		{
			try
			{
				if( File.Exists( request.DestinationPath ) )
				{
					request.SetCopyCompleted( false );
					return;
				}

				File.Copy( request.SourcePath, request.DestinationPath, false );
				request.SetCopyCompleted( true );
			}
			catch( IOException ex ) when( IsDestinationExistsError( ex ) )
			{
				// コピー開始後に同じ宛先が別処理で作成された場合も、既存ファイルを優先する。
				request.SetCopyCompleted( false );
			}
			catch( Exception ex )
			{
				request.SetCopyFailed( ex );
				throw;
			}
			finally
			{
				CompleteBranch( request );
			}
		}, Options( _copyDegree ) );
		// コピーキューの受理を確認してからデコード段階へ渡し、2分岐を確実に開始する。
		var dispatchBlock = new TransformBlock<CopyRequest, CopyRequest>( async request =>
		{
			if( !await copyBlock.SendAsync( request, token ).ConfigureAwait( false ) )
			{
				token.ThrowIfCancellationRequested();
				throw new InvalidOperationException( "Dataflow のコピー処理がファイルを受理しませんでした。" );
			}
			return request;
		}, Options( _capacity ) );
		// WICデコード中に次の入力を保持しすぎないよう、有界なデコード段階で並列化する。
		var decodeThumbnailBlock = new TransformBlock<CopyRequest, ThumbnailWork>( request =>
			new ThumbnailWork( request, GenerateThumbnail.Generate( request.SourcePath ) ),
			Options( _thumbnailDegree ) );
		// PNGエンコードと軽量な後処理をまとめ、独立したデコードスロットを解放する。
		var finishThumbnailBlock = new ActionBlock<ThumbnailWork>( async work =>
		{
			// コピー成否だけを待ち、既存コンテンツでも不足しているサムネイルを補完する。
			await work.Request.CopyCompleted.WaitAsync( token ).ConfigureAwait( false );

			var thumbImage = GenerateThumbnail.SaveToBytes( work.Bitmap );
			var hashValue = HashService.ComputeHash( thumbImage );
			var thumbPath = Path.Combine( thumbFolder, hashValue + ".png" );
			if( preparedThumbnailPaths.TryAdd( thumbPath, 0 ) )
			{
				File.WriteAllBytes( thumbPath, thumbImage );
			}
			CompleteBranch( work.Request );
		}, Options( _thumbnailDegree ) );
		var skippedBlock = new ActionBlock<CopyRequest>( _ => ReportCompleted(),
			Options( 1 ) );

		// 重複ファイルはコピー処理を通さず、コピーとサムネイルの両終端だけ完了を監視する。
		IDataflowBlock[] blocks =
		[
			ingress, hashBlock, dispatchBlock, copyBlock,
			decodeThumbnailBlock, finishThumbnailBlock, skippedBlock
		];
		var links = new DataflowLinkOptions { PropagateCompletion = true };
		ingress.LinkTo( hashBlock, links );
		hashBlock.LinkTo( dispatchBlock, links, static request => request.RequiresCopy );
		hashBlock.LinkTo( skippedBlock, links, static request => !request.RequiresCopy );
		dispatchBlock.LinkTo( decodeThumbnailBlock, links );
		decodeThumbnailBlock.LinkTo( finishThumbnailBlock, links );

		ExceptionDispatchInfo? failure = null;
		// 下流の失敗だけで入力送信が停止せずデッドロックしないよう、全ブロックを監視する。
		var copyCompletion = CompleteCopyAfterDispatchAsync();
		var monitors = Task.WhenAll( blocks.Select( block => MonitorAsync( block.Completion ) ).Append( copyCompletion ) );
		try
		{
			var acceptedCount = 0;
			foreach( var path in EnumAllFiles.EnumerateAllFiles( srcFolder, true ) )
			{
				if( !await ingress.SendAsync( path, token ).ConfigureAwait( false ) )
				{
					token.ThrowIfCancellationRequested();
					throw new InvalidOperationException( "Dataflow の入力がファイルを受理しませんでした。" );
				}
				acceptedCount++;
			}

			// 総数確定前の完了分も、0ではなく確定後の総数で通知する。
			SetTotalCount( acceptedCount );
			ingress.Complete();
		}
		catch( Exception ex )
		{
			if( ex is not OperationCanceledException || !token.IsCancellationRequested )
			{
				RecordFailure( ex );
			}
			lifetime.Cancel();
		}
		finally
		{
			await monitors.ConfigureAwait( false );
		}

		failure?.Throw();
		cancellationToken.ThrowIfCancellationRequested();

		// 各ブロックの実効並列度はキュー容量を超えないようにし、メモリ使用量を制限する。
		ExecutionDataflowBlockOptions Options( int workers ) => new()
		{
			BoundedCapacity = _capacity,
			MaxDegreeOfParallelism = Math.Min( workers, _capacity ),
			EnsureOrdered = false,
			CancellationToken = token
		};

		async Task MonitorAsync( Task completion )
		{
			try
			{
				await completion.ConfigureAwait( false );
			}
			catch( OperationCanceledException ) when( token.IsCancellationRequested )
			{
			}
			catch( Exception ex )
			{
				RecordFailure( ex );
				lifetime.Cancel();
			}
		}

		async Task CompleteCopyAfterDispatchAsync()
		{
			try
			{
				await dispatchBlock.Completion.ConfigureAwait( false );
				copyBlock.Complete();
			}
			catch( OperationCanceledException ) when( token.IsCancellationRequested )
			{
			}
			catch( Exception ex )
			{
				RecordFailure( ex );
				( (IDataflowBlock)copyBlock ).Fault( ex );
				lifetime.Cancel();
			}
		}

		void CompleteBranch( CopyRequest request )
		{
			if( request.CompleteBranch() )
			{
				ReportCompleted();
			}
		}

		void RecordFailure( Exception ex ) =>
			// 最初の例外をキャプチャし、監視タスク側の例外に上書きされないようにする。
			Interlocked.CompareExchange( ref failure, ExceptionDispatchInfo.Capture( ex ), null );

		void SetTotalCount( int value )
		{
			int reportsToFlush;
			lock( progressSync )
			{
				totalCount = value;
				totalCountKnown = true;
				reportsToFlush = pendingProgress;
				pendingProgress = 0;
			}

			for( var index = 0; index < reportsToFlush; index++ )
			{
				progress.Report( value );
			}
		}

		void ReportCompleted()
		{
			lock( progressSync )
			{
				if( !totalCountKnown )
				{
					pendingProgress++;
					return;
				}
			}

			progress.Report( totalCount );
		}

	}

	private static bool IsDestinationExistsError( IOException ex ) =>
		( ex.HResult & 0xFFFF ) is 80 or 183;

	private sealed class CopyRequest( string sourcePath, string destinationPath, bool requiresCopy )
	{
		private int _remainingBranches = 2;
		private readonly TaskCompletionSource<bool> _copyCompleted =
			new( TaskCreationOptions.RunContinuationsAsynchronously );

		public string SourcePath { get; } = sourcePath;
		public string DestinationPath { get; } = destinationPath;
		public bool RequiresCopy { get; } = requiresCopy;
		public Task<bool> CopyCompleted => _copyCompleted.Task;

		public bool CompleteBranch() => Interlocked.Decrement( ref _remainingBranches ) == 0;
		public void SetCopyCompleted( bool copied ) => _copyCompleted.TrySetResult( copied );
		public void SetCopyFailed( Exception ex ) => _copyCompleted.TrySetException( ex );
	}

	private sealed record ThumbnailWork( CopyRequest Request, System.Windows.Media.Imaging.BitmapSource Bitmap );
}
