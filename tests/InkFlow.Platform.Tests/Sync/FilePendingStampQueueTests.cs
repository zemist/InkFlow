using System.Security.Cryptography;
using System.Text;
using InkFlow.Core.Models;
using InkFlow.Core.Stamps;
using InkFlow.Core.Sync;
using InkFlow.Platform.Sync;

namespace InkFlow.Platform.Tests.Sync;

public sealed class FilePendingStampQueueTests : IDisposable
{
    private readonly string _tempRoot;

    public FilePendingStampQueueTests()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            "InkFlowTests",
            "PendingQueue",
            Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void DirectoryScope_UsesSha256OfServerAbsoluteUri_AndNeverContainsTokenOrRawUri()
    {
        const string secretToken = "super-secret-token-xyz-987";
        var profile = SeafileConnectionProfile.Create("https://cloud.school.example:8443/seafile/", secretToken);
        var queue = new FilePendingStampQueue(profile.ServerUri, _tempRoot);

        var expectedHash = Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(profile.ServerUri.AbsoluteUri)));

        Assert.Equal(expectedHash, queue.ServerScopeId);
        Assert.Equal(Path.Combine(_tempRoot, expectedHash), queue.DirectoryPath);
        Assert.DoesNotContain(secretToken, queue.DirectoryPath, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cloud.school.example", queue.DirectoryPath, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("seafile", queue.DirectoryPath, StringComparison.OrdinalIgnoreCase);

        var otherServerQueue = new FilePendingStampQueue(
            new Uri("https://other.school.example/seafile/"),
            _tempRoot);
        Assert.NotEqual(queue.ServerScopeId, otherServerQueue.ServerScopeId);
    }

    [Fact]
    public void Enqueue_WritesAtomically_OverwritesCleanly_AndLeavesZeroTmpFiles()
    {
        var serverUri = new Uri("https://cloud.example.edu/seafile/");
        var queue = new FilePendingStampQueue(serverUri, _tempRoot);
        var stampId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var fileName = StampFilenameCodec.FormatRemoteFileName(stampId, "三角形");

        var payloadV1 = CreateStampJsonBytes(stampId, "三角形", thickness: 2.0);
        var payloadV2 = CreateStampJsonBytes(stampId, "三角形", thickness: 5.0);

        queue.Enqueue(fileName, payloadV1);
        queue.Enqueue(fileName, payloadV2);

        var allFiles = Directory.GetFiles(queue.DirectoryPath, "*", SearchOption.AllDirectories);
        var singleFile = Assert.Single(allFiles);
        Assert.Equal(Path.Combine(queue.DirectoryPath, fileName), singleFile);
        Assert.DoesNotContain(allFiles, f => f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(payloadV2, File.ReadAllBytes(singleFile));

        var entries = queue.ListAll();
        var entry = Assert.Single(entries);
        Assert.Equal(fileName, entry.FileName);
        Assert.Equal(stampId, entry.StampId);
        Assert.Equal("三角形", entry.Title);
        Assert.Equal(payloadV2, entry.JsonBytes);
    }

    [Theory]
    [InlineData("not-a-guid~Title.stamp.json")]
    [InlineData("11111111222233334444555555555555~bad~title.stamp.json")]
    [InlineData("11111111222233334444555555555555~CON.stamp.json")]
    [InlineData("../11111111222233334444555555555555~Escape.stamp.json")]
    [InlineData("11111111222233334444555555555555~Valid.json")]
    [InlineData("")]
    public void Enqueue_RejectsInvalidFilenames_AndCreatesNoFiles(string invalidFileName)
    {
        var queue = new FilePendingStampQueue(new Uri("https://cloud.example.edu/"), _tempRoot);
        var bytes = CreateStampJsonBytes(Guid.NewGuid(), "Valid");

        var ex = Assert.Throws<CloudResourceException>(() => queue.Enqueue(invalidFileName, bytes));
        Assert.Equal(CloudResourceErrorKind.InvalidName, ex.ErrorKind);
        Assert.False(Directory.Exists(queue.DirectoryPath));
    }

    [Fact]
    public void ListAll_IgnoresOrphanedTmpArtifactsHiddenFilesInvalidNamesAndCorruptJson()
    {
        var queue = new FilePendingStampQueue(new Uri("https://cloud.example.edu/"), _tempRoot);
        Directory.CreateDirectory(queue.DirectoryPath);

        var validId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var validFileName = StampFilenameCodec.FormatRemoteFileName(validId, "有效图案");
        var validBytes = CreateStampJsonBytes(validId, "有效图案");
        queue.Enqueue(validFileName, validBytes);

        // Orphaned crash temp files (both .*.tmp and .*.stamp.json.tmp / dot-prefixed stamp.json)
        File.WriteAllBytes(
            Path.Combine(queue.DirectoryPath, $".{validFileName}.{Guid.NewGuid():N}.tmp"),
            validBytes);
        File.WriteAllBytes(
            Path.Combine(queue.DirectoryPath, $".{validFileName}"),
            validBytes);

        // Unparseable filename with .stamp.json suffix
        File.WriteAllBytes(
            Path.Combine(queue.DirectoryPath, "bad-filename.stamp.json"),
            validBytes);

        // Valid filename but corrupt JSON content
        var corruptId = Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
        var corruptFileName = StampFilenameCodec.FormatRemoteFileName(corruptId, "损坏图案");
        File.WriteAllText(Path.Combine(queue.DirectoryPath, corruptFileName), "{not valid json");

        // Valid filename & JSON but hidden attribute set
        var hiddenId = Guid.Parse("cccccccc-dddd-eeee-ffff-111111111111");
        var hiddenFileName = StampFilenameCodec.FormatRemoteFileName(hiddenId, "隐藏图案");
        var hiddenPath = Path.Combine(queue.DirectoryPath, hiddenFileName);
        File.WriteAllBytes(hiddenPath, CreateStampJsonBytes(hiddenId, "隐藏图案"));
        File.SetAttributes(hiddenPath, FileAttributes.Hidden);

        var entries = queue.ListAll();
        var item = Assert.Single(entries);
        Assert.Equal(validFileName, item.FileName);
        Assert.Equal(validId, item.StampId);
        Assert.Equal("有效图案", item.Title);
        Assert.Equal(validBytes, item.JsonBytes);
    }

    [Fact]
    public void TryRemoveIfBytesMatch_RemovesOnlyOnExactByteMatch_AndKeepsOnOneByteDifference()
    {
        var queue = new FilePendingStampQueue(new Uri("https://cloud.example.edu/"), _tempRoot);
        var stampId = Guid.Parse("22222222-3333-4444-5555-666666666666");
        var fileName = StampFilenameCodec.FormatRemoteFileName(stampId, "波形");
        var bytes = CreateStampJsonBytes(stampId, "波形");

        queue.Enqueue(fileName, bytes);

        var oneByteDifferent = (byte[])bytes.Clone();
        oneByteDifferent[^1] ^= 0x01;

        Assert.False(queue.TryRemoveIfBytesMatch(fileName, oneByteDifferent));
        Assert.Single(queue.ListAll());

        Assert.False(queue.TryRemoveIfBytesMatch("invalid-name.stamp.json", bytes));
        Assert.False(queue.TryRemoveIfBytesMatch(
            StampFilenameCodec.FormatRemoteFileName(Guid.NewGuid(), "不存在"),
            bytes));

        Assert.True(queue.TryRemoveIfBytesMatch(fileName, bytes));
        Assert.Empty(queue.ListAll());
        Assert.False(File.Exists(Path.Combine(queue.DirectoryPath, fileName)));
    }

    [Fact]
    public void Remove_DeletesExistingPendingFileCleanly_AndReturnsFalseWhenAbsentOrInvalid()
    {
        var queue = new FilePendingStampQueue(new Uri("https://cloud.example.edu/"), _tempRoot);
        var stampId = Guid.Parse("33333333-4444-5555-6666-777777777777");
        var fileName = StampFilenameCodec.FormatRemoteFileName(stampId, "坐标轴");
        var bytes = CreateStampJsonBytes(stampId, "坐标轴");

        Assert.False(queue.Remove(fileName));
        Assert.False(queue.Remove("invalid-name.stamp.json"));

        queue.Enqueue(fileName, bytes);
        Assert.Single(queue.ListAll());

        Assert.True(queue.Remove(fileName));
        Assert.Empty(queue.ListAll());
        Assert.False(queue.Remove(fileName));
    }

    private static byte[] CreateStampJsonBytes(Guid id, string title, double thickness = 2.5)
    {
        var stroke = new StrokeData(
            Guid.NewGuid(),
            [
                new StrokePoint(-10, -10, 0.5f),
                new StrokePoint(10, 10, 0.5f)
            ],
            new DrawingStyle(new ColorRgba(20, 40, 200), thickness));

        var stamp = new CustomStamp(
            id,
            title,
            20,
            20,
            [stroke],
            new DateTimeOffset(2026, 12, 26, 1, 0, 0, TimeSpan.Zero));

        return CustomStampJsonCodec.SerializeToUtf8Bytes(stamp);
    }
}
