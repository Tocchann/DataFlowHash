using UniqueCopyFile.Services.Interfaces;

namespace UniqueCopyFile.Services;

public class ParallelUniqueCopyFile : IUniqueCopyFile
{
	public Task ExecuteAsync( string sourceFolder, string destinationFolder, IProgress<(int progress, int total)> progress, CancellationToken cancellationToken )
	{
		throw new NotImplementedException();
	}
}
