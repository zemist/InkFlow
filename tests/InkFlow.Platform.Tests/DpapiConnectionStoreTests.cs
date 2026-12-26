using System.Text;
using InkFlow.Core.Sync;
using InkFlow.Platform.Security;

namespace InkFlow.Platform.Tests;

public sealed class DpapiConnectionStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _storePath;

    public DpapiConnectionStoreTests()
    {
        _tempDir = Path.Combine(
            Path.GetTempPath(),
            "InkFlowTests",
            "DpapiStore",
            Guid.NewGuid().ToString("N"));
        _storePath = Path.Combine(_tempDir, "seafile-connection.bin");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void SaveAndLoad_RoundTripsProfile_AndProtectsSecretsOnDisk()
    {
        const string token = "my-super-secret-repo-token-12345";
        const string serverUrl = "https://cloud.school.example/seafile/";
        var profile = SeafileConnectionProfile.Create(serverUrl, token);
        var store = new DpapiConnectionStore(_storePath);

        store.Save(profile);

        Assert.True(File.Exists(_storePath));
        var rawDiskText = Encoding.UTF8.GetString(File.ReadAllBytes(_storePath));
        Assert.DoesNotContain(token, rawDiskText, StringComparison.Ordinal);
        Assert.DoesNotContain("cloud.school.example", rawDiskText, StringComparison.OrdinalIgnoreCase);

        var loaded = store.Load();
        Assert.NotNull(loaded);
        Assert.Equal(profile.ServerUri, loaded.ServerUri);
        Assert.Equal(profile.Token, loaded.Token);
    }

    [Fact]
    public void Save_AtomicallyOverwritesExistingProfile_WithoutLeavingTempFiles()
    {
        var store = new DpapiConnectionStore(_storePath);
        var first = SeafileConnectionProfile.Create("https://first.example.com", "token-1");
        var second = SeafileConnectionProfile.Create("https://second.example.com:8443/sub", "token-2");

        store.Save(first);
        store.Save(second);

        var loaded = store.Load();
        Assert.NotNull(loaded);
        Assert.Equal(second.ServerUri, loaded.ServerUri);
        Assert.Equal(second.Token, loaded.Token);

        var files = Directory.GetFiles(_tempDir);
        Assert.Single(files);
        Assert.Equal(_storePath, files[0]);
    }

    [Fact]
    public void Load_ReturnsNullSafely_WhenFileMissingOrCorrupted()
    {
        var store = new DpapiConnectionStore(_storePath);
        Assert.Null(store.Load());

        Directory.CreateDirectory(_tempDir);
        File.WriteAllBytes(_storePath, [1, 2, 3, 4, 5, 6, 7, 8]);
        Assert.Null(store.Load());

        File.WriteAllBytes(_storePath, []);
        Assert.Null(store.Load());
    }

    [Fact]
    public void Forget_DeletesStoredFile_AndLoadReturnsNull()
    {
        var store = new DpapiConnectionStore(_storePath);
        store.Save(SeafileConnectionProfile.Create("https://cloud.example.com", "tok-forget"));
        Assert.True(File.Exists(_storePath));

        store.Forget();

        Assert.False(File.Exists(_storePath));
        Assert.Null(store.Load());

        // Calling Forget again on missing file should not throw.
        store.Forget();
    }
}
