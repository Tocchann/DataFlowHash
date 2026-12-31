using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UniqueCopyFile.Services;
using UniqueCopyFile.Services.Interfaces;
using Xunit;

namespace UniqueCopyFile.Tests;

public sealed class UniqueCopyFileTests : IDisposable
{
	private static readonly TimeSpan Timeout = TimeSpan.FromSeconds( 15 );
	private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory( "DataFlowHash-Copy-" );

	[Theory]
	[InlineData( "SingleThread" )]
	[InlineData( "TaskRun" )]
	[InlineData( "Parallel" )]
	[InlineData( "Dataflow" )]
	public async Task CopiesEachUniqueImageOnceAndReportsEveryInput( string implementation )
	{
		var sourceFolder = Directory.CreateDirectory( Path.Combine( _folder.FullName, "Source" ) );
		Directory.CreateDirectory( Path.Combine( sourceFolder.FullName, "nested" ) );
		WriteImage( Path.Combine( sourceFolder.FullName, "first.png" ), 0x20 );
		WriteImage( Path.Combine( sourceFolder.FullName, "duplicate.png" ), 0x20 );
		File.Copy(
			Path.Combine( sourceFolder.FullName, "first.png" ),
			Path.Combine( sourceFolder.FullName, "same-thumbnail.jpg" ) );
		WriteImage( Path.Combine( sourceFolder.FullName, "nested", "second.png" ), 0xE0 );
		var progress = new RecordingProgress();
		var service = CreateService( implementation );

		await service.ExecuteAsync( _folder.FullName, progress, default ).WaitAsync( Timeout );

		var outputPrefix = GetOutputPrefix( implementation );
		var contentFiles = Directory.EnumerateFiles(
			Path.Combine( _folder.FullName, outputPrefix, "Contents" ) ).ToArray();
		var thumbnailFiles = Directory.EnumerateFiles(
			Path.Combine( _folder.FullName, outputPrefix, "Thumbnails" ) ).ToArray();
		Assert.Equal( 3, contentFiles.Length );
		Assert.Equal( 2, thumbnailFiles.Length );
		Assert.Equal( 4, progress.Count );
		Assert.All( progress.Values, value => Assert.Equal( 4, value ) );

		foreach( var sourcePath in Directory.EnumerateFiles( sourceFolder.FullName, "*", SearchOption.AllDirectories ) )
		{
			var expectedPath = Path.Combine(
				_folder.FullName,
				outputPrefix,
				"Contents",
				HashService.ComputeHash( sourcePath ) + Path.GetExtension( sourcePath ) );
			Assert.Contains( expectedPath, contentFiles );
		}
	}

	[Theory]
	[InlineData( "SingleThread" )]
	[InlineData( "TaskRun" )]
	[InlineData( "Parallel" )]
	[InlineData( "Dataflow" )]
	public async Task PreservesAnExistingDestinationFile( string implementation )
	{
		var sourceFolder = Directory.CreateDirectory( Path.Combine( _folder.FullName, "Source" ) );
		var sourcePath = Path.Combine( sourceFolder.FullName, "source.png" );
		WriteImage( sourcePath, 0x20 );
		var outputPrefix = GetOutputPrefix( implementation );
		var destinationPath = Path.Combine(
			_folder.FullName,
			outputPrefix,
			"Contents",
			HashService.ComputeHash( sourcePath ) + ".png" );
		Directory.CreateDirectory( Path.GetDirectoryName( destinationPath )! );
		var existingContent = new byte[] { 9, 8, 7, 6 };
		File.WriteAllBytes( destinationPath, existingContent );

		await CreateService( implementation ).ExecuteAsync(
			_folder.FullName,
			new RecordingProgress(),
			default ).WaitAsync( Timeout );

		Assert.Equal( existingContent, File.ReadAllBytes( destinationPath ) );
		var thumbnailFiles = Directory.EnumerateFiles(
			Path.Combine( _folder.FullName, outputPrefix, "Thumbnails" ) ).ToArray();
		Assert.Equal( implementation == "Dataflow" ? 1 : 0, thumbnailFiles.Length );
	}

	[Theory]
	[InlineData( "SingleThread" )]
	[InlineData( "TaskRun" )]
	[InlineData( "Parallel" )]
	[InlineData( "Dataflow" )]
	public async Task HandlesAnEmptySourceFolder( string implementation )
	{
		Directory.CreateDirectory( Path.Combine( _folder.FullName, "Source" ) );
		var progress = new RecordingProgress();

		await CreateService( implementation ).ExecuteAsync( _folder.FullName, progress, default )
			.WaitAsync( Timeout );

		Assert.Equal( 0, progress.Count );
		Assert.Empty( Directory.EnumerateFileSystemEntries(
			Path.Combine( _folder.FullName, GetOutputPrefix( implementation ), "Contents" ) ) );
	}

	[Theory]
	[InlineData( "SingleThread" )]
	[InlineData( "TaskRun" )]
	[InlineData( "Parallel" )]
	[InlineData( "Dataflow" )]
	public async Task HonorsCancellationBeforeInputIsAccepted( string implementation )
	{
		Directory.CreateDirectory( Path.Combine( _folder.FullName, "Source" ) );
		using var cancellation = new CancellationTokenSource();
		await cancellation.CancelAsync();

		await Assert.ThrowsAnyAsync<OperationCanceledException>( () =>
			CreateService( implementation )
				.ExecuteAsync( _folder.FullName, new RecordingProgress(), cancellation.Token )
				.WaitAsync( Timeout ) );
	}

	[Theory]
	[InlineData( "SingleThread" )]
	[InlineData( "TaskRun" )]
	[InlineData( "Parallel" )]
	[InlineData( "Dataflow" )]
	public async Task CancelsWhileProcessingAFile( string implementation )
	{
		var sourceFolder = Directory.CreateDirectory( Path.Combine( _folder.FullName, "Source" ) );
		await using( var stream = File.Create( Path.Combine( sourceFolder.FullName, "large.png" ) ) )
		{
			stream.SetLength( 128 * 1024 * 1024 );
		}
		using var cancellation = new CancellationTokenSource( TimeSpan.FromMilliseconds( 20 ) );

		await Assert.ThrowsAnyAsync<OperationCanceledException>( () =>
			CreateService( implementation )
				.ExecuteAsync( _folder.FullName, new RecordingProgress(), cancellation.Token )
				.WaitAsync( Timeout ) );
	}

	[Theory]
	[InlineData( "SingleThread" )]
	[InlineData( "TaskRun" )]
	[InlineData( "Parallel" )]
	[InlineData( "Dataflow" )]
	public async Task PropagatesThumbnailFailure( string implementation )
	{
		var sourceFolder = Directory.CreateDirectory( Path.Combine( _folder.FullName, "Source" ) );
		for( var index = 0; index < 32; index++ )
		{
			File.WriteAllBytes( Path.Combine( sourceFolder.FullName, $"{index}.png" ), [ (byte)index, 1, 2, 3 ] );
		}

		var service = implementation == "Dataflow"
			? new DataflowUniqueCopyFile( 4, 1, 4, 1 )
			: CreateService( implementation );
		var error = await Record.ExceptionAsync( () =>
			service
				.ExecuteAsync( _folder.FullName, new RecordingProgress(), default )
				.WaitAsync( Timeout ) );

		Assert.NotNull( error );
		Assert.IsNotType<OperationCanceledException>( error );
	}

	public void Dispose() => _folder.Delete( recursive: true );

	private static IUniqueCopyFile CreateService( string implementation ) => implementation switch
	{
		"SingleThread" => new SingleThreadUniqueCopyFile(),
		"TaskRun" => new TaskRunUniqueCopyFile(),
		"Parallel" => new ParallelUniqueCopyFile(),
		"Dataflow" => new DataflowUniqueCopyFile( 2, 1, 2, 2 ),
		_ => throw new ArgumentOutOfRangeException( nameof( implementation ), implementation, null )
	};

	private static string GetOutputPrefix( string implementation ) => implementation switch
	{
		"SingleThread" => "Single",
		"TaskRun" => "TaskRun",
		"Parallel" => "Parallel",
		"Dataflow" => "DataFlow",
		_ => throw new ArgumentOutOfRangeException( nameof( implementation ), implementation, null )
	};

	private static void WriteImage( string path, byte value )
	{
		var pixels = new[] { value, value, value, (byte)0xFF };
		var bitmap = BitmapSource.Create( 1, 1, 96, 96, PixelFormats.Bgra32, null, pixels, 4 );
		var encoder = new PngBitmapEncoder();
		encoder.Frames.Add( BitmapFrame.Create( bitmap ) );
		using var stream = File.Create( path );
		encoder.Save( stream );
	}

	private sealed class RecordingProgress : IProgress<int>
	{
		private int _count;
		private readonly List<int> _values = [];

		public int Count => Volatile.Read( ref _count );
		public int[] Values
		{
			get
			{
				lock( _values )
				{
					return [ .. _values ];
				}
			}
		}

		public void Report( int value )
		{
			Interlocked.Increment( ref _count );
			lock( _values )
			{
				_values.Add( value );
			}
		}
	}
}
