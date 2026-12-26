using System.Net;
using System.Net.Http.Headers;
using System.Text;
using InkFlow.Core.Stamps;
using InkFlow.Core.Sync;

namespace InkFlow.Core.Tests.Sync;

public class SeafileApiGalleryTests
{
    private const string SecretToken = "secret-gallery-token-424242";
    private const string ServerAddress = "https://cloud.example.edu/seafile/";
    private const string HttpServerAddress = "http://cloud.example.edu/seafile/";

    [Fact]
    public async Task ListGalleryFilesAsync_QueriesGalleryV1OnlyAndFiltersOutDirectoriesAndNonStampFiles()
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);
        var id1 = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var id2 = Guid.Parse("11111111-2222-3333-4444-555555555555");

        var handler = new RecordingHttpMessageHandler(_ =>
        {
            var json = $$"""
                {
                  "dirent_list": [
                    { "type": "dir", "name": "NestedDir", "mtime": 1700000100, "id": "dir-1" },
                    { "type": "file", "name": "legacy.isf", "mtime": 1700000100, "id": "isf-1", "size": 200 },
                    { "type": "file", "name": "preview.png", "mtime": 1700000100, "id": "png-1", "size": 300 },
                    { "type": "file", "name": "notes.json", "mtime": 1700000100, "id": "json-1", "size": 100 },
                    { "type": "file", "name": "../escape.stamp.json", "mtime": 1700000100, "id": "bad-1", "size": 100 },
                    { "type": "file", "name": "{{id1:N}}~电路符号.stamp.json", "mtime": 1700000200, "id": "ver-1", "size": 512 },
                    { "type": "file", "name": "{{id2:N}}~~波形图.stamp.json", "mtime": 1700000300, "size": 768 }
                  ]
                }
                """;
            return JsonResponse(HttpStatusCode.OK, json);
        });

        using var source = new SeafileApiResourceSource(profile, handler);
        var entries = await source.ListGalleryFilesAsync();

        var req = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, req.Method);
        Assert.Equal("Bearer", req.AuthorizationScheme);
        Assert.Equal(SecretToken, req.AuthorizationParameter);
        Assert.Equal(
            "https://cloud.example.edu/seafile/api/v2.1/via-repo-token/dir/?path=%2FInkFlow%2FGallery%2Fv1%2F",
            req.Uri.AbsoluteUri);
        Assert.DoesNotContain("InkCanvas", req.Uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("InkGallery", req.Uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(2, entries.Count);
        Assert.All(entries, e =>
        {
            Assert.Equal(CloudResourceKind.File, e.Kind);
            Assert.StartsWith("/InkFlow/Gallery/v1/", e.Path, StringComparison.Ordinal);
            Assert.EndsWith(".stamp.json", e.Name, StringComparison.OrdinalIgnoreCase);
        });

        Assert.Equal($"{id2:N}~~波形图.stamp.json", entries[0].Name);
        Assert.Equal("1700000300", entries[0].Version);
        Assert.Equal(768L, entries[0].SizeBytes);

        Assert.Equal($"{id1:N}~电路符号.stamp.json", entries[1].Name);
        Assert.Equal("ver-1", entries[1].Version);
        Assert.Equal(512L, entries[1].SizeBytes);
    }

    [Fact]
    public async Task EnsureDirectoryAsync_DoesNotCallMkdir_WhenGalleryV1Exists()
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);
        var stampName = $"{Guid.NewGuid():N}~Existing.stamp.json";

        var handler = new RecordingHttpMessageHandler(_ =>
            JsonResponse(HttpStatusCode.OK, $$"""
                {
                  "dirent_list": [
                    { "type": "file", "name": "{{stampName}}", "mtime": 1700000100, "id": "v1", "size": 120 }
                  ]
                }
                """));

        using var source = new SeafileApiResourceSource(profile, handler);
        var entries = await source.EnsureDirectoryAsync();

        var req = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, req.Method);
        Assert.DoesNotContain(handler.Requests, r => r.Method == HttpMethod.Post);
        Assert.Single(entries);
        Assert.Equal(stampName, entries[0].Name);
    }

    [Fact]
    public async Task EnsureDirectoryAsync_WalksFromRootAndCreatesStepByStep_OnlyOn404NotFound()
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);
        var createdPaths = new HashSet<string>(StringComparer.Ordinal);
        var stampName = $"{Guid.NewGuid():N}~CreatedAfterMkdir.stamp.json";

        var handler = new RecordingHttpMessageHandler(async (req, ct) =>
        {
            var uri = req.RequestUri!;
            var path = ExtractQueryPath(uri);

            if (req.Method == HttpMethod.Get && uri.AbsolutePath.EndsWith("/dir/", StringComparison.Ordinal))
            {
                return path switch
                {
                    "/" => JsonResponse(HttpStatusCode.OK, createdPaths.Contains("/InkFlow")
                        ? """{"dirent_list":[{"type":"dir","name":"InkFlow","mtime":1700000000}]}"""
                        : """{"dirent_list":[]}"""),
                    "/InkFlow/" => createdPaths.Contains("/InkFlow")
                        ? JsonResponse(HttpStatusCode.OK, createdPaths.Contains("/InkFlow/Gallery")
                            ? """{"dirent_list":[{"type":"dir","name":"Gallery","mtime":1700000000}]}"""
                            : """{"dirent_list":[]}""")
                        : new HttpResponseMessage(HttpStatusCode.NotFound),
                    "/InkFlow/Gallery/" => createdPaths.Contains("/InkFlow/Gallery")
                        ? JsonResponse(HttpStatusCode.OK, createdPaths.Contains("/InkFlow/Gallery/v1")
                            ? """{"dirent_list":[{"type":"dir","name":"v1","mtime":1700000000}]}"""
                            : """{"dirent_list":[]}""")
                        : new HttpResponseMessage(HttpStatusCode.NotFound),
                    "/InkFlow/Gallery/v1/" => createdPaths.Contains("/InkFlow/Gallery/v1")
                        ? JsonResponse(HttpStatusCode.OK, $$"""{"dirent_list":[{"type":"file","name":"{{stampName}}","mtime":1700000100,"id":"v1","size":42}]}""")
                        : new HttpResponseMessage(HttpStatusCode.NotFound),
                    _ => new HttpResponseMessage(HttpStatusCode.NotFound)
                };
            }

            if (req.Method == HttpMethod.Post && uri.AbsolutePath.EndsWith("/dir/", StringComparison.Ordinal))
            {
                var bodyText = await req.Content!.ReadAsStringAsync(ct);
                Assert.Equal("operation=mkdir", bodyText);
                createdPaths.Add(path!);
                return JsonResponse(HttpStatusCode.OK, "\"success\"");
            }

            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        });

        using var source = new SeafileApiResourceSource(profile, handler);
        var entries = await source.EnsureDirectoryAsync();

        var entry = Assert.Single(entries);
        Assert.Equal(stampName, entry.Name);

        var sequence = handler.Requests.Select(r => $"{r.Method} {ExtractQueryPath(r.Uri)} {r.BodyText}".Trim()).ToList();
        Assert.Equal(
            [
                "GET /InkFlow/Gallery/v1/",
                "GET /",
                "POST /InkFlow operation=mkdir",
                "GET /InkFlow/",
                "POST /InkFlow/Gallery operation=mkdir",
                "GET /InkFlow/Gallery/",
                "POST /InkFlow/Gallery/v1 operation=mkdir",
                "GET /InkFlow/Gallery/v1/"
            ],
            sequence);
    }

    [Fact]
    public async Task EnsureDirectoryAsync_SkipsExistingParentDirs_WhenCreatingMissingChildrenOn404()
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);
        var createdPaths = new HashSet<string>(StringComparer.Ordinal) { "/InkFlow" };

        var handler = new RecordingHttpMessageHandler(async (req, ct) =>
        {
            var uri = req.RequestUri!;
            var path = ExtractQueryPath(uri);

            if (req.Method == HttpMethod.Get && uri.AbsolutePath.EndsWith("/dir/", StringComparison.Ordinal))
            {
                return path switch
                {
                    "/" => JsonResponse(HttpStatusCode.OK, """{"dirent_list":[{"type":"dir","name":"InkFlow","mtime":1700000000}]}"""),
                    "/InkFlow/" => JsonResponse(HttpStatusCode.OK, createdPaths.Contains("/InkFlow/Gallery")
                        ? """{"dirent_list":[{"type":"dir","name":"Gallery","mtime":1700000000}]}"""
                        : """{"dirent_list":[]}"""),
                    "/InkFlow/Gallery/" => JsonResponse(HttpStatusCode.OK, createdPaths.Contains("/InkFlow/Gallery/v1")
                        ? """{"dirent_list":[{"type":"dir","name":"v1","mtime":1700000000}]}"""
                        : """{"dirent_list":[]}"""),
                    "/InkFlow/Gallery/v1/" => createdPaths.Contains("/InkFlow/Gallery/v1")
                        ? JsonResponse(HttpStatusCode.OK, """{"dirent_list":[]}""")
                        : new HttpResponseMessage(HttpStatusCode.NotFound),
                    _ => new HttpResponseMessage(HttpStatusCode.NotFound)
                };
            }

            if (req.Method == HttpMethod.Post && uri.AbsolutePath.EndsWith("/dir/", StringComparison.Ordinal))
            {
                var bodyText = await req.Content!.ReadAsStringAsync(ct);
                Assert.Equal("operation=mkdir", bodyText);
                createdPaths.Add(path!);
                return JsonResponse(HttpStatusCode.OK, "\"success\"");
            }

            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        });

        using var source = new SeafileApiResourceSource(profile, handler);
        var entries = await source.EnsureDirectoryAsync();

        Assert.Empty(entries);
        var sequence = handler.Requests.Select(r => $"{r.Method} {ExtractQueryPath(r.Uri)} {r.BodyText}".Trim()).ToList();
        Assert.Equal(
            [
                "GET /InkFlow/Gallery/v1/",
                "GET /",
                "GET /InkFlow/",
                "POST /InkFlow/Gallery operation=mkdir",
                "GET /InkFlow/Gallery/",
                "POST /InkFlow/Gallery/v1 operation=mkdir",
                "GET /InkFlow/Gallery/v1/"
            ],
            sequence);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, CloudResourceErrorKind.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden, CloudResourceErrorKind.Forbidden)]
    public async Task EnsureDirectoryAsync_NeverCallsMkdir_OnAuthErrors(
        HttpStatusCode statusCode,
        CloudResourceErrorKind expectedKind)
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);
        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(statusCode));

        using var source = new SeafileApiResourceSource(profile, handler);
        var ex = await Assert.ThrowsAsync<CloudResourceException>(() => source.EnsureDirectoryAsync());

        Assert.Equal(expectedKind, ex.ErrorKind);
        Assert.Single(handler.Requests);
        Assert.DoesNotContain(handler.Requests, r => r.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task EnsureDirectoryAsync_NeverCallsMkdir_OnHtmlResponseOrTimeout()
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);

        var htmlHandler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<!DOCTYPE html><html><body>SSO</body></html>", Encoding.UTF8, "text/html")
        });
        using (var htmlSource = new SeafileApiResourceSource(profile, htmlHandler))
        {
            var ex = await Assert.ThrowsAsync<CloudResourceException>(() => htmlSource.EnsureDirectoryAsync());
            Assert.Equal(CloudResourceErrorKind.UnexpectedHtmlResponse, ex.ErrorKind);
            Assert.Single(htmlHandler.Requests);
            Assert.DoesNotContain(htmlHandler.Requests, r => r.Method == HttpMethod.Post);
        }

        var timeoutHandler = new RecordingHttpMessageHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(new TaskCanceledException("Simulated HTTP timeout")));
        using (var timeoutSource = new SeafileApiResourceSource(profile, timeoutHandler))
        {
            var ex = await Assert.ThrowsAsync<CloudResourceException>(() => timeoutSource.EnsureDirectoryAsync());
            Assert.Equal(CloudResourceErrorKind.NetworkOrTimeout, ex.ErrorKind);
            Assert.Single(timeoutHandler.Requests);
            Assert.DoesNotContain(timeoutHandler.Requests, r => r.Method == HttpMethod.Post);
        }
    }

    [Fact]
    public async Task WriteOperations_EnforceStrictHttps_BeforeAnyHttpCall()
    {
        var httpProfile = SeafileConnectionProfile.Create(HttpServerAddress, SecretToken, allowHttp: true);
        var handler = new RecordingHttpMessageHandler(_ =>
            throw new InvalidOperationException("HTTP write should be blocked before sending."));

        using var source = new SeafileApiResourceSource(httpProfile, handler);
        var fileName = StampFilenameCodec.FormatRemoteFileName(Guid.NewGuid(), "Test");
        var filePath = $"{StampFilenameCodec.GalleryDirectoryPath}{fileName}";

        var ensureEx = await Assert.ThrowsAsync<CloudResourceException>(() => source.EnsureDirectoryAsync());
        Assert.Equal(CloudResourceErrorKind.InvalidConfiguration, ensureEx.ErrorKind);

        var uploadEx = await Assert.ThrowsAsync<CloudResourceException>(() =>
            source.UploadFileAsync(fileName, [1, 2, 3]));
        Assert.Equal(CloudResourceErrorKind.InvalidConfiguration, uploadEx.ErrorKind);

        var renameEx = await Assert.ThrowsAsync<CloudResourceException>(() =>
            source.RenameFileAsync(filePath, fileName));
        Assert.Equal(CloudResourceErrorKind.InvalidConfiguration, renameEx.ErrorKind);

        var deleteEx = await Assert.ThrowsAsync<CloudResourceException>(() =>
            source.DeleteFileAsync(filePath));
        Assert.Equal(CloudResourceErrorKind.InvalidConfiguration, deleteEx.ErrorKind);

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task UploadFileAsync_RejectsInvalidFileNameAndEmptyPayload_BeforeAnyHttpCall()
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);
        var handler = new RecordingHttpMessageHandler(_ =>
            throw new InvalidOperationException("HTTP should not be invoked for invalid upload inputs."));

        using var source = new SeafileApiResourceSource(profile, handler);

        var badNameEx = await Assert.ThrowsAsync<CloudResourceException>(() =>
            source.UploadFileAsync("not-a-guid~Title.stamp.json", [1, 2, 3]));
        Assert.Equal(CloudResourceErrorKind.InvalidName, badNameEx.ErrorKind);

        var validName = StampFilenameCodec.FormatRemoteFileName(Guid.NewGuid(), "Valid");
        var emptyEx = await Assert.ThrowsAsync<CloudResourceException>(() =>
            source.UploadFileAsync(validName, []));
        Assert.Equal(CloudResourceErrorKind.InvalidConfiguration, emptyEx.ErrorKind);

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task UploadFileAsync_TwoHopMultipart_SendsBearerOnHop1OnlyAndExactFormFieldsOnHop2()
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);
        var fileName = StampFilenameCodec.FormatRemoteFileName(Guid.NewGuid(), "电路图");
        var payload = Encoding.UTF8.GetBytes("{\"schemaVersion\":1}");

        string? capturedParentDir = null;
        string? capturedReplace = null;
        string? capturedFileName = null;
        string? capturedFileContentType = null;
        byte[]? capturedFileBytes = null;

        var apiHandler = new RecordingHttpMessageHandler(_ =>
            JsonResponse(HttpStatusCode.OK, "\"/seafhttp/upload-aj/one-time-upload-secret\""));

        var transferHandler = new RecordingHttpMessageHandler(async (req, ct) =>
        {
            var multipart = Assert.IsType<MultipartFormDataContent>(req.Content);
            foreach (var part in multipart)
            {
                var dispositionName = part.Headers.ContentDisposition?.Name?.Trim('"');
                if (dispositionName == "parent_dir")
                {
                    capturedParentDir = await part.ReadAsStringAsync(ct);
                }
                else if (dispositionName == "replace")
                {
                    capturedReplace = await part.ReadAsStringAsync(ct);
                }
                else if (dispositionName == "file")
                {
                    capturedFileName = part.Headers.ContentDisposition?.FileName?.Trim('"')
                        ?? part.Headers.ContentDisposition?.FileNameStar;
                    capturedFileContentType = part.Headers.ContentType?.MediaType;
                    capturedFileBytes = await part.ReadAsByteArrayAsync(ct);
                }
            }

            return JsonResponse(HttpStatusCode.OK, "[{\"name\":\"ok\"}]");
        });

        using var source = new SeafileApiResourceSource(profile, apiHandler, transferHandler);
        await source.UploadFileAsync(fileName, payload);

        var hop1 = Assert.Single(apiHandler.Requests);
        Assert.Equal(HttpMethod.Get, hop1.Method);
        Assert.Equal("Bearer", hop1.AuthorizationScheme);
        Assert.Equal(SecretToken, hop1.AuthorizationParameter);
        Assert.Equal(
            "https://cloud.example.edu/seafile/api/v2.1/via-repo-token/upload-link/?path=%2FInkFlow%2FGallery%2Fv1%2F",
            hop1.Uri.AbsoluteUri);

        var hop2 = Assert.Single(transferHandler.Requests);
        Assert.Equal(HttpMethod.Post, hop2.Method);
        Assert.Equal("https://cloud.example.edu/seafhttp/upload-aj/one-time-upload-secret", hop2.Uri.AbsoluteUri);
        Assert.Null(hop2.AuthorizationScheme);
        Assert.Null(hop2.AuthorizationParameter);

        Assert.Equal("/InkFlow/Gallery/v1/", capturedParentDir);
        Assert.Equal("0", capturedReplace);
        Assert.Equal(fileName, capturedFileName);
        Assert.Equal("application/octet-stream", capturedFileContentType);
        Assert.Equal(payload, capturedFileBytes);
    }

    [Theory]
    [InlineData("\"https://evil.example.com/seafhttp/upload-aj/secret-upload\"")]
    [InlineData("\"http://cloud.example.edu/seafhttp/upload-aj/secret-upload\"")]
    [InlineData("\"https://cloud.example.edu:8443/seafhttp/upload-aj/secret-upload\"")]
    [InlineData("\"https://user:pass@cloud.example.edu/seafhttp/upload-aj/secret-upload\"")]
    [InlineData("\"//evil.example.com/seafhttp/upload-aj/secret-upload\"")]
    public async Task UploadFileAsync_RejectsCrossOriginDowngradeOrUserInfoLinks_WithoutCallingHop2OrLeakingSecrets(
        string uploadLinkJson)
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);
        var transferCalled = false;

        var apiHandler = new RecordingHttpMessageHandler(_ => JsonResponse(HttpStatusCode.OK, uploadLinkJson));
        var transferHandler = new RecordingHttpMessageHandler(_ =>
        {
            transferCalled = true;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        using var source = new SeafileApiResourceSource(profile, apiHandler, transferHandler);
        var fileName = StampFilenameCodec.FormatRemoteFileName(Guid.NewGuid(), "SafeTitle");

        var ex = await Assert.ThrowsAsync<CloudResourceException>(() =>
            source.UploadFileAsync(fileName, [1, 2, 3]));

        Assert.Equal(CloudResourceErrorKind.CrossOriginRejected, ex.ErrorKind);
        Assert.False(transferCalled);
        Assert.DoesNotContain(SecretToken, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-upload", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.Found, CloudResourceErrorKind.RedirectRejected, "application/json", "")]
    [InlineData(HttpStatusCode.Unauthorized, CloudResourceErrorKind.Unauthorized, "application/json", "")]
    [InlineData(HttpStatusCode.Forbidden, CloudResourceErrorKind.Forbidden, "application/json", "")]
    [InlineData(HttpStatusCode.OK, CloudResourceErrorKind.UnexpectedHtmlResponse, "text/html", "<html><body>Gate</body></html>")]
    public async Task UploadFileAsync_Hop2Failures_MapTypedErrorAndNeverLeakTokenOrTransferUrl(
        HttpStatusCode statusCode,
        CloudResourceErrorKind expectedKind,
        string mediaType,
        string body)
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);
        const string transferUrl = "https://cloud.example.edu/seafhttp/upload-aj/sensitive-upload-token-xyz";

        var apiHandler = new RecordingHttpMessageHandler(_ =>
            JsonResponse(HttpStatusCode.OK, $"\"{transferUrl}\""));
        var transferHandler = new RecordingHttpMessageHandler(_ =>
            new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(body, Encoding.UTF8, mediaType)
            });

        using var source = new SeafileApiResourceSource(profile, apiHandler, transferHandler);
        var fileName = StampFilenameCodec.FormatRemoteFileName(Guid.NewGuid(), "Sample");

        var ex = await Assert.ThrowsAsync<CloudResourceException>(() =>
            source.UploadFileAsync(fileName, [1, 2, 3]));

        Assert.Equal(expectedKind, ex.ErrorKind);
        Assert.DoesNotContain(SecretToken, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("sensitive-upload-token-xyz", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RenameFileAsync_AndDeleteFileAsync_SendExpectedSeafileEndpointsAndForms()
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);
        var id = Guid.Parse("aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb");
        var oldName = StampFilenameCodec.FormatRemoteFileName(id, "旧标题");
        var newName = StampFilenameCodec.FormatRemoteFileName(id, "新标题");
        var oldPath = $"{StampFilenameCodec.GalleryDirectoryPath}{oldName}";
        var newPath = $"{StampFilenameCodec.GalleryDirectoryPath}{newName}";

        var handler = new RecordingHttpMessageHandler(_ => JsonResponse(HttpStatusCode.OK, "\"success\""));
        using var source = new SeafileApiResourceSource(profile, handler);

        await source.RenameFileAsync(oldPath, newName);
        await source.DeleteFileAsync(newPath);

        Assert.Equal(2, handler.Requests.Count);

        var renameReq = handler.Requests[0];
        Assert.Equal(HttpMethod.Post, renameReq.Method);
        Assert.Equal("Bearer", renameReq.AuthorizationScheme);
        Assert.Equal(SecretToken, renameReq.AuthorizationParameter);
        Assert.Equal(
            $"https://cloud.example.edu/seafile/api/v2.1/via-repo-token/file/?path={Uri.EscapeDataString(oldPath)}",
            renameReq.Uri.AbsoluteUri);
        Assert.Equal(
            $"operation=rename&newname={Uri.EscapeDataString(newName)}",
            renameReq.BodyText);

        var deleteReq = handler.Requests[1];
        Assert.Equal(HttpMethod.Delete, deleteReq.Method);
        Assert.Equal("Bearer", deleteReq.AuthorizationScheme);
        Assert.Equal(SecretToken, deleteReq.AuthorizationParameter);
        Assert.Equal(
            $"https://cloud.example.edu/seafile/api/v2.1/via-repo-token/file/?path={Uri.EscapeDataString(newPath)}",
            deleteReq.Uri.AbsoluteUri);
    }

    [Theory]
    [InlineData("/InkCanvas/InkGallery/1234567890abcdef1234567890abcdef~A.stamp.json")]
    [InlineData("/InkFlow/Gallery/v1/nested/1234567890abcdef1234567890abcdef~A.stamp.json")]
    [InlineData("/InkFlow/Gallery/v1/not-a-stamp.isf")]
    [InlineData("/InkFlow/Gallery/v1/")]
    [InlineData("/InkFlow/Gallery/v1/../1234567890abcdef1234567890abcdef~A.stamp.json")]
    public async Task RenameFileAsync_AndDeleteFileAsync_RejectNonGalleryDirectChildPaths(string invalidPath)
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);
        var handler = new RecordingHttpMessageHandler(_ =>
            throw new InvalidOperationException("HTTP should not be invoked for invalid gallery child paths."));

        using var source = new SeafileApiResourceSource(profile, handler);
        var validNewName = StampFilenameCodec.FormatRemoteFileName(Guid.NewGuid(), "Valid");

        var renameEx = await Assert.ThrowsAsync<CloudResourceException>(() =>
            source.RenameFileAsync(invalidPath, validNewName));
        Assert.Equal(CloudResourceErrorKind.InvalidName, renameEx.ErrorKind);

        var deleteEx = await Assert.ThrowsAsync<CloudResourceException>(() =>
            source.DeleteFileAsync(invalidPath));
        Assert.Equal(CloudResourceErrorKind.InvalidName, deleteEx.ErrorKind);

        var badNewNameEx = await Assert.ThrowsAsync<CloudResourceException>(() =>
            source.RenameFileAsync(
                $"{StampFilenameCodec.GalleryDirectoryPath}{validNewName}",
                "bad-new-name.stamp.json"));
        Assert.Equal(CloudResourceErrorKind.InvalidName, badNewNameEx.ErrorKind);

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ReadFileBytesAsync_DownloadsStampJsonViaTwoHop()
    {
        var profile = SeafileConnectionProfile.Create(ServerAddress, SecretToken);
        var stampName = StampFilenameCodec.FormatRemoteFileName(Guid.NewGuid(), "电阻");
        var stampBytes = Encoding.UTF8.GetBytes("{\"schemaVersion\":1}");

        var apiHandler = new RecordingHttpMessageHandler(_ =>
            JsonResponse(HttpStatusCode.OK, "\"/seafhttp/files/temp-dl/stamp.json\""));
        var transferHandler = new RecordingHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(stampBytes),
                Headers = { ETag = new EntityTagHeaderValue("\"dl-1\"") }
            });

        using var source = new SeafileApiResourceSource(profile, apiHandler, transferHandler);
        var entry = new CloudResourceEntry(
            stampName,
            $"{StampFilenameCodec.GalleryDirectoryPath}{stampName}",
            CloudResourceKind.File,
            DateTimeOffset.UtcNow,
            Version: "ver-dl");

        var result = await source.ReadFileBytesAsync(entry);
        Assert.Equal(stampBytes, result.Bytes);
        Assert.Equal("ver-dl", result.Version);

        var hop1 = Assert.Single(apiHandler.Requests);
        Assert.Contains("download-link/?path=%2FInkFlow%2FGallery%2Fv1%2F", hop1.Uri.AbsoluteUri, StringComparison.Ordinal);

        var hop2 = Assert.Single(transferHandler.Requests);
        Assert.Null(hop2.AuthorizationScheme);
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string json)
    {
        return new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }

    private static string? ExtractQueryPath(Uri uri)
    {
        var query = uri.Query.TrimStart('?');
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            if (idx > 0 && pair[..idx] == "path")
            {
                return Uri.UnescapeDataString(pair[(idx + 1)..]);
            }
        }

        return null;
    }

    private sealed record RecordedRequest(
        HttpMethod Method,
        Uri Uri,
        string? AuthorizationScheme,
        string? AuthorizationParameter,
        string? BodyText);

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

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string? bodyText = null;
            if (request.Content is not null && request.Content is not MultipartFormDataContent)
            {
                bodyText = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }

            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri!,
                request.Headers.Authorization?.Scheme,
                request.Headers.Authorization?.Parameter,
                bodyText));

            return await _responder(request, cancellationToken).ConfigureAwait(false);
        }
    }
}
