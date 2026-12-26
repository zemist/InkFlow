using System.Text;
using System.Text.Json;
using InkFlow.Core.Models;
using InkFlow.Core.Stamps;
using InkFlow.Core.Sync;

namespace InkFlow.Core.Tests.Stamps;

public class StampFilenameAndJsonCodecTests
{
    [Theory]
    [InlineData("箭头", "箭头")]
    [InlineData("  小灯泡  ", "小灯泡")]
    [InlineData("My Stamp 01", "My Stamp 01")]
    [InlineData("a.b", "a.b")]
    [InlineData("CONCERT", "CONCERT")]
    public void ValidateTitle_AcceptsValidTitlesAndTrimsWhitespace(string raw, string expected)
    {
        var ok = StampFilenameCodec.ValidateTitle(raw, out var normalized, out var error);

        Assert.True(ok, error);
        Assert.Equal(expected, normalized);
        Assert.Equal(string.Empty, error);
    }

    [Fact]
    public void ValidateTitle_EnforcesMaxLength40Boundary()
    {
        var exactly40 = new string('a', 40);
        var tooLong41 = new string('a', 41);

        Assert.True(StampFilenameCodec.ValidateTitle(exactly40, out var normalized40, out _));
        Assert.Equal(exactly40, normalized40);

        Assert.True(StampFilenameCodec.ValidateTitle($"  {exactly40}  ", out var trimmed40, out _));
        Assert.Equal(exactly40, trimmed40);

        Assert.False(StampFilenameCodec.ValidateTitle(tooLong41, out var normalized41, out var error41));
        Assert.Equal(string.Empty, normalized41);
        Assert.False(string.IsNullOrWhiteSpace(error41));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("bad~name")]
    [InlineData("~")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a\0b")]
    [InlineData("a<b")]
    [InlineData("a>b")]
    [InlineData("a:b")]
    [InlineData("a\"b")]
    [InlineData("a|b")]
    [InlineData("a?b")]
    [InlineData("a*b")]
    [InlineData("ctrl\u0001char")]
    [InlineData("ctrl\u001Fchar")]
    [InlineData("ctrl\tchar")]
    [InlineData("ctrl\nchar")]
    public void ValidateTitle_RejectsEmptyDotsAndInvalidOrControlCharacters(string? raw)
    {
        var ok = StampFilenameCodec.ValidateTitle(raw, out var normalized, out var error);

        Assert.False(ok);
        Assert.Equal(string.Empty, normalized);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("con")]
    [InlineData("prn")]
    [InlineData("AUX")]
    [InlineData("NUL")]
    [InlineData("COM1")]
    [InlineData("COM2")]
    [InlineData("COM3")]
    [InlineData("COM4")]
    [InlineData("COM5")]
    [InlineData("COM6")]
    [InlineData("COM7")]
    [InlineData("COM8")]
    [InlineData("COM9")]
    [InlineData("LPT1")]
    [InlineData("LPT2")]
    [InlineData("LPT3")]
    [InlineData("LPT4")]
    [InlineData("LPT5")]
    [InlineData("LPT6")]
    [InlineData("LPT7")]
    [InlineData("LPT8")]
    [InlineData("LPT9")]
    [InlineData("CON.txt")]
    [InlineData("nul.stamp")]
    [InlineData("com1.json")]
    [InlineData("lpt9.backup.png")]
    public void ValidateTitle_RejectsWindowsReservedDeviceNamesAndDotPrefixes(string reserved)
    {
        var ok = StampFilenameCodec.ValidateTitle(reserved, out var normalized, out var error);

        Assert.False(ok);
        Assert.Equal(string.Empty, normalized);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void FormatRemoteFileName_AndTryParseRemoteFileName_RoundTripSingleAndDoubleTilde()
    {
        var id = Guid.Parse("12345678-90ab-cdef-1234-567890abcdef");
        var single = StampFilenameCodec.FormatRemoteFileName(id, "  实验电路  ");

        Assert.Equal("1234567890abcdef1234567890abcdef~实验电路.stamp.json", single);

        Assert.True(StampFilenameCodec.TryParseRemoteFileName(single, out var parsedSingle));
        Assert.Equal(id, parsedSingle.Id);
        Assert.Equal("实验电路", parsedSingle.Title);
        Assert.Equal(single, parsedSingle.FileName);
        Assert.False(parsedSingle.IsDoubleTilde);

        var doubleTilde = $"{id:N}~~实验电路.STAMP.JSON";
        Assert.True(StampFilenameCodec.TryParseRemoteFileName(doubleTilde, out var parsedDouble));
        Assert.Equal(id, parsedDouble.Id);
        Assert.Equal("实验电路", parsedDouble.Title);
        Assert.Equal(doubleTilde, parsedDouble.FileName);
        Assert.True(parsedDouble.IsDoubleTilde);

        Assert.Equal(single, StampFilenameCodec.ValidateRemoteFileName(single));
    }

    [Fact]
    public void FormatRemoteFileName_RejectsGuidEmptyAndInvalidTitle()
    {
        Assert.Throws<ArgumentException>(() =>
            StampFilenameCodec.FormatRemoteFileName(Guid.Empty, "ValidTitle"));

        Assert.Throws<ArgumentException>(() =>
            StampFilenameCodec.FormatRemoteFileName(Guid.NewGuid(), "Bad~Title"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("00000000000000000000000000000000~Title.stamp.json")]
    [InlineData("12345678-90ab-cdef-1234-567890abcdef~Title.stamp.json")]
    [InlineData("not-a-guid~Title.stamp.json")]
    [InlineData("1234567890abcdef1234567890abcdef~a~b.stamp.json")]
    [InlineData("1234567890abcdef1234567890abcdef~x~Title.stamp.json")]
    [InlineData("1234567890abcdef1234567890abcdef~~CON.stamp.json")]
    [InlineData("1234567890abcdef1234567890abcdef~.stamp.json")]
    [InlineData("1234567890abcdef1234567890abcdef~Title.isf")]
    [InlineData("1234567890abcdef1234567890abcdef~Title.png")]
    [InlineData("1234567890abcdef1234567890abcdef~Title.json")]
    [InlineData("../1234567890abcdef1234567890abcdef~Title.stamp.json")]
    [InlineData("sub/1234567890abcdef1234567890abcdef~Title.stamp.json")]
    [InlineData("sub\\1234567890abcdef1234567890abcdef~Title.stamp.json")]
    public void TryParseRemoteFileName_AndValidateRemoteFileName_RejectMalformedNames(string? candidate)
    {
        Assert.False(StampFilenameCodec.TryParseRemoteFileName(candidate, out _));

        var ex = Assert.Throws<CloudResourceException>(() =>
            StampFilenameCodec.ValidateRemoteFileName(candidate));
        Assert.Equal(CloudResourceErrorKind.InvalidName, ex.ErrorKind);
    }

    [Fact]
    public void CustomStampJsonCodec_SerializesAndDeserializesV1FieldsAndAuthoritativeTitle()
    {
        var id = Guid.Parse("abcdef12-3456-7890-abcd-ef1234567890");
        var createdAt = new DateTimeOffset(2026, 5, 1, 8, 30, 0, TimeSpan.Zero);
        var style = new DrawingStyle(ColorRgba.Blue, 4.25, IsHighlighter: true);
        var stroke = new StrokeData(
            Guid.NewGuid(),
            [new StrokePoint(-12.5, 3.25, 0.75f), new StrokePoint(12.5, -3.25, 0.4f)],
            style,
            ShapeKind.Arrow);
        var stamp = new CustomStamp(id, "本地名称", 120.5, 48.0, [stroke], createdAt);

        var jsonText = CustomStampJsonCodec.Serialize(stamp);
        using (var doc = JsonDocument.Parse(jsonText))
        {
            var root = doc.RootElement;
            Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(id, root.GetProperty("id").GetGuid());
            Assert.Equal("本地名称", root.GetProperty("name").GetString());
            Assert.Equal(120.5, root.GetProperty("width").GetDouble());
            Assert.Equal(48.0, root.GetProperty("height").GetDouble());
            Assert.Equal(createdAt, root.GetProperty("createdAtUtc").GetDateTimeOffset());
            var strokesArr = root.GetProperty("strokes");
            Assert.Equal(1, strokesArr.GetArrayLength());
            Assert.Equal("Arrow", strokesArr[0].GetProperty("sourceShape").GetString());
        }

        var utf8Bytes = CustomStampJsonCodec.SerializeToUtf8Bytes(stamp);
        Assert.True(CustomStampJsonCodec.TryDeserialize(utf8Bytes, out var roundTripped));
        Assert.NotNull(roundTripped);
        Assert.Equal(1, roundTripped.SchemaVersion);
        Assert.Equal(id, roundTripped.Id);
        Assert.Equal("本地名称", roundTripped.Name);
        Assert.Equal(120.5, roundTripped.Width);
        Assert.Equal(48.0, roundTripped.Height);
        Assert.Equal(createdAt, roundTripped.CreatedAtUtc);
        var rtStroke = Assert.Single(roundTripped.NormalizedStrokes);
        Assert.Equal(ColorRgba.Blue, rtStroke.Style.Color);
        Assert.Equal(4.25, rtStroke.Style.Thickness);
        Assert.True(rtStroke.Style.IsHighlighter);
        Assert.Equal(ShapeKind.Arrow, rtStroke.SourceShape);
        Assert.Equal(2, rtStroke.Points.Count);
        Assert.Equal(0.75f, rtStroke.Points[0].Pressure);

        Assert.True(CustomStampJsonCodec.TryDeserialize(
            utf8Bytes,
            out var overridden,
            authoritativeTitle: "  云端新名称  "));
        Assert.NotNull(overridden);
        Assert.Equal("云端新名称", overridden.Name);
    }

    [Fact]
    public void CustomStampJsonCodec_SupportsLegacyStage1JsonWithoutSchemaVersion()
    {
        var id = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var legacyJson = $$"""
            {
              "id": "{{id}}",
              "name": "旧版图案",
              "width": 64.0,
              "height": 32.0,
              "createdAtUtc": "2025-12-01T10:00:00+00:00",
              "strokes": [
                {
                  "color": "#FFDC2626",
                  "thickness": 3.5,
                  "isHighlighter": false,
                  "sourceShape": null,
                  "points": [
                    { "x": -10, "y": 0, "pressure": 0.5 },
                    { "x": 10, "y": 0, "pressure": 0.5 }
                  ]
                }
              ]
            }
            """;

        var bytes = Encoding.UTF8.GetBytes(legacyJson);
        Assert.True(CustomStampJsonCodec.TryDeserialize(bytes, out var stamp));
        Assert.NotNull(stamp);
        Assert.Equal(id, stamp.Id);
        Assert.Equal("旧版图案", stamp.Name);
        Assert.Equal(1, stamp.SchemaVersion);
        Assert.Single(stamp.NormalizedStrokes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ not json")]
    [InlineData("""{"schemaVersion":2,"id":"11111111-2222-3333-4444-555555555555","name":"x","width":10,"height":10,"strokes":[{"color":"#FF000000","thickness":2,"points":[{"x":0,"y":0}]}]}""")]
    [InlineData("""{"schemaVersion":1,"id":"11111111-2222-3333-4444-555555555555","name":"x","width":10,"height":10,"strokes":[]}""")]
    [InlineData("""{"schemaVersion":1,"id":"11111111-2222-3333-4444-555555555555","name":"x","width":10,"height":10,"strokes":[{"color":"not-hex","thickness":2,"points":[{"x":0,"y":0}]}]}""")]
    public void CustomStampJsonCodec_RejectsMalformedOrUnsupportedPayloads(string json)
    {
        Assert.False(CustomStampJsonCodec.TryDeserialize(Encoding.UTF8.GetBytes(json), out var stamp));
        Assert.Null(stamp);
    }

    [Fact]
    public void FileCustomStampRepository_SaveRenameTryGetByIdDelete_AndLegacyFileCompatibility()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"inkflow-stamp-repo-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var repo = new FileCustomStampRepository(tempDir);

            // Seed a legacy Stage 1 file saved under a custom non-canonical filename without schemaVersion.
            var legacyId = Guid.Parse("22222222-3333-4444-5555-666666666666");
            var legacyPath = Path.Combine(tempDir, "legacy_named_stamp.stamp.json");
            File.WriteAllText(legacyPath, $$"""
                {
                  "id": "{{legacyId}}",
                  "name": "旧命名",
                  "width": 40,
                  "height": 40,
                  "createdAtUtc": "2025-11-15T00:00:00Z",
                  "strokes": [
                    {
                      "color": "#FF000000",
                      "thickness": 2.0,
                      "isHighlighter": false,
                      "points": [{ "x": 0, "y": 0, "pressure": 0.5 }, { "x": 20, "y": 20, "pressure": 0.5 }]
                    }
                  ]
                }
                """);

            Assert.True(repo.TryGetById(legacyId, out var legacyLoaded));
            Assert.NotNull(legacyLoaded);
            Assert.Equal("旧命名", legacyLoaded.Name);

            // Rename migrates to canonical <guidN>.stamp.json and cleans up the legacy filename.
            Assert.True(repo.Rename(legacyId, "  新命名  "));
            Assert.False(File.Exists(legacyPath));
            Assert.True(File.Exists(Path.Combine(tempDir, $"{legacyId:N}.stamp.json")));
            Assert.True(repo.TryGetById(legacyId, out var renamed));
            Assert.Equal("新命名", renamed!.Name);

            // Save explicit stamp and verify TryGetById + ListAll + Delete.
            var secondId = Guid.NewGuid();
            var second = new CustomStamp(
                secondId,
                "第二个",
                50,
                50,
                [new StrokeData(Guid.NewGuid(), [new StrokePoint(0, 0), new StrokePoint(10, 10)], DrawingStyle.DefaultPen)],
                DateTimeOffset.UtcNow);
            repo.Save(second);

            Assert.True(repo.TryGetById(secondId, out var loadedSecond));
            Assert.Equal("第二个", loadedSecond!.Name);
            Assert.Equal(2, repo.ListAll().Count);

            Assert.True(repo.Delete(legacyId));
            Assert.False(repo.TryGetById(legacyId, out _));
            Assert.Single(repo.ListAll());
            Assert.False(repo.Rename(Guid.NewGuid(), "Missing"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ByteLruCache_Remove_EvictsSpecificEntryAndFreesByteBudgetAccurately()
    {
        var cache = new ByteLruCache(maxItems: 4, maxTotalBytes: 10);

        cache.Set("/InkFlow/Gallery/v1/a.stamp.json", "v1", [1, 2, 3, 4]);
        cache.Set("/InkFlow/Gallery/v1/a.stamp.json", "v2", [5, 6]);
        cache.Set("/InkFlow/Gallery/v1/b.stamp.json", "v1", [7, 8, 9]);

        Assert.Equal(3, cache.Count);
        Assert.Equal(9, cache.TotalBytes);

        Assert.False(cache.Remove("/InkFlow/Gallery/v1/a.stamp.json", null));
        Assert.False(cache.Remove("/InkFlow/Gallery/v1/a.stamp.json", "  "));
        Assert.False(cache.Remove("/InkFlow/Gallery/v1/missing.stamp.json", "v1"));

        Assert.True(cache.Remove("/InkFlow/Gallery/v1/a.stamp.json", "v1"));
        Assert.Equal(2, cache.Count);
        Assert.Equal(5, cache.TotalBytes);
        Assert.False(cache.TryGet("/InkFlow/Gallery/v1/a.stamp.json", "v1", out _));
        Assert.True(cache.TryGet("/InkFlow/Gallery/v1/a.stamp.json", "v2", out _));
        Assert.True(cache.TryGet("/InkFlow/Gallery/v1/b.stamp.json", "v1", out _));

        // Removing a second time returns false and does not underflow TotalBytes.
        Assert.False(cache.Remove("/InkFlow/Gallery/v1/a.stamp.json", "v1"));
        Assert.Equal(5, cache.TotalBytes);

        // Freed 4 bytes allow a 5-byte entry without evicting existing items (5 + 5 <= 10).
        cache.Set("/InkFlow/Gallery/v1/c.stamp.json", "v1", [10, 11, 12, 13, 14]);
        Assert.Equal(3, cache.Count);
        Assert.Equal(10, cache.TotalBytes);
        Assert.True(cache.TryGet("/InkFlow/Gallery/v1/a.stamp.json", "v2", out _));
        Assert.True(cache.TryGet("/InkFlow/Gallery/v1/b.stamp.json", "v1", out _));
        Assert.True(cache.TryGet("/InkFlow/Gallery/v1/c.stamp.json", "v1", out _));
    }
}
