using InkFlow.Core.Models;
using InkFlow.Core.Services;

namespace InkFlow.Core.Tests;

public class JsonDocumentSerializerTests
{
    private readonly JsonDocumentSerializer _serializer = new();

    [Fact]
    public void SerializeAndDeserialize_MultiPageRichDocument_PreservesAllFields()
    {
        var timestamp = new DateTimeOffset(2026, 12, 25, 14, 30, 45, TimeSpan.Zero);
        var page1Id = Guid.NewGuid();
        var page2Id = Guid.NewGuid();

        var stroke1 = new StrokeData(
            Guid.NewGuid(),
            [
                new StrokePoint(10.25, 20.5, 0.25f),
                new StrokePoint(30.75, 40.125, 0.85f)
            ],
            new DrawingStyle(new ColorRgba(220, 38, 38, 255), 3.5, IsHighlighter: false),
            SourceShape: null);

        var stroke2 = new StrokeData(
            Guid.NewGuid(),
            [
                new StrokePoint(0, 0, 0.5f),
                new StrokePoint(150, 80, 0.5f)
            ],
            new DrawingStyle(new ColorRgba(250, 204, 21, 128), 22.0, IsHighlighter: true),
            SourceShape: ShapeKind.Arrow);

        var stroke3 = new StrokeData(
            Guid.NewGuid(),
            [
                new StrokePoint(-15, 45, 0.9f),
                new StrokePoint(95, 145, 0.6f)
            ],
            new DrawingStyle(new ColorRgba(37, 99, 235, 0), 6.0, IsHighlighter: false),
            SourceShape: ShapeKind.Ellipse);

        var doc = new InkDocument(
            [
                new BoardPage(page1Id, BoardBackground.Blackboard, [stroke1, stroke2]),
                new BoardPage(page2Id, BoardBackground.ChalkGreen, [stroke3])
            ],
            activePageIndex: 1,
            schemaVersion: InkDocument.CurrentSchemaVersion,
            updatedAtUtc: timestamp);

        var json = _serializer.Serialize(doc);
        Assert.Contains("\"schemaVersion\"", json);

        var roundTripped = _serializer.Deserialize(json);

        Assert.Equal(InkDocument.CurrentSchemaVersion, roundTripped.SchemaVersion);
        Assert.Equal(1, roundTripped.ActivePageIndex);
        Assert.Equal(timestamp, roundTripped.UpdatedAtUtc);
        Assert.Equal(2, roundTripped.Pages.Count);

        var rp1 = roundTripped.Pages[0];
        Assert.Equal(page1Id, rp1.Id);
        Assert.Equal(BoardBackground.Blackboard, rp1.Background);
        Assert.Equal(2, rp1.Strokes.Count);

        Assert.Equal(stroke1.Id, rp1.Strokes[0].Id);
        Assert.Null(rp1.Strokes[0].SourceShape);
        Assert.Equal(stroke1.Style, rp1.Strokes[0].Style);
        Assert.Equal(stroke1.Points, rp1.Strokes[0].Points);

        Assert.Equal(stroke2.Id, rp1.Strokes[1].Id);
        Assert.Equal(ShapeKind.Arrow, rp1.Strokes[1].SourceShape);
        Assert.Equal(stroke2.Style, rp1.Strokes[1].Style);
        Assert.Equal(stroke2.Points, rp1.Strokes[1].Points);

        var rp2 = roundTripped.Pages[1];
        Assert.Equal(page2Id, rp2.Id);
        Assert.Equal(BoardBackground.ChalkGreen, rp2.Background);
        var rs3 = Assert.Single(rp2.Strokes);
        Assert.Equal(stroke3.Id, rs3.Id);
        Assert.Equal(ShapeKind.Ellipse, rs3.SourceShape);
        Assert.Equal(stroke3.Style, rs3.Style);
        Assert.Equal(stroke3.Points, rs3.Points);
    }

    [Fact]
    public void Serialize_InvalidDocument_ThrowsExpectedException()
    {
        Assert.Throws<ArgumentNullException>(() => _serializer.Serialize(null!));

        var unsupported = new InkDocument(schemaVersion: 2);
        Assert.Throws<NotSupportedException>(() => _serializer.Serialize(unsupported));
    }

    [Fact]
    public void Deserialize_NullOrWhitespace_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentNullException>(() => _serializer.Deserialize(null!));
        Assert.Throws<ArgumentException>(() => _serializer.Deserialize(""));
        Assert.Throws<ArgumentException>(() => _serializer.Deserialize("   \t\r\n  "));
    }

    [Theory]
    [InlineData("{ \"schemaVersion\": 0 }")]
    [InlineData("{ \"schemaVersion\": 2 }")]
    [InlineData("{ \"schemaVersion\": 99, \"pages\": [] }")]
    public void Deserialize_UnsupportedSchemaVersion_ThrowsNotSupportedExceptionEvenWithoutPages(string json)
    {
        Assert.Throws<NotSupportedException>(() => _serializer.Deserialize(json));
    }

    [Theory]
    [InlineData("{not-json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("\"hello\"")]
    [InlineData("123")]
    [InlineData("{ \"pages\": [] }")]
    [InlineData("{ \"schemaVersion\": \"1\", \"pages\": [] }")]
    [InlineData("{ \"schemaVersion\": 1.5, \"pages\": [] }")]
    [InlineData("{ \"schemaVersion\": 1 }")]
    [InlineData("{ \"schemaVersion\": 1, \"pages\": null }")]
    [InlineData("{ \"schemaVersion\": 1, \"pages\": {} }")]
    [InlineData("{ \"schemaVersion\": 1, \"pages\": [ { \"background\": \"White\", \"strokes\": [] } ] }")]
    [InlineData("{ \"schemaVersion\": 1, \"pages\": [ { \"id\": \"not-a-guid\", \"background\": \"White\", \"strokes\": [] } ] }")]
    [InlineData("{ \"schemaVersion\": 1, \"pages\": [ { \"id\": \"11111111-1111-1111-1111-111111111111\", \"background\": \"NeonPink\", \"strokes\": [] } ] }")]
    [InlineData("{ \"schemaVersion\": 1, \"pages\": [ { \"id\": \"11111111-1111-1111-1111-111111111111\", \"background\": \"White\", \"strokes\": null } ] }")]
    [InlineData("{ \"schemaVersion\": 1, \"pages\": [ { \"id\": \"11111111-1111-1111-1111-111111111111\", \"background\": \"White\", \"strokes\": [], \"images\": null } ] }")]
    [InlineData("{ \"schemaVersion\": 1, \"pages\": [ { \"id\": \"11111111-1111-1111-1111-111111111111\", \"background\": \"White\", \"strokes\": [ { \"id\": \"22222222-2222-2222-2222-222222222222\", \"style\": null, \"points\": [] } ] } ] }")]
    [InlineData("{ \"schemaVersion\": 1, \"pages\": [ { \"id\": \"11111111-1111-1111-1111-111111111111\", \"background\": \"White\", \"strokes\": [ { \"id\": \"22222222-2222-2222-2222-222222222222\", \"style\": { \"color\": \"#12345\", \"thickness\": 3.0, \"isHighlighter\": false }, \"points\": [] } ] } ] }")]
    [InlineData("{ \"schemaVersion\": 1, \"pages\": [ { \"id\": \"11111111-1111-1111-1111-111111111111\", \"background\": \"White\", \"strokes\": [ { \"id\": \"22222222-2222-2222-2222-222222222222\", \"style\": { \"color\": \"#FF000000\", \"thickness\": -1.0, \"isHighlighter\": false }, \"points\": [] } ] } ] }")]
    [InlineData("{ \"schemaVersion\": 1, \"pages\": [ { \"id\": \"11111111-1111-1111-1111-111111111111\", \"background\": \"White\", \"strokes\": [ { \"id\": \"22222222-2222-2222-2222-222222222222\", \"style\": { \"color\": \"#FF000000\", \"thickness\": 0, \"isHighlighter\": false }, \"points\": [] } ] } ] }")]
    [InlineData("{ \"schemaVersion\": 1, \"pages\": [ { \"id\": \"11111111-1111-1111-1111-111111111111\", \"background\": \"White\", \"strokes\": [ { \"id\": \"22222222-2222-2222-2222-222222222222\", \"style\": { \"color\": \"#FF000000\", \"thickness\": 2.0, \"isHighlighter\": false }, \"points\": null } ] } ] }")]
    public void Deserialize_MalformedOrInvalidPayload_ThrowsFormatException(string json)
    {
        Assert.Throws<FormatException>(() => _serializer.Deserialize(json));
    }
}
