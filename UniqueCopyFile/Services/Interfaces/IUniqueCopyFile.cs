using System.IO;

namespace UniqueCopyFile.Services.Interfaces;

public interface IUniqueCopyFile
{
	Task ExecuteAsync( string baseFolder, IProgress<(int progress, int total)> progress, CancellationToken cancellationToken );

	public static void CreateDestFolders( string baseFolder, out string contentsFolder, out string thumbFolder )
	{
		contentsFolder = Path.Combine( baseFolder, "Contents" );
		thumbFolder = Path.Combine( baseFolder, "Thumbnails" );
		if( !Directory.Exists( contentsFolder ) )
		{
			Directory.CreateDirectory( contentsFolder );
		}
		if( !Directory.Exists( thumbFolder ) )
		{
			Directory.CreateDirectory( thumbFolder );
		}
	}
}
