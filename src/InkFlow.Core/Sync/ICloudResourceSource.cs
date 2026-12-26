namespace InkFlow.Core.Sync;

public interface ICloudResourceSource : IDisposable
{
    string SourceDisplayName { get; }

    Task<IReadOnlyList<CloudResourceEntry>> ListAsync(
        string directoryPath,
        CancellationToken cancellationToken = default);

    Task<CloudReadResult> ReadBytesAsync(
        CloudResourceEntry entry,
        CancellationToken cancellationToken = default);
}
