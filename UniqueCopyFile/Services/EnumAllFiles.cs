using System.IO;

namespace UniqueCopyFile.Services;

public static class EnumAllFiles
{
	public static IEnumerable<string> EnumerateAllFiles( string folderPath, string searchPattern, bool recursive )
	{
		var files = Directory.EnumerateFiles( folderPath, searchPattern );
		foreach( var file in files )
		{
			yield return file;
		}
		if( recursive )
		{
			var subFolders = Directory.EnumerateDirectories( folderPath );
			foreach( var subFolder in subFolders )
			{
				foreach( var file in EnumerateAllFiles( subFolder, searchPattern, recursive ) )
				{
					yield return file;
				}
			}
		}
	}
}
