using DetectDup.Services.Interfaces;

namespace DetectDup.Services;

public class DataflowUniqueCopyFile : IUniqueCopyFile
{
	public Task ExecuteAsync( string sourceFolder, string destinationFolder, IProgress<(int progress, int total)> progress, CancellationToken cancellationToken )
	{
		throw new NotImplementedException();
	}
}
