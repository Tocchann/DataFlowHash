namespace UniqueCopyFile.Services.Interfaces;

public interface IFolderPicker
{
	string? PickFolder( string? initialFolder = null );
}
