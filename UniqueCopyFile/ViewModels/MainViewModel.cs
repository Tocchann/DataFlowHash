using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Security.Cryptography.X509Certificates;
using UniqueCopyFile.Services;
using UniqueCopyFile.Services.Interfaces;

namespace UniqueCopyFile.ViewModels;

public partial class MainViewModel : ObservableObject
{
	private readonly IFolderPicker _folderPicker;

	public MainViewModel()
		: this( new FolderPicker() )
	{
	}

	public MainViewModel( IFolderPicker folderPicker )
	{
		_folderPicker = folderPicker;
		SourceFolder = string.Empty;
		DestinationFolder = string.Empty;
		SelectedMode = Modes[0];
		IsIndeterminate = false;
		ProgressMaximum = 0;
		ProgressValue = 0;
	}

	[ObservableProperty]
	[NotifyPropertyChangedFor( nameof( CanConfigure ) )]
	[NotifyCanExecuteChangedFor( nameof( StartCommand ) )]
	[NotifyCanExecuteChangedFor( nameof( BrowseCommand ) )]
	[NotifyCanExecuteChangedFor( nameof( CancelCommand ) )]
	public partial bool IsBusy { get; set; }

	public bool CanConfigure => !IsBusy;
	private bool CanStart() => CanConfigure && !string.IsNullOrWhiteSpace( SourceFolder ) && !string.IsNullOrWhiteSpace( DestinationFolder );

	[ObservableProperty]
	[NotifyCanExecuteChangedFor( nameof( StartCommand ) )]
	public partial string SourceFolder { get; set; }

	[ObservableProperty]
	[NotifyCanExecuteChangedFor( nameof( StartCommand ) )]
	public partial string DestinationFolder { get; set; }

	[ObservableProperty]
	[NotifyPropertyChangedFor( nameof( IsSyncMode ) )]
	[NotifyPropertyChangedFor( nameof( IsAsyncMode ) )]
	public partial ModeOption SelectedMode { get; set; }
	public bool IsSyncMode => SelectedMode.Mode == ScanMode.SingleThread;
	public bool IsAsyncMode => SelectedMode.Mode != ScanMode.SingleThread;

	public IReadOnlyList<ModeOption> Modes { get; } =
	[
		new(ScanMode.SingleThread, "UIスレッド・DoEvents", "UIスレッドで逐次処理を行い、DoEvents で UI を更新します。"),
		new(ScanMode.TaskRun, "Task.Run", "Task.Run で逐次処理を行い、UI スレッドに結果を通知します。"),
		new(ScanMode.Parallel, "Parallel.For", "Parallel.For で並列処理を行い、UI スレッドに結果を通知します。"),
		new(ScanMode.Dataflow, "DataFlow", "Dataflow で有界パイプライン処理を行い、UI スレッドに結果を通知します。")
	];

	[RelayCommand( CanExecute = nameof( CanConfigure ) )]
	private void Browse( string folderType )
	{
		var folder = folderType switch
		{
			"Source" => SourceFolder,
			"Destination" => DestinationFolder,
			_ => throw new ArgumentException( "Invalid folder type", nameof( folderType ) )
		};	
		var selectedFolder = _folderPicker.PickFolder( folder );
		if ( selectedFolder is not null )
		{
			switch( folderType )
			{
				case "Source":
					SourceFolder = selectedFolder;
					break;
				case "Destination":
					DestinationFolder = selectedFolder;
					break;
			}
		}
	}

	[ObservableProperty]
	public partial bool IsIndeterminate { get; set; }

	[ObservableProperty]
	public partial long ProgressValue { get; set; }

	[ObservableProperty]
	public partial long ProgressMaximum { get; set; }

	[ObservableProperty]
	public partial TimeSpan ElapsedTime { get; set; }

	[ObservableProperty]
	public partial TimeSpan ExpectedTime { get; set; }

	[ObservableProperty]
	public partial DateTime ExpectedEndTime { get; set; }

	[RelayCommand( CanExecute = nameof( CanStart ), IncludeCancelCommand = true )]
	private async Task StartAsync( CancellationToken token )
	{
		try
		{
			IsBusy = true;
			IUniqueCopyFile duplicateFinder = SelectedMode.Mode switch
			{
				ScanMode.SingleThread => new SingleThreadUniqueCopyFile(),
				ScanMode.TaskRun => new TaskRunUniqueCopyFile(),
				ScanMode.Parallel => new ParallelUniqueCopyFile(),
				ScanMode.Dataflow => new DataflowUniqueCopyFile(),
				_ => throw new NotImplementedException()
			};
			var startTime = DateTime.Now;
			ElapsedTime = TimeSpan.Zero;
			ExpectedTime = TimeSpan.Zero;
			ExpectedEndTime = DateTime.Now;
			IsIndeterminate = true;
			var progress = new Progress<(int progress, int total)>( report =>
			{
				var (progressValue, total) = report;
				// インジケータが無限モードになっている場合ははじめての呼び出しで解除する
				if( IsIndeterminate )
				{
					IsIndeterminate = false;
					ProgressMaximum = total;
				}
				ProgressValue = progressValue;
				ElapsedTime = DateTime.Now - startTime;
				if (progressValue > 0)
				{
					var estimatedTotalTime = TimeSpan.FromTicks( ElapsedTime.Ticks * total / progressValue );
					ExpectedTime = estimatedTotalTime;
					ExpectedEndTime = startTime + estimatedTotalTime;
				}
			} );
			await duplicateFinder.ExecuteAsync( SourceFolder, DestinationFolder, progress, token );
		}
		catch( OperationCanceledException )
		{
			// キャンセルした場合は何も言わない(エラーはそのままエラーで放置)
		}
		finally
		{
			IsBusy = false;
		}
	}
	[RelayCommand(CanExecute = nameof( IsBusy ) )]
	private void Cancel()
	{
		StartCommand.Cancel();
	}

	public enum ScanMode { SingleThread, TaskRun, Parallel, Dataflow }

	public sealed record ModeOption( ScanMode Mode, string Label, string Description );
}
