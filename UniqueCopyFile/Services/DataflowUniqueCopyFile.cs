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
		string[] allFiles;
		// ここでカーソルを砂時計に変えておく(ファイルの列挙は時間がかかるので、砂時計を出して待機してもらう)
		using( var keepCursor = new KeepWaitCursor() )
		{
			var srcFolder = Path.Combine( baseFolder, "Source" );
			allFiles = EnumAllFiles.EnumerateAllFiles( srcFolder, true ).ToArray();
		}
		var totalCount = allFiles.Length;
		// ハッシュを並列化しても、同一宛先の先着1件だけを後段へ通す。
		var preparedPaths = new ConcurrentDictionary<string, byte>( StringComparer.OrdinalIgnoreCase );
		var preparedThumbnailPaths = new ConcurrentDictionary<string, byte>( StringComparer.OrdinalIgnoreCase );

		// 入力を有界化し、下流が飽和したときは列挙側までバックプレッシャーを伝える。
		var ingress = new BufferBlock<string>( new DataflowBlockOptions
		{
			BoundedCapacity = _capacity,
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
			progress.Report( totalCount );
		}, Options( _capacity ) );
		var skippedBlock = new ActionBlock<CopyRequest>( _ => progress.Report( totalCount ),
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
			foreach( var path in allFiles )
			{
				if( !await ingress.SendAsync( path, token ).ConfigureAwait( false ) )
				{
					token.ThrowIfCancellationRequested();
					throw new InvalidOperationException( "Dataflow の入力がファイルを受理しませんでした。" );
				}
			}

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
