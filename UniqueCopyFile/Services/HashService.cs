using System.IO;
using System.Security.Cryptography;

using UsingHashAlgorithm = System.Security.Cryptography.SHA256;
namespace UniqueCopyFile.Services;

public static class HashService
{
	public static async Task<string> ComputeHashAsync( string filePath, CancellationToken cancellationToken )
	{
		// コンテキストは無視してよい
		await using var stream = Open(filePath);
		var result = await UsingHashAlgorithm.HashDataAsync( stream, cancellationToken ).ConfigureAwait( false );
		var resultStr = Convert.ToHexString( result );
		return resultStr;
	}
	public static string ComputeHash( string filePath )
	{
		using var stream = Open(filePath);
		var result = UsingHashAlgorithm.HashData( stream );
		var resultStr = Convert.ToHexString( result );
		return resultStr;
	}
	public static string ComputeHash( byte[] data )
	{
		var result = UsingHashAlgorithm.HashData( data );
		var resultStr = Convert.ToHexString( result );
		return resultStr;
	}

	private static FileStream Open( string path ) => new( path, FileMode.Open, FileAccess.Read,
		FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan );

	internal static string ComputeHash( object bytes )
	{
		throw new NotImplementedException();
	}
}