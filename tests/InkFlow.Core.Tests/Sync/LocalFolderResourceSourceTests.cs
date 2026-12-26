using InkFlow.Core.Sync;

namespace InkFlow.Core.Tests.Sync;

public sealed class LocalFolderResourceSourceTests : IDisposable
{
    private readonly string _tempRoot;

    public LocalFolderResourceSourceTests()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            "InkFlowTests",
            "LocalFolderSource",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(_tempRoot, "*", SearchOption.AllDirectories))
                {
                    var info = new DirectoryInfo(dir);
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        info.Delete(recursive: false);
                    }
                }
            }
            catch
            {
                // Best-effort cleanup.
            }

            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task ListAsync_FiltersExtensionsSkipsHiddenAndSortsDeterministically()
    {
        var dirOlder = Path.Combine(_tempRoot, "dir-b");
        var dirNewer = Path.Combine(_tempRoot, "dir-a");
        var hiddenDir = Path.Combine(_tempRoot, ".hidden-dir");
        Directory.CreateDirectory(dirOlder);
        Directory.CreateDirectory(dirNewer);
        Directory.CreateDirectory(hiddenDir);
        File.SetAttributes(hiddenDir, File.GetAttributes(hiddenDir) | FileAttributes.Hidden);

        var t0 = new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);
        Directory.SetLastWriteTimeUtc(dirOlder, t0);
        Directory.SetLastWriteTimeUtc(dirNewer, t0.AddHours(2));

        var fileJpg = Path.Combine(_tempRoot, "photo.JPG");
        var filePng = Path.Combine(_tempRoot, "b-same-time.png");
        var fileBmp = Path.Combine(_tempRoot, "a-same-time.bmp");
        var fileJpeg = Path.Combine(_tempRoot, "older.jpeg");
        var fileTxt = Path.Combine(_tempRoot, "notes.txt");
        var hiddenImg = Path.Combine(_tempRoot, "secret.png");

        await File.WriteAllBytesAsync(fileJpg, [1, 2, 3]);
        await File.WriteAllBytesAsync(filePng, [4, 5]);
        await File.WriteAllBytesAsync(fileBmp, [6, 7]);
        await File.WriteAllBytesAsync(fileJpeg, [8, 9]);
        await File.WriteAllTextAsync(fileTxt, "ignore me");
        await File.WriteAllBytesAsync(hiddenImg, [10, 11]);
        File.SetAttributes(hiddenImg, File.GetAttributes(hiddenImg) | FileAttributes.Hidden);

        File.SetLastWriteTimeUtc(fileJpg, t0.AddMinutes(30));
        File.SetLastWriteTimeUtc(filePng, t0.AddMinutes(10));
        File.SetLastWriteTimeUtc(fileBmp, t0.AddMinutes(10));
        File.SetLastWriteTimeUtc(fileJpeg, t0.AddMinutes(5));

        using var source = new LocalFolderResourceSource(_tempRoot);
        var entries = await source.ListAsync("/");

        Assert.Equal(6, entries.Count);

        // Directories first, sorted by mtime desc
        Assert.Equal("dir-a", entries[0].Name);
        Assert.Equal(CloudResourceKind.Directory, entries[0].Kind);
        Assert.Equal("/dir-a", entries[0].Path);

        Assert.Equal("dir-b", entries[1].Name);
        Assert.Equal(CloudResourceKind.Directory, entries[1].Kind);

        // Files sorted by mtime desc, then ordinal name asc
        Assert.Equal("photo.JPG", entries[2].Name);
        Assert.Equal(CloudResourceKind.File, entries[2].Kind);
        Assert.Equal("/photo.JPG", entries[2].Path);

        Assert.Equal("a-same-time.bmp", entries[3].Name);
        Assert.Equal("b-same-time.png", entries[4].Name);
        Assert.Equal("older.jpeg", entries[5].Name);
    }

    [Fact]
    public async Task ListAsync_SkipsReparsePointSubdirectory_WhenSupported()
    {
        var realTarget = Path.Combine(Path.GetTempPath(), "InkFlowTests", $"Target_{Guid.NewGuid():N}");
        Directory.CreateDirectory(realTarget);
        try
        {
            var junctionPath = Path.Combine(_tempRoot, "junction-dir");
            var created = false;
            try
            {
                Directory.CreateSymbolicLink(junctionPath, realTarget);
                created = true;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                created = false;
            }

            if (!created)
            {
                return;
            }

            var normalFile = Path.Combine(_tempRoot, "normal.png");
            await File.WriteAllBytesAsync(normalFile, [1, 2, 3]);

            using var source = new LocalFolderResourceSource(_tempRoot);
            var entries = await source.ListAsync("/");

            Assert.Single(entries);
            Assert.Equal("normal.png", entries[0].Name);
        }
        finally
        {
            if (Directory.Exists(realTarget))
            {
                Directory.Delete(realTarget, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("sub")]
    [InlineData("/../outside")]
    [InlineData("/sub/../../outside")]
    [InlineData("/sub/./inner")]
    [InlineData("/sub\\inner")]
    public async Task ListAsync_RejectsPathTraversalAndInvalidPaths(string path)
    {
        using var source = new LocalFolderResourceSource(_tempRoot);

        var ex = await Assert.ThrowsAsync<CloudResourceException>(() => source.ListAsync(path));
        Assert.Equal(CloudResourceErrorKind.InvalidName, ex.ErrorKind);
    }

    [Fact]
    public async Task ReadBytesAsync_ReturnsBytesAndMetadata_ForValidImage()
    {
        var subDir = Path.Combine(_tempRoot, "课堂照片");
        Directory.CreateDirectory(subDir);
        var filePath = Path.Combine(subDir, "实验 1+2.png");
        var payload = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A };
        await File.WriteAllBytesAsync(filePath, payload);

        using var source = new LocalFolderResourceSource(_tempRoot);
        var items = await source.ListAsync("/课堂照片/");
        var entry = Assert.Single(items);

        var result = await source.ReadBytesAsync(entry);
        Assert.Equal(payload, result.Bytes);
        Assert.Equal(payload.Length, result.SizeBytes);
        Assert.False(string.IsNullOrWhiteSpace(result.Version));
    }

    [Fact]
    public async Task ReadBytesAsync_RejectsFileExceeding24MiB_WithPayloadTooLarge()
    {
        var largePath = Path.Combine(_tempRoot, "oversize.jpg");
        using (var fs = new FileStream(largePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            fs.SetLength((24L * 1024 * 1024) + 1);
        }

        using var source = new LocalFolderResourceSource(_tempRoot);
        var items = await source.ListAsync("/");
        var entry = Assert.Single(items);

        var ex = await Assert.ThrowsAsync<CloudResourceException>(() => source.ReadBytesAsync(entry));
        Assert.Equal(CloudResourceErrorKind.PayloadTooLarge, ex.ErrorKind);
    }

    [Fact]
    public async Task ReadBytesAsync_RejectsTraversalEntryPath()
    {
        using var source = new LocalFolderResourceSource(_tempRoot);
        var badEntry = new CloudResourceEntry(
            "secret.jpg",
            "/../secret.jpg",
            CloudResourceKind.File,
            DateTimeOffset.UtcNow);

        var ex = await Assert.ThrowsAsync<CloudResourceException>(() => source.ReadBytesAsync(badEntry));
        Assert.Equal(CloudResourceErrorKind.InvalidName, ex.ErrorKind);
    }
}
