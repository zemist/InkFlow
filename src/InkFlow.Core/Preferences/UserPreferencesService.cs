using System.Text.Json;
using System.Text.Json.Serialization;
using InkFlow.Core.Models;

namespace InkFlow.Core.Preferences;

public sealed record UserPreferences
{
    public BoardBackground WhiteboardBackground { get; init; } = BoardBackground.WarmYellow;
    public BoardPaperPattern WhiteboardPaperPattern { get; init; } = BoardPaperPattern.None;
    public string PenColorHex { get; init; } = "#FF141414";
    public double PenThickness { get; init; } = 4.0;
    public double HighlighterThickness { get; init; } = 24.0;
    public bool UseStrokeEraser { get; init; }
    public double EraserDiameterDip { get; init; } = 36.0;
    public bool ShapeAlignmentEnabled { get; init; }
    public string LaserColorHex { get; init; } = "#FFFF3B30";
    public double LaserHoldSeconds { get; init; } = 1.2;
    public double LaserThickness { get; init; } = 9.0;
    public bool TwoFingerPanEnabled { get; init; } = true;
    public bool ShowPanToolbarButton { get; init; } = true;
    public string? LastDisplayId { get; init; }
}

public interface IUserPreferencesService
{
    UserPreferences Load();
    void Save(UserPreferences preferences);
}

public sealed class JsonUserPreferencesService : IUserPreferencesService
{
    private readonly string _filePath;

    public JsonUserPreferencesService(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "InkFlow",
                "preferences.json")
            : filePath;
    }

    public UserPreferences Load()
    {
        if (!File.Exists(_filePath))
        {
            return new UserPreferences();
        }

        try
        {
            var json = File.ReadAllText(_filePath);
            var loaded = JsonSerializer.Deserialize(json, UserPreferencesJsonContext.Default.UserPreferences);
            if (loaded is null)
            {
                return new UserPreferences();
            }

            return loaded with
            {
                PenThickness = Math.Clamp(loaded.PenThickness, 1.0, 30.0),
                HighlighterThickness = Math.Clamp(loaded.HighlighterThickness, 8.0, 60.0),
                EraserDiameterDip = Math.Clamp(loaded.EraserDiameterDip, 14.0, 120.0),
                LaserHoldSeconds = Math.Clamp(loaded.LaserHoldSeconds, 0.5, 3.5),
                LaserThickness = Math.Clamp(loaded.LaserThickness, 4.0, 24.0)
            };
        }
        catch
        {
            return new UserPreferences();
        }
    }

    public void Save(UserPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);

        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = _filePath + ".tmp";
        var json = JsonSerializer.Serialize(preferences, UserPreferencesJsonContext.Default.UserPreferences);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _filePath, overwrite: true);
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    Converters =
    [
        typeof(JsonStringEnumConverter<BoardBackground>),
        typeof(JsonStringEnumConverter<BoardPaperPattern>)
    ])]
[JsonSerializable(typeof(UserPreferences))]
internal sealed partial class UserPreferencesJsonContext : JsonSerializerContext
{
}
