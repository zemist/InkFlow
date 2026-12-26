using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using InkFlow.Core.Sync;

namespace InkFlow.Core.Tests.Sync;

public class SeafileApiResourceSourceTests
{
    private const string SecretToken = "secret-repo-token-987654";
    private const string ServerAddress = "https://cloud.example.edu/seafile/";

    [Fact]
    public void ProfileCreate_RequiresHttpsByDefault_UnlessAllowHttpEnabled()
    {
        Assert.Throws<ArgumentException>(() =>
            SeafileConnectionProfile.Create("http://cloud.example.edu", SecretToken));

        var httpProfile = SeafileConnectionProfile.Create("http://cloud.example.edu", SecretToken, allowHttp: true);
        Assert.Equal("http://cloud.example.edu/", httpProfile.ServerUri.AbsoluteUri);

        var httpsProfile = SeafileConnectionProfile.Create("https://cloud.example.edu", SecretToken);
        Assert.Equal("https://cloud.example.edu/", httpsProfile.ServerUri.AbsoluteUri);
    }

    [Fact]
    public async Task ListAsync_EncodesChineseSpaceAndPlus_SortsEntries_FiltersUnsafeAndFallsBackToNumericMtime()
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);
        var handler = new RecordingHttpMessageHandler(_ =>
        {
            const string json = """
                {
                  "dirent_list": [
                    { "type": "file", "name": "notes.pdf", "mtime": 1700000500, "id": "ignored" },
                    { "type": "file", "name": "../evil.jpg", "mtime": 1700000500, "id": "ignored" },
                    { "type": "file", "name": "a/b.jpg", "mtime": 1700000500, "id": "ignored" },
                    { "type": "file", "name": "a\\b.jpg", "mtime": 1700000500, "id": "ignored" },
                    { "type": "file", "name": ".", "mtime": 1700000500, "id": "ignored" },
                    { "type": "file", "name": "..", "mtime": 1700000500, "id": "ignored" },
                    { "type": "file", "name": "", "mtime": 1700000500, "id": "ignored" },
                    { "type": "file", "name": "photo-without-id.png", "mtime": 1700000200, "size": 1234 },
                    { "type": "file", "name": "photo-with-id.jpg", "mtime": 1700000100, "id": "obj-123", "size": 456 },
                    { "type": "dir", "name": "子目录", "mtime": 1700000050, "id": "dir-1" }
                  ]
                }
                """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        });

        using var source = new SeafileApiResourceSource(profile, handler);
        var entries = await source.ListAsync("/课堂 照片+1/");

        var req = Assert.Single(handler.Requests);
        Assert.Equal("Bearer", req.AuthorizationScheme);
        Assert.Equal(SecretToken, req.AuthorizationParameter);
        Assert.Equal(
            "https://cloud.example.edu/seafile/api/v2.1/via-repo-token/dir/?path=%2F%E8%AF%BE%E5%A0%82%20%E7%85%A7%E7%89%87%2B1%2F",
            req.Uri.AbsoluteUri);

        Assert.Equal(3, entries.Count);

        Assert.Equal("子目录", entries[0].Name);
        Assert.Equal(CloudResourceKind.Directory, entries[0].Kind);
        Assert.Equal("/课堂 照片+1/子目录", entries[0].Path);

        Assert.Equal("photo-without-id.png", entries[1].Name);
        Assert.Equal("1700000200", entries[1].Version);
        Assert.Equal(1234L, entries[1].SizeBytes);

        Assert.Equal("photo-with-id.jpg", entries[2].Name);
        Assert.Equal("obj-123", entries[2].Version);
        Assert.Equal(456L, entries[2].SizeBytes);
    }

    [Fact]
    public async Task ReadBytesAsync_TwoHopStripsAuthorizationAndResolvesRelativeLink()
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);
        var expectedBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 };

        var apiHandler = new RecordingHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("\"/seafhttp/files/temp-token-abc/课堂+1.jpg\"", Encoding.UTF8, "application/json")
            });

        var transferHandler = new RecordingHttpMessageHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(expectedBytes)
            };
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            resp.Headers.ETag = new EntityTagHeaderValue("\"etag-1\"");
            return resp;
        });

        using var source = new SeafileApiResourceSource(profile, apiHandler, transferHandler);
        var entry = new CloudResourceEntry(
            "课堂+1.jpg",
            "/课堂 照片/课堂+1.jpg",
            CloudResourceKind.File,
            DateTimeOffset.UtcNow,
            Version: "ver-1");

        var result = await source.ReadBytesAsync(entry);

        Assert.Equal(expectedBytes, result.Bytes);
        Assert.Equal("\"etag-1\"", result.ETag);
        Assert.Equal("ver-1", result.Version);

        var hop1 = Assert.Single(apiHandler.Requests);
        Assert.Equal("Bearer", hop1.AuthorizationScheme);
        Assert.Equal(SecretToken, hop1.AuthorizationParameter);
        Assert.Contains("download-link/?path=%2F%E8%AF%BE%E5%A0%82%20%E7%85%A7%E7%89%87%2F%E8%AF%BE%E5%A0%82%2B1.jpg", hop1.Uri.AbsoluteUri);

        var hop2 = Assert.Single(transferHandler.Requests);
        Assert.Equal("https://cloud.example.edu/seafhttp/files/temp-token-abc/%E8%AF%BE%E5%A0%82+1.jpg", hop2.Uri.AbsoluteUri);
        Assert.Null(hop2.AuthorizationScheme);
        Assert.Null(hop2.AuthorizationParameter);
    }

    [Theory]
    [InlineData("\"https://evil.example.com/seafhttp/files/secret/photo.jpg\"")]
    [InlineData("\"http://cloud.example.edu/seafhttp/files/secret/photo.jpg\"")]
    [InlineData("\"https://cloud.example.edu:8443/seafhttp/files/secret/photo.jpg\"")]
    [InlineData("\"https://user:pass@cloud.example.edu/seafhttp/files/secret/photo.jpg\"")]
    [InlineData("\"//evil.example.com/seafhttp/files/secret/photo.jpg\"")]
    public async Task ReadBytesAsync_RejectsCrossOriginOrUserInfoDownloadLinks_WithoutLeakingUrlOrToken(string linkJson)
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);
        var transferCalled = false;

        var apiHandler = new RecordingHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(linkJson, Encoding.UTF8, "application/json")
            });

        var transferHandler = new RecordingHttpMessageHandler(_ =>
        {
            transferCalled = true;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        using var source = new SeafileApiResourceSource(profile, apiHandler, transferHandler);
        var entry = new CloudResourceEntry("photo.jpg", "/photo.jpg", CloudResourceKind.File, DateTimeOffset.UtcNow);

        var ex = await Assert.ThrowsAsync<CloudResourceException>(() => source.ReadBytesAsync(entry));
        Assert.Equal(CloudResourceErrorKind.CrossOriginRejected, ex.ErrorKind);
        Assert.False(transferCalled);
        Assert.DoesNotContain(SecretToken, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("seafhttp", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(HttpStatusCode.Found, CloudResourceErrorKind.RedirectRejected)]
    [InlineData(HttpStatusCode.Unauthorized, CloudResourceErrorKind.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden, CloudResourceErrorKind.Forbidden)]
    [InlineData(HttpStatusCode.NotFound, CloudResourceErrorKind.NotFound)]
    public async Task Hop1AndHop2_MapRedirectAndAuthAndNotFoundErrors_WithoutLeakingSecrets(
        HttpStatusCode statusCode,
        CloudResourceErrorKind expectedKind)
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);
        const string tempLink = "https://cloud.example.edu/seafhttp/files/one-time-secret-link/a.jpg";

        // Hop 1 failure
        var hop1FailHandler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(statusCode));
        using (var source1 = new SeafileApiResourceSource(profile, hop1FailHandler))
        {
            var ex1 = await Assert.ThrowsAsync<CloudResourceException>(() => source1.ListAsync("/"));
            Assert.Equal(expectedKind, ex1.ErrorKind);
            Assert.Equal((int)statusCode, ex1.StatusCode);
            Assert.DoesNotContain(SecretToken, ex1.Message, StringComparison.Ordinal);
        }

        // Hop 2 failure
        var apiOkHandler = new RecordingHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"\"{tempLink}\"", Encoding.UTF8, "application/json")
            });
        var hop2FailHandler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(statusCode));
        using (var source2 = new SeafileApiResourceSource(profile, apiOkHandler, hop2FailHandler))
        {
            var entry = new CloudResourceEntry("a.jpg", "/a.jpg", CloudResourceKind.File, DateTimeOffset.UtcNow);
            var ex2 = await Assert.ThrowsAsync<CloudResourceException>(() => source2.ReadBytesAsync(entry));
            Assert.Equal(expectedKind, ex2.ErrorKind);
            Assert.Equal((int)statusCode, ex2.StatusCode);
            Assert.DoesNotContain(SecretToken, ex2.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("one-time-secret-link", ex2.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("text/html", "<html><body>Login</body></html>")]
    [InlineData("application/json", "\uFEFF  <!DOCTYPE html><html></html>")]
    public async Task Hop1AndHop2_RejectHtmlResponses_WithUnexpectedHtmlResponse(string mediaType, string body)
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);
        const string tempLink = "https://cloud.example.edu/seafhttp/files/one-time-secret-link/a.jpg";

        // Hop 1 HTML
        var hop1HtmlHandler = new RecordingHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, mediaType)
            });
        using (var source1 = new SeafileApiResourceSource(profile, hop1HtmlHandler))
        {
            var ex1 = await Assert.ThrowsAsync<CloudResourceException>(() => source1.ListAsync("/"));
            Assert.Equal(CloudResourceErrorKind.UnexpectedHtmlResponse, ex1.ErrorKind);
        }

        // Hop 2 HTML
        var apiOkHandler = new RecordingHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"\"{tempLink}\"", Encoding.UTF8, "application/json")
            });
        var hop2HtmlHandler = new RecordingHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, mediaType)
            });
        using (var source2 = new SeafileApiResourceSource(profile, apiOkHandler, hop2HtmlHandler))
        {
            var entry = new CloudResourceEntry("a.jpg", "/a.jpg", CloudResourceKind.File, DateTimeOffset.UtcNow);
            var ex2 = await Assert.ThrowsAsync<CloudResourceException>(() => source2.ReadBytesAsync(entry));
            Assert.Equal(CloudResourceErrorKind.UnexpectedHtmlResponse, ex2.ErrorKind);
            Assert.DoesNotContain("one-time-secret-link", ex2.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Hop1AndHop2_RejectPayloadsExceeding24MiB_BothViaHeaderAndStreaming()
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);
        const int overLimit = (24 * 1024 * 1024) + 1;
        const string tempLink = "https://cloud.example.edu/seafhttp/files/one-time-secret-link/a.jpg";

        // Hop 1 Content-Length > 24 MiB
        var hop1HeaderTooLarge = new RecordingHttpMessageHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(Stream.Null)
            };
            resp.Content.Headers.ContentLength = overLimit;
            return resp;
        });
        using (var source1 = new SeafileApiResourceSource(profile, hop1HeaderTooLarge))
        {
            var ex1 = await Assert.ThrowsAsync<CloudResourceException>(() => source1.ListAsync("/"));
            Assert.Equal(CloudResourceErrorKind.PayloadTooLarge, ex1.ErrorKind);
        }

        // Hop 2 streaming > 24 MiB without Content-Length header
        var apiOkHandler = new RecordingHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"\"{tempLink}\"", Encoding.UTF8, "application/json")
            });
        var hop2StreamTooLarge = new RecordingHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new ZeroStream(overLimit))
            });
        using (var source2 = new SeafileApiResourceSource(profile, apiOkHandler, hop2StreamTooLarge))
        {
            var entry = new CloudResourceEntry("a.jpg", "/a.jpg", CloudResourceKind.File, DateTimeOffset.UtcNow);
            var ex2 = await Assert.ThrowsAsync<CloudResourceException>(() => source2.ReadBytesAsync(entry));
            Assert.Equal(CloudResourceErrorKind.PayloadTooLarge, ex2.ErrorKind);
        }
    }

    [Theory]
    [InlineData("", "/")]
    [InlineData(".", "/.")]
    [InlineData("..", "/..")]
    [InlineData("../bad.jpg", "/../bad.jpg")]
    [InlineData("a/b.jpg", "/a/b.jpg")]
    [InlineData("a\\b.jpg", "/a\\b.jpg")]
    public async Task ReadBytesAsync_RejectsUnsafeEntryNames_BeforeMakingHttpCalls(string unsafeName, string path)
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);
        var handler = new RecordingHttpMessageHandler(_ =>
            throw new InvalidOperationException("HTTP should not be invoked for unsafe names."));

        using var source = new SeafileApiResourceSource(profile, handler);
        var entry = new CloudResourceEntry(unsafeName, path, CloudResourceKind.File, DateTimeOffset.UtcNow);

        var ex = await Assert.ThrowsAsync<CloudResourceException>(() => source.ReadBytesAsync(entry));
        Assert.Equal(CloudResourceErrorKind.InvalidName, ex.ErrorKind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ListAsync_PropagatesCallerCancellationToken()
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);
        using var cts = new CancellationTokenSource();

        var handler = new RecordingHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        using var source = new SeafileApiResourceSource(profile, handler);
        var task = source.ListAsync("/", cts.Token);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public async Task DefaultHandler_DoesNotFollowRedirectsOrStoreCookies()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var requestCount = 0;
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(serverCts.Token);
            requestCount++;
            using var stream = client.GetStream();
            var buf = new byte[2048];
            _ = await stream.ReadAsync(buf);

            var responseText =
                "HTTP/1.1 302 Found\r\n" +
                $"Location: http://127.0.0.1:{port}/redirected\r\n" +
                "Set-Cookie: session=abc; Path=/\r\n" +
                "Content-Length: 0\r\n" +
                "Connection: close\r\n\r\n";
            var responseBytes = Encoding.ASCII.GetBytes(responseText);
            await stream.WriteAsync(responseBytes);
            await stream.FlushAsync();
        });

        var profile = SeafileConnectionProfile.Create($"http://127.0.0.1:{port}/", SecretToken, allowHttp: true);
        using var source = new SeafileApiResourceSource(profile);

        var ex = await Assert.ThrowsAsync<CloudResourceException>(() => source.ListAsync("/"));
        await serverTask;

        Assert.Equal(CloudResourceErrorKind.RedirectRejected, ex.ErrorKind);
        Assert.Equal(302, ex.StatusCode);
        Assert.Equal(1, requestCount);
    }

    private sealed record RecordedRequest(
        HttpMethod Method,
        Uri Uri,
        string? AuthorizationScheme,
        string? AuthorizationParameter);

    private sealed class RecordingHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;
        public List<RecordedRequest> Requests { get; } = [];

        public RecordingHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
            : this((req, _) => Task.FromResult(responder(req)))
        {
        }

        public RecordingHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri!,
                request.Headers.Authorization?.Scheme,
                request.Headers.Authorization?.Parameter));

            return _responder(request, cancellationToken);
        }
    }

    private sealed class ZeroStream : Stream
    {
        private long _remaining;

        public ZeroStream(long length)
        {
            _remaining = length;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_remaining <= 0)
            {
                return 0;
            }

            var toRead = (int)Math.Min(count, _remaining);
            Array.Clear(buffer, offset, toRead);
            _remaining -= toRead;
            return toRead;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
