using System.IO;
using System.Windows;
using UniqueCopyFile.Services.Interfaces;
using Microsoft.Win32;

namespace UniqueCopyFile.Services;

public sealed class FolderPicker : IFolderPicker
{
	public string? PickFolder( string? initialFolder = null )
	{
		var dispatcher = Application.Current?.Dispatcher;
		if ( dispatcher is not null && !dispatcher.CheckAccess() )
			throw new InvalidOperationException( "フォルダー選択ダイアログは UI スレッドから表示してください。" );

		var dialog = new OpenFolderDialog
		{
			Title = "走査するフォルダーを選択",
		};

		if ( !string.IsNullOrWhiteSpace( initialFolder ) && Directory.Exists( initialFolder ) )
			dialog.InitialDirectory = initialFolder;

		var owner = Application.Current?.Windows
			.OfType<Window>()
			.FirstOrDefault( window => window.IsActive )
			?? Application.Current?.MainWindow;

		return (owner is null ? dialog.ShowDialog() : dialog.ShowDialog( owner )) == true
			? dialog.FolderName
			: null;
	}
}
