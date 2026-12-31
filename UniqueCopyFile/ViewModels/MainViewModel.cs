using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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
		BaseFolder = string.Empty;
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
	[NotifyPropertyChangedFor( nameof( IsExpectedTimeVisible ) )]
	public partial bool IsBusy { get; set; }

	public bool CanConfigure => !IsBusy;
	private bool CanStart() => CanConfigure && !string.IsNullOrWhiteSpace( BaseFolder );

	[ObservableProperty]
	[NotifyCanExecuteChangedFor( nameof( StartCommand ) )]
	public partial string BaseFolder { get; set; }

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
		new(ScanMode.SimpleDataflow, "SimpleDataFlow", "Dataflow で単純なパイプライン処理を行い、UI スレッドに結果を通知します。"),
		new(ScanMode.Dataflow, "DataFlow", "Dataflow で有界パイプライン処理を行い、UI スレッドに結果を通知します。")
	];

	[RelayCommand( CanExecute = nameof( CanConfigure ) )]
	private void Browse()
	{
		var selectedFolder = _folderPicker.PickFolder( BaseFolder );
		if ( selectedFolder is not null )
		{
			BaseFolder = selectedFolder;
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
	[NotifyPropertyChangedFor( nameof( IsExpectedTimeVisible ) )]
	public partial TimeSpan ExpectedTime { get; set; }

	[ObservableProperty]
	[NotifyPropertyChangedFor( nameof( IsExpectedTimeVisible ) )]
	public partial DateTime ExpectedEndTime { get; set; }

	public bool IsExpectedTimeVisible => ExpectedTime > TimeSpan.Zero && ExpectedEndTime > DateTime.MinValue && IsBusy;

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
				ScanMode.SimpleDataflow => new SimpleDataflowUniqueCopyFile(),
				ScanMode.Dataflow => new DataflowUniqueCopyFile(),
				_ => throw new NotImplementedException()
			};
			var startTime = DateTime.Now;
			ElapsedTime = TimeSpan.Zero;
			ExpectedTime = TimeSpan.Zero;
			ExpectedEndTime = DateTime.MinValue;
			IsIndeterminate = true;
			ProgressValue = 0;
			ProgressMaximum = 0;
			int progressValue = 0;
			var progress = new Progress<int>( report =>
			{
				progressValue++;
				ProgressValue = progressValue;
				ElapsedTime = DateTime.Now - startTime;
				// 数が確定していない状況ではインジケータは計測中状態にしておく
				if( report == 0 )
				{
					return;
				}
				if( IsIndeterminate )
				{
					IsIndeterminate = false;
					ProgressMaximum = report;
				}
				if (progressValue > 0)
				{
					var estimatedTotalTime = TimeSpan.FromTicks( ElapsedTime.Ticks * ProgressMaximum / progressValue );
					ExpectedEndTime = startTime + estimatedTotalTime;
					ExpectedTime = TimeSpan.FromTicks( ElapsedTime.Ticks * (ProgressMaximum-progressValue) / progressValue );
				}
			} );
			await duplicateFinder.ExecuteAsync( BaseFolder, progress, token );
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

	public enum ScanMode { SingleThread, TaskRun, Parallel, SimpleDataflow, Dataflow }

	public sealed record ModeOption( ScanMode Mode, string Label, string Description );
}
