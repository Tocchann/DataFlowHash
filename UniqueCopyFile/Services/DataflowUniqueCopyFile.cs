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
		using var copyLimit = new SemaphoreSlim( _copyDegree );
		using var thumbnailLimit = new SemaphoreSlim( _thumbnailDegree );
		var token = lifetime.Token;
		var srcFolder = Path.Combine( baseFolder, "Source" );
		var progressSync = new object();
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
				!File.Exists( destPath ) && preparedPaths.TryAdd( destPath, 0 ) );
		}, Options( _hashDegree ) );
		// 1ファイルのコピーとサムネイル生成を並行させ、両方の完了後に1回だけ進捗を通知する。
		var processBlock = new ActionBlock<CopyRequest>( async request =>
		{
			await Task.WhenAll(
				RunLimitedAsync( copyLimit, () =>
					File.Copy( request.SourcePath, request.DestinationPath, true ) ),
				RunLimitedAsync( thumbnailLimit, () =>
				{
					var bitmap = GenerateThumbnail.Generate( request.SourcePath );
					var thumbImage = GenerateThumbnail.SaveToBytes( bitmap );
					var hashValue = HashService.ComputeHash( thumbImage );
					var thumbPath = Path.Combine( thumbFolder, hashValue + ".png" );
					if( preparedThumbnailPaths.TryAdd( thumbPath, 0 ) )
					{
						File.WriteAllBytes( thumbPath, thumbImage );
					}
				} ) ).ConfigureAwait( false );
			ReportCompleted();
		}, Options( _capacity ) );
		var skippedBlock = new ActionBlock<CopyRequest>( _ => ReportCompleted(),
			Options( 1 ) );

		// 重複ファイルはコピー処理を通さず、完了通知だけを確定させる。
		IDataflowBlock[] blocks = [ingress, hashBlock, processBlock, skippedBlock];
		var links = new DataflowLinkOptions { PropagateCompletion = true };
		ingress.LinkTo( hashBlock, links );
		hashBlock.LinkTo( processBlock, links, static request => request.RequiresCopy );
		hashBlock.LinkTo( skippedBlock, links, static request => !request.RequiresCopy );

		ExceptionDispatchInfo? failure = null;
		// 下流の失敗だけで入力送信が停止せずデッドロックしないよう、全ブロックを監視する。
		var monitors = Task.WhenAll( blocks.Select( block => MonitorAsync( block.Completion ) ) );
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

		// 同期I/OやWIC処理をスレッドプールへ移し、処理種別ごとの上限内で並行させる。
		async Task RunLimitedAsync( SemaphoreSlim limit, Action action )
		{
			await limit.WaitAsync( token ).ConfigureAwait( false );
			try
			{
				await Task.Run( action, token ).ConfigureAwait( false );
			}
			finally
			{
				limit.Release();
			}
		}
	}

	private sealed class CopyRequest( string sourcePath, string destinationPath, bool requiresCopy )
	{
		public string SourcePath { get; } = sourcePath;
		public string DestinationPath { get; } = destinationPath;
		public bool RequiresCopy { get; } = requiresCopy;
	}
}
