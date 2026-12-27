using System.IO;
using System.Security.Cryptography;

using UsingHashAlgorithm = System.Security.Cryptography.SHA512;
namespace UniqueCopyFile.Services;

public static class HashService
{
	public static async Task<string> ComputeHashAsync( string filePath, CancellationToken cancellationToken )
	{
		// コンテキストは無視してよい
		await using var stream = Open(filePath);
		var result = await UsingHashAlgorithm.HashDataAsync( stream, cancellationToken ).ConfigureAwait( false );
		return Convert.ToHexString( result );
	}
	public static string ComputeHash( string filePath )
	{
		using var stream = Open(filePath);
		var result = UsingHashAlgorithm.HashData( stream );
		return Convert.ToHexString( result );
	}

	private static FileStream Open( string path ) => new( path, FileMode.Open, FileAccess.Read,
		FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan );
}