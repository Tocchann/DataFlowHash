namespace UniqueCopyFile.Services.Interfaces;

public interface IUniqueCopyFile
{
	Task ExecuteAsync( string baseFolder, IProgress<(int progress, int total)> progress, CancellationToken cancellationToken );
}
