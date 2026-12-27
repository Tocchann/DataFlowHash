using System.IO;

namespace UniqueCopyFile.Services;

public static class EnumAllFiles
{
	public static IEnumerable<string> EnumerateAllFiles( string folderPath, bool recursive )
	{
		var files = Directory.EnumerateFiles( folderPath );
		foreach( var file in files )
		{
			yield return file;
		}
		if( recursive )
		{
			var subFolders = Directory.EnumerateDirectories( folderPath );
			foreach( var subFolder in subFolders )
			{
				foreach( var file in EnumerateAllFiles( subFolder, recursive ) )
				{
					yield return file;
				}
			}
		}
	}
}
