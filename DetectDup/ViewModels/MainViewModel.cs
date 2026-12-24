using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DetectDup.Services;
using DetectDup.Services.Interfaces;

namespace DetectDup.ViewModels;

public partial class MainViewModel : ObservableObject
{
	private readonly IFolderPicker folderPicker;

	public MainViewModel()
		: this( new FolderPicker() )
	{
	}

	public MainViewModel( IFolderPicker folderPicker )
	{
		this.folderPicker = folderPicker;
	}

	[ObservableProperty]
	private string folder = "";

	[RelayCommand]
	private void Browse()
	{
		var selectedFolder = folderPicker.PickFolder( Folder );
		if ( selectedFolder is not null )
			Folder = selectedFolder;
	}
}
