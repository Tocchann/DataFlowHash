namespace UniqueCopyFile.Services.Interfaces;

public interface IUniqueCopyFile
{
	Task ExecuteAsync( string sourceFolder, string destinationFolder, IProgress<(int progress, int total)> progress, CancellationToken cancellationToken );
}
