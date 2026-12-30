using System.IO;

namespace UniqueCopyFile.Services.Interfaces;

public interface IUniqueCopyFile
{
	Task ExecuteAsync( string baseFolder, IProgress<int> progress, CancellationToken cancellationToken );

	public static void CreateDestFolders( string baseFolder, string prefix, out string contentsFolder, out string thumbFolder )
	{
		contentsFolder = Path.Combine( baseFolder, prefix, "Contents" );
		thumbFolder = Path.Combine( baseFolder, prefix, "Thumbnails" );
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
