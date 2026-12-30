using InkFlow.App.Services;
using InkFlow.App.ViewModels;
using InkFlow.Core.Preferences;
using InkFlow.Core.Services;
using InkFlow.Core.Shapes;
using InkFlow.Core.Stamps;
using InkFlow.Platform.Displays;
using InkFlow.Platform.Presentations;

namespace InkFlow.App.Tests.TestHelpers;

internal static class PresentationFixture
{
    public static readonly DisplayInfo Presenter = new("primary", "Laptop",
        new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), 1.5, true);
    public static readonly DisplayInfo Audience = new("secondary", "Classroom",
        new(-2560, -240, 2560, 1440), new(-2560, -240, 2560, 1400), 1, false);

    public static WpsSlide Slide(int number = 1) =>
        new(123, @"C:\Lessons\A.pptx", number + 255, number, 48, Audience.BoundsPx);

    public static MainViewModel CreateViewModel(IUserPreferencesService? preferences = null) =>
        new(new BoardSessionService(), new ShapeGeneratorRegistry(), new JsonDocumentSerializer(),
            new Displays(), new WpfFileDialogService(),
            new FileCustomStampRepository(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString())),
            preferences ?? new MemoryPreferences());

    internal sealed class MemoryPreferences : IUserPreferencesService
    {
        public UserPreferences Current { get; private set; } = new();
        public UserPreferences Load() => Current;
        public void Save(UserPreferences value) => Current = value;
    }

    private sealed class Displays : IDisplayService
    {
        public event EventHandler? DisplaysChanged { add { } remove { } }
        public IReadOnlyList<DisplayInfo> GetDisplays() => [Presenter, Audience];
        public DisplayInfo GetPrimaryDisplay() => Presenter;
        public DisplayInfo? FindById(string id) => GetDisplays().FirstOrDefault(d => d.Id == id);
    }
}
