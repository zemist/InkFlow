using System.Text.Json;
using System.Text.Json.Serialization;
using InkFlow.Core.Models;

namespace InkFlow.Core.Services;

public sealed class JsonDocumentSerializer : IDocumentSerializer
{
    public string Serialize(InkDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        if (document.SchemaVersion != InkDocument.CurrentSchemaVersion)
        {
            throw new NotSupportedException(
                $"Cannot serialize unsupported schema version '{document.SchemaVersion}'. Expected {InkDocument.CurrentSchemaVersion}.");
        }

        var dto = new InkDocumentDto
        {
            SchemaVersion = document.SchemaVersion,
            ActivePageIndex = document.ActivePageIndex,
            UpdatedAtUtc = document.UpdatedAtUtc,
            Pages = document.Pages.ConvertAll(ToPageDto)
        };

        return JsonSerializer.Serialize(dto, InkDocumentJsonContext.Default.InkDocumentDto);
    }

    public InkDocument Deserialize(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        using (var jsonDocument = ParseDocument(json))
        {
            var root = jsonDocument.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new FormatException("InkDocument JSON root must be an object.");
            }

            if (!root.TryGetProperty("schemaVersion", out var versionElement) ||
                versionElement.ValueKind != JsonValueKind.Number ||
                !versionElement.TryGetInt32(out var schemaVersion))
            {
                throw new FormatException("Missing or invalid integer 'schemaVersion' property.");
            }

            if (schemaVersion != InkDocument.CurrentSchemaVersion)
            {
                throw new NotSupportedException(
                    $"Unsupported InkDocument schema version '{schemaVersion}'. Expected {InkDocument.CurrentSchemaVersion}.");
            }
        }

        InkDocumentDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize(json, InkDocumentJsonContext.Default.InkDocumentDto);
        }
        catch (JsonException ex)
        {
            throw new FormatException("Malformed InkDocument JSON.", ex);
        }

        if (dto is null || dto.Pages is null)
        {
            throw new FormatException("InkDocument JSON must contain a non-null 'pages' array.");
        }

        var pages = new List<BoardPage>(dto.Pages.Count);
        foreach (var pageDto in dto.Pages)
        {
            if (pageDto is null)
            {
                throw new FormatException("Page entries in 'pages' must not be null.");
            }

            pages.Add(FromPageDto(pageDto));
        }

        return new InkDocument(
            pages: pages,
            activePageIndex: dto.ActivePageIndex,
            schemaVersion: dto.SchemaVersion,
            updatedAtUtc: dto.UpdatedAtUtc);
    }

    private static JsonDocument ParseDocument(string json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new FormatException("Malformed JSON input.", ex);
        }
    }

    private static BoardPageDto ToPageDto(BoardPage page)
    {
        ArgumentNullException.ThrowIfNull(page);

        var strokeDtos = new List<StrokeDataDto>(page.Strokes.Count);
        foreach (var stroke in page.Strokes)
        {
            strokeDtos.Add(ToStrokeDto(stroke));
        }

        var imageDtos = new List<BoardImageItemDto>(page.Images.Count);
        foreach (var image in page.Images)
        {
            imageDtos.Add(ToImageDto(image));
        }

        return new BoardPageDto
        {
            Id = page.Id,
            Background = page.Background,
            PaperPattern = page.PaperPattern,
            Strokes = strokeDtos,
            Images = imageDtos
        };
    }

    private static BoardImageItemDto ToImageDto(BoardImageItem image)
    {
        ArgumentNullException.ThrowIfNull(image);

        return new BoardImageItemDto
        {
            Id = image.Id,
            MediaType = image.MediaType,
            ImageBytes = image.ImageBytes,
            CenterX = image.CenterX,
            CenterY = image.CenterY,
            Width = image.Width,
            Height = image.Height,
            RotationDegrees = image.RotationDegrees
        };
    }

    private static StrokeDataDto ToStrokeDto(StrokeData stroke)
    {
        ArgumentNullException.ThrowIfNull(stroke);

        var pointDtos = new List<StrokePointDto>(stroke.Points.Count);
        foreach (var point in stroke.Points)
        {
            pointDtos.Add(new StrokePointDto
            {
                X = point.X,
                Y = point.Y,
                Pressure = point.Pressure
            });
        }

        return new StrokeDataDto
        {
            Id = stroke.Id,
            SourceShape = stroke.SourceShape,
            Style = new DrawingStyleDto
            {
                Color = stroke.Style.Color.ToHex(),
                Thickness = stroke.Style.Thickness,
                IsHighlighter = stroke.Style.IsHighlighter
            },
            Points = pointDtos
        };
    }

    private static BoardPage FromPageDto(BoardPageDto pageDto)
    {
        if (!Enum.IsDefined(pageDto.Background))
        {
            throw new FormatException($"Invalid board background value '{pageDto.Background}'.");
        }

        if (!Enum.IsDefined(pageDto.PaperPattern))
        {
            throw new FormatException($"Invalid board paperPattern value '{pageDto.PaperPattern}'.");
        }

        if (pageDto.Strokes is null)
        {
            throw new FormatException("Page 'strokes' array must not be null.");
        }

        if (pageDto.Images is null)
        {
            throw new FormatException("Page 'images' array must not be null.");
        }

        var strokes = new List<StrokeData>(pageDto.Strokes.Count);
        foreach (var strokeDto in pageDto.Strokes)
        {
            if (strokeDto is null)
            {
                throw new FormatException("Stroke entries in 'strokes' must not be null.");
            }

            strokes.Add(FromStrokeDto(strokeDto));
        }

        var images = new List<BoardImageItem>(pageDto.Images.Count);
        foreach (var imageDto in pageDto.Images)
        {
            if (imageDto is null)
            {
                throw new FormatException("Image entries in 'images' must not be null.");
            }

            images.Add(FromImageDto(imageDto));
        }

        return new BoardPage(pageDto.Id, pageDto.Background, strokes, pageDto.PaperPattern, images);
    }

    private static BoardImageItem FromImageDto(BoardImageItemDto imageDto)
    {
        if (imageDto.Id == Guid.Empty)
        {
            throw new FormatException("Image 'id' must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(imageDto.MediaType))
        {
            throw new FormatException("Image 'mediaType' must not be null or whitespace.");
        }

        if (imageDto.ImageBytes is null || imageDto.ImageBytes.Length == 0)
        {
            throw new FormatException("Image 'imageBytes' must not be null or empty.");
        }

        if (!double.IsFinite(imageDto.CenterX) ||
            !double.IsFinite(imageDto.CenterY) ||
            !double.IsFinite(imageDto.RotationDegrees))
        {
            throw new FormatException("Image center coordinates and rotation must be finite numbers.");
        }

        if (!double.IsFinite(imageDto.Width) || imageDto.Width <= 0 ||
            !double.IsFinite(imageDto.Height) || imageDto.Height <= 0)
        {
            throw new FormatException("Image width and height must be finite and greater than zero.");
        }

        return new BoardImageItem(
            imageDto.Id,
            imageDto.MediaType,
            imageDto.ImageBytes,
            imageDto.CenterX,
            imageDto.CenterY,
            imageDto.Width,
            imageDto.Height,
            imageDto.RotationDegrees);
    }

    private static StrokeData FromStrokeDto(StrokeDataDto strokeDto)
    {
        if (strokeDto.SourceShape is { } shape && !Enum.IsDefined(shape))
        {
            throw new FormatException($"Invalid stroke sourceShape value '{shape}'.");
        }

        if (strokeDto.Style is null)
        {
            throw new FormatException("Stroke 'style' must not be null.");
        }

        ColorRgba color;
        try
        {
            color = ColorRgba.FromHex(strokeDto.Style.Color!);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            throw new FormatException($"Invalid stroke style color '{strokeDto.Style.Color}'.", ex);
        }

        if (!double.IsFinite(strokeDto.Style.Thickness) || strokeDto.Style.Thickness <= 0)
        {
            throw new FormatException(
                $"Stroke thickness must be finite and greater than zero, got '{strokeDto.Style.Thickness}'.");
        }

        if (strokeDto.Points is null)
        {
            throw new FormatException("Stroke 'points' array must not be null.");
        }

        var points = new List<StrokePoint>(strokeDto.Points.Count);
        foreach (var pointDto in strokeDto.Points)
        {
            if (pointDto is null)
            {
                throw new FormatException("Point entries in 'points' must not be null.");
            }

            if (!double.IsFinite(pointDto.X) || !double.IsFinite(pointDto.Y) || !float.IsFinite(pointDto.Pressure))
            {
                throw new FormatException("Stroke point coordinates and pressure must be finite numbers.");
            }

            points.Add(new StrokePoint(pointDto.X, pointDto.Y, pointDto.Pressure));
        }

        var style = new DrawingStyle(color, strokeDto.Style.Thickness, strokeDto.Style.IsHighlighter);
        return new StrokeData(strokeDto.Id, points, style, strokeDto.SourceShape);
    }
}

internal sealed class InkDocumentDto
{
    [JsonRequired]
    public int SchemaVersion { get; set; }

    public int ActivePageIndex { get; set; }

    public DateTimeOffset? UpdatedAtUtc { get; set; }

    [JsonRequired]
    public List<BoardPageDto>? Pages { get; set; }
}

internal sealed class BoardPageDto
{
    [JsonRequired]
    public Guid Id { get; set; }

    [JsonRequired]
    public BoardBackground Background { get; set; }

    public BoardPaperPattern PaperPattern { get; set; } = BoardPaperPattern.None;

    [JsonRequired]
    public List<StrokeDataDto>? Strokes { get; set; }

    public List<BoardImageItemDto>? Images { get; set; } = [];
}

internal sealed class BoardImageItemDto
{
    [JsonRequired]
    public Guid Id { get; set; }

    [JsonRequired]
    public string? MediaType { get; set; }

    [JsonRequired]
    public byte[]? ImageBytes { get; set; }

    [JsonRequired]
    public double CenterX { get; set; }

    [JsonRequired]
    public double CenterY { get; set; }

    [JsonRequired]
    public double Width { get; set; }

    [JsonRequired]
    public double Height { get; set; }

    public double RotationDegrees { get; set; }
}

internal sealed class StrokeDataDto
{
    [JsonRequired]
    public Guid Id { get; set; }

    public ShapeKind? SourceShape { get; set; }

    [JsonRequired]
    public DrawingStyleDto? Style { get; set; }

    [JsonRequired]
    public List<StrokePointDto>? Points { get; set; }
}

internal sealed class DrawingStyleDto
{
    [JsonRequired]
    public string? Color { get; set; }

    [JsonRequired]
    public double Thickness { get; set; }

    public bool IsHighlighter { get; set; }
}

internal sealed class StrokePointDto
{
    [JsonRequired]
    public double X { get; set; }

    [JsonRequired]
    public double Y { get; set; }

    public float Pressure { get; set; } = 0.5f;
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    Converters =
    [
        typeof(JsonStringEnumConverter<BoardBackground>),
        typeof(JsonStringEnumConverter<BoardPaperPattern>),
        typeof(JsonStringEnumConverter<ShapeKind>)
    ])]
[JsonSerializable(typeof(InkDocumentDto))]
internal sealed partial class InkDocumentJsonContext : JsonSerializerContext
{
}
