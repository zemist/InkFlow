using System.Net;
using System.Text;
using InkFlow.Core.Updates;

namespace InkFlow.Core.Tests.Updates;

public sealed class GitHubReleaseUpdateClientTests
{
    [Theory]
    [InlineData("v1.2.0", true, "1.2.0")]
    [InlineData("V2.3.4", true, "2.3.4")]
    [InlineData("1.0.0.1", true, "1.0.0.1")]
    [InlineData("v1.2.0-beta.1", false, "")]
    [InlineData("not-a-version", false, "")]
    [InlineData("", false, "")]
    public void TryParseTagVersion_ParsesStableTagsAndRejectsPrereleaseOrInvalid(string raw, bool expectedOk, string expectedFormatted)
    {
        bool ok = GitHubReleaseUpdateClient.TryParseTagVersion(raw, out var version);
        Assert.Equal(expectedOk, ok);
        if (expectedOk)
        {
            Assert.Equal(expectedFormatted, GitHubReleaseUpdateClient.FormatVersion(version));
        }
    }

    [Fact]
    public void NormalizeVersion_TreatsThreePartAndFourPartZeroRevisionAsEqual()
    {
        var v3 = GitHubReleaseUpdateClient.NormalizeVersion(new Version(1, 1, 0));
        var v4 = GitHubReleaseUpdateClient.NormalizeVersion(new Version(1, 1, 0, 0));
        Assert.Equal(v3, v4);
    }

    [Fact]
    public async Task CheckLatestReleaseAsync_ReturnsUpdateAvailable_WhenNewerStableReleaseHasPortableExe()
    {
        const string payload = """
        {
          "tag_name": "v1.2.0",
          "name": "InkFlow v1.2.0",
          "body": "新增手动检查更新功能",
          "html_url": "https://github.com/zemist/InkFlow/releases/tag/v1.2.0",
          "draft": false,
          "prerelease": false,
          "published_at": "2026-12-30T12:00:00Z",
          "assets": [
            {
              "name": "InkFlow-v1.2.0-win-x64-portable.zip",
              "size": 70000000,
              "browser_download_url": "https://github.com/zemist/InkFlow/releases/download/v1.2.0/InkFlow-v1.2.0-win-x64-portable.zip"
            },
            {
              "name": "InkFlow-v1.2.0-win-x64.exe",
              "size": 72000000,
              "browser_download_url": "https://github.com/zemist/InkFlow/releases/download/v1.2.0/InkFlow-v1.2.0-win-x64.exe"
            }
          ]
        }
        """;

        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            Assert.Equal("https://api.github.com/repos/zemist/InkFlow/releases/latest", req.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            });
        });

        using var client = new GitHubReleaseUpdateClient(handler: handler);
        var result = await client.CheckLatestReleaseAsync(new Version(1, 1, 0));

        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.NotNull(result.Release);
        Assert.Equal("v1.2.0", result.Release!.TagName);
        Assert.Equal("InkFlow-v1.2.0-win-x64.exe", result.Release.AssetName);
        Assert.Equal(72000000, result.Release.AssetSizeBytes);
        Assert.Equal("新增手动检查更新功能", result.Release.ReleaseNotes);
    }

    [Fact]
    public async Task CheckLatestReleaseAsync_ReturnsUpToDate_WhenSameOrOlderVersion()
    {
        const string payload = """
        {
          "tag_name": "v1.1.0",
          "name": "InkFlow v1.1.0",
          "html_url": "https://github.com/zemist/InkFlow/releases/tag/v1.1.0",
          "draft": false,
          "prerelease": false,
          "assets": [
            {
              "name": "InkFlow-win-x64.exe",
              "size": 72000000,
              "browser_download_url": "https://github.com/zemist/InkFlow/releases/download/v1.1.0/InkFlow-win-x64.exe"
            }
          ]
        }
        """;

        using var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            }));

        using var client = new GitHubReleaseUpdateClient(handler: handler);
        var result = await client.CheckLatestReleaseAsync(new Version(1, 1, 0, 0));

        Assert.Equal(UpdateCheckStatus.UpToDate, result.Status);
        Assert.Null(result.Release);
    }

    [Fact]
    public async Task CheckLatestReleaseAsync_RejectsUntrustedDownloadHost()
    {
        const string payload = """
        {
          "tag_name": "v2.0.0",
          "html_url": "https://github.com/zemist/InkFlow/releases/tag/v2.0.0",
          "assets": [
            {
              "name": "InkFlow-win-x64.exe",
              "size": 72000000,
              "browser_download_url": "https://evil.example.com/InkFlow-win-x64.exe"
            }
          ]
        }
        """;

        using var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            }));

        using var client = new GitHubReleaseUpdateClient(handler: handler);
        var result = await client.CheckLatestReleaseAsync(new Version(1, 1, 0));

        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.Null(result.Release);
    }

    [Fact]
    public async Task DownloadAssetAsync_FollowsAllowedGitHubRedirectValidatesPeHeaderAndWritesAtomically()
    {
        byte[] fakePe = new byte[4096];
        fakePe[0] = (byte)'M';
        fakePe[1] = (byte)'Z';
        fakePe[^1] = 0x42;

        using var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.RequestUri!.Host == "github.com")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://objects.githubusercontent.com/release/InkFlow-win-x64.exe");
                return Task.FromResult(redirect);
            }

            Assert.Equal("objects.githubusercontent.com", req.RequestUri.Host);
            var ok = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(fakePe)
            };
            ok.Content.Headers.ContentLength = fakePe.Length;
            return Task.FromResult(ok);
        });

        string tempDir = Path.Combine(Path.GetTempPath(), $"inkflow-upd-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string dest = Path.Combine(tempDir, "InkFlow-1.2.0.exe");
            using var client = new GitHubReleaseUpdateClient(handler: handler, minExecutableBytes: 1024);

            double lastProgress = 0;
            var progress = new SyncProgress(p => lastProgress = p);

            await client.DownloadAssetAsync(
                new Uri("https://github.com/zemist/InkFlow/releases/download/v1.2.0/InkFlow-win-x64.exe"),
                dest,
                progress);

            Assert.True(File.Exists(dest));
            Assert.False(File.Exists(dest + ".part"));
            Assert.Equal(fakePe, await File.ReadAllBytesAsync(dest));
            Assert.Equal(100.0, lastProgress);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadAssetAsync_RejectsHtmlErrorPayloadAndUntrustedRedirect()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"inkflow-upd-bad-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string dest = Path.Combine(tempDir, "InkFlow-1.2.0.exe");

            // Case 1: HTML response instead of MZ executable
            using (var htmlHandler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<html><body>Error</body></html>", Encoding.UTF8, "text/html")
                })))
            using (var client = new GitHubReleaseUpdateClient(handler: htmlHandler, minExecutableBytes: 10))
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    client.DownloadAssetAsync(
                        new Uri("https://github.com/zemist/InkFlow/releases/download/v1.2.0/InkFlow-win-x64.exe"),
                        dest));
                Assert.False(File.Exists(dest));
                Assert.False(File.Exists(dest + ".part"));
            }

            // Case 2: Redirect to non-GitHub host
            using (var redirectHandler = new StubHttpMessageHandler((_, _) =>
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://malicious.example.com/fake.exe");
                return Task.FromResult(redirect);
            }))
            using (var client = new GitHubReleaseUpdateClient(handler: redirectHandler, minExecutableBytes: 10))
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    client.DownloadAssetAsync(
                        new Uri("https://github.com/zemist/InkFlow/releases/download/v1.2.0/InkFlow-win-x64.exe"),
                        dest));
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }

    private sealed class SyncProgress(Action<double> onReport) : IProgress<double>
    {
        public void Report(double value) => onReport(value);
    }
}
