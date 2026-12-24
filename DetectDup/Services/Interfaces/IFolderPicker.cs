namespace DetectDup.Services.Interfaces;

public interface IFolderPicker
{
	string? PickFolder( string? initialFolder = null );
}
