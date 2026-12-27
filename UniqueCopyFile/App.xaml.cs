using System.Windows;

namespace UniqueCopyFile;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
	private void Application_DispatcherUnhandledException( object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e )
	{
		MessageBox.Show( e.Exception.Message, "エラー", MessageBoxButton.OK, MessageBoxImage.Exclamation );
	}
}
