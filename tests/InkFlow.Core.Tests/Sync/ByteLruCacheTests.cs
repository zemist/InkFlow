using InkFlow.Core.Sync;

namespace InkFlow.Core.Tests.Sync;

public class ByteLruCacheTests
{
    [Fact]
    public void Set_EvictsOldestItem_WhenMaxItems16Exceeded()
    {
        var cache = new ByteLruCache();
        Assert.Equal(16, cache.MaxItems);
        Assert.Equal(48L * 1024 * 1024, cache.MaxTotalBytes);

        for (var i = 0; i < 17; i++)
        {
            cache.Set($"/img{i}.jpg", "v1", [(byte)i]);
        }

        Assert.Equal(16, cache.Count);
        Assert.False(cache.TryGet("/img0.jpg", "v1", out _));
        Assert.True(cache.TryGet("/img1.jpg", "v1", out var item1));
        Assert.Equal(new byte[] { 1 }, item1);
        Assert.True(cache.TryGet("/img16.jpg", "v1", out var item16));
        Assert.Equal(new byte[] { 16 }, item16);
    }

    [Fact]
    public void TryGet_RefreshesLruOrder_BeforeEviction()
    {
        var cache = new ByteLruCache(maxItems: 3, maxTotalBytes: 1024);

        cache.Set("/a.jpg", "v1", [1]);
        cache.Set("/b.jpg", "v1", [2]);
        cache.Set("/c.jpg", "v1", [3]);

        // Promote /a.jpg to MRU so /b.jpg becomes oldest.
        Assert.True(cache.TryGet("/a.jpg", "v1", out _));

        cache.Set("/d.jpg", "v1", [4]);

        Assert.Equal(3, cache.Count);
        Assert.True(cache.TryGet("/a.jpg", "v1", out _));
        Assert.False(cache.TryGet("/b.jpg", "v1", out _));
        Assert.True(cache.TryGet("/c.jpg", "v1", out _));
        Assert.True(cache.TryGet("/d.jpg", "v1", out _));
    }

    [Fact]
    public void Set_EvictsOldestItems_When48MiBTotalBytesExceeded()
    {
        var cache = new ByteLruCache();
        var chunkSize = 20 * 1024 * 1024; // 20 MiB

        var first = new byte[chunkSize];
        first[0] = 1;
        var second = new byte[chunkSize];
        second[0] = 2;
        var third = new byte[chunkSize];
        third[0] = 3;

        cache.Set("/1.jpg", "v1", first);
        cache.Set("/2.jpg", "v1", second);
        Assert.Equal(2, cache.Count);
        Assert.Equal(2L * chunkSize, cache.TotalBytes);

        // Adding 20 MiB would make 60 MiB > 48 MiB, so /1.jpg must be evicted.
        cache.Set("/3.jpg", "v1", third);

        Assert.Equal(2, cache.Count);
        Assert.Equal(2L * chunkSize, cache.TotalBytes);
        Assert.False(cache.TryGet("/1.jpg", "v1", out _));
        Assert.True(cache.TryGet("/2.jpg", "v1", out _));
        Assert.True(cache.TryGet("/3.jpg", "v1", out _));
    }

    [Fact]
    public void Set_AndTryGet_BypassCache_WhenVersionIsMissingOrWhitespace()
    {
        var cache = new ByteLruCache();

        cache.Set("/no-ver.jpg", null, [1, 2, 3]);
        cache.Set("/empty-ver.jpg", string.Empty, [1, 2, 3]);
        cache.Set("/ws-ver.jpg", "   ", [1, 2, 3]);

        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.TotalBytes);
        Assert.False(cache.TryGet("/no-ver.jpg", null, out _));
        Assert.False(cache.TryGet("/empty-ver.jpg", string.Empty, out _));
        Assert.False(cache.TryGet("/ws-ver.jpg", "   ", out _));
    }

    [Fact]
    public void Clear_RemovesAllItemsAndResetsTotalBytes()
    {
        var cache = new ByteLruCache();
        cache.Set("/a.jpg", "v1", [1, 2, 3, 4]);
        cache.Set("/b.jpg", "v2", [5, 6]);

        cache.Clear();

        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.TotalBytes);
        Assert.False(cache.TryGet("/a.jpg", "v1", out _));
        Assert.False(cache.TryGet("/b.jpg", "v2", out _));
    }

    [Fact]
    public void Set_SkipsEntryLargerThanMaxTotalBytes()
    {
        var cache = new ByteLruCache(maxItems: 4, maxTotalBytes: 10);
        cache.Set("/small.jpg", "v1", [1, 2, 3]);
        cache.Set("/huge.jpg", "v1", new byte[11]);

        Assert.Equal(1, cache.Count);
        Assert.Equal(3, cache.TotalBytes);
        Assert.True(cache.TryGet("/small.jpg", "v1", out _));
        Assert.False(cache.TryGet("/huge.jpg", "v1", out _));
    }
}
