using InkFlow.Core.History;
using InkFlow.Core.Models;
using InkFlow.Core.Services;

namespace InkFlow.Core.Tests;

public class BoardImageTests
{
    private static BoardImageItem CreateImage(
        Guid? id = null,
        string mediaType = "image/jpeg",
        byte[]? bytes = null,
        double centerX = 320,
        double centerY = 240,
        double width = 400,
        double height = 300,
        double rotationDegrees = 0)
        => new(
            id ?? Guid.NewGuid(),
            mediaType,
            bytes ?? [0xFF, 0xD8, 0xFF, 0xE0],
            centerX,
            centerY,
            width,
            height,
            rotationDegrees);

    private static StrokeData CreateStroke(double x = 10)
        => new(
            Guid.NewGuid(),
            [new StrokePoint(x, x), new StrokePoint(x + 25, x + 15)],
            DrawingStyle.DefaultPen);

    [Fact]
    public void BoardPage_ImageMutations_PreserveZOrderAndClearAtomically()
    {
        var img1 = CreateImage(centerX: 100);
        var img2 = CreateImage(centerX: 200);
        var img3 = CreateImage(centerX: 300);
        var page = new BoardPage(Guid.NewGuid(), BoardBackground.White, [CreateStroke()], BoardPaperPattern.Grid, [img1, img2]);

        Assert.Equal(2, page.Images.Count);
        Assert.Throws<ArgumentNullException>(() => page.AddImage(null!));
        Assert.Throws<ArgumentNullException>(() => page.UpdateImage(null!));
        Assert.Throws<ArgumentNullException>(() => page.ReplaceAllImages(null!));
        Assert.Throws<ArgumentNullException>(() => page.ReplaceAllImages([img1, null!]));

        page.AddImage(img3);
        Assert.Equal([img1.Id, img2.Id, img3.Id], page.Images.Select(i => i.Id).ToArray());

        var updated2 = img2 with { CenterX = 250, RotationDegrees = 45 };
        Assert.True(page.UpdateImage(updated2));
        Assert.False(page.UpdateImage(CreateImage()));
        Assert.Equal([img1.Id, img2.Id, img3.Id], page.Images.Select(i => i.Id).ToArray());
        Assert.Equal(45, page.Images[1].RotationDegrees);

        Assert.True(page.RemoveImage(img2.Id));
        Assert.False(page.RemoveImage(Guid.NewGuid()));
        Assert.Equal([img1.Id, img3.Id], page.Images.Select(i => i.Id).ToArray());

        page.Clear();
        Assert.Empty(page.Strokes);
        Assert.Empty(page.Images);
    }

    [Fact]
    public void Session_AddImage_RejectsInvalidItemsWithoutMutatingState()
    {
        var session = new BoardSessionService();
        var contentEvents = 0;
        session.PageContentChanged += (_, _) => contentEvents++;

        Assert.Throws<ArgumentNullException>(() => session.AddImage(null!));
        Assert.Throws<ArgumentException>(() => session.AddImage(CreateImage(id: Guid.Empty)));
        Assert.Throws<ArgumentException>(() => session.AddImage(CreateImage(mediaType: "")));
        Assert.Throws<ArgumentException>(() => session.AddImage(CreateImage(mediaType: "   ")));
        Assert.Throws<ArgumentException>(() => session.AddImage(CreateImage(bytes: [])));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.AddImage(CreateImage(centerX: double.NaN)));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.AddImage(CreateImage(centerY: double.PositiveInfinity)));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.AddImage(CreateImage(rotationDegrees: double.NegativeInfinity)));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.AddImage(CreateImage(width: 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.AddImage(CreateImage(width: -10)));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.AddImage(CreateImage(width: double.NaN)));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.AddImage(CreateImage(height: 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.AddImage(CreateImage(height: -5)));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.AddImage(CreateImage(height: double.PositiveInfinity)));

        Assert.Empty(session.CurrentPage.Images);
        Assert.False(session.CanUndo);
        Assert.Equal(0, contentEvents);
    }

    [Fact]
    public void Session_UpdateImageTransform_RejectsInvalidValues()
    {
        var session = new BoardSessionService();
        var image = CreateImage();
        session.AddImage(image);

        Assert.Throws<ArgumentOutOfRangeException>(() => session.UpdateImageTransform(image.Id, double.NaN, 0, 100, 100, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.UpdateImageTransform(image.Id, 0, double.PositiveInfinity, 100, 100, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.UpdateImageTransform(image.Id, 0, 0, 0, 100, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.UpdateImageTransform(image.Id, 0, 0, -5, 100, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.UpdateImageTransform(image.Id, 0, 0, 100, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.UpdateImageTransform(image.Id, 0, 0, 100, double.NaN, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.UpdateImageTransform(image.Id, 0, 0, 100, 100, double.NegativeInfinity));
    }

    [Fact]
    public void Session_ImageNoOps_DoNotPushUndoOrRaiseEvents()
    {
        var session = new BoardSessionService();
        var img = CreateImage(centerX: 100, centerY: 200, width: 300, height: 400, rotationDegrees: 15);
        session.AddImage(img);

        var contentEvents = 0;
        session.PageContentChanged += (_, _) => contentEvents++;

        // Duplicate image ID
        session.AddImage(img with { CenterX = 999 });
        // Missing image ID
        session.RemoveImage(Guid.NewGuid());
        session.UpdateImageTransform(Guid.NewGuid(), 10, 20, 30, 40, 5);
        // Identical transform
        session.UpdateImageTransform(img.Id, 100, 200, 300, 400, 15);

        Assert.Equal(0, contentEvents);
        // Only the initial AddImage should be on the undo stack
        Assert.True(session.Undo());
        Assert.False(session.CanUndo);
    }

    [Fact]
    public void Session_AddTransformRemoveImage_UndoRedoAndZOrder()
    {
        var session = new BoardSessionService();
        var img1 = CreateImage(centerX: 100);
        var img2 = CreateImage(centerX: 200);
        var img3 = CreateImage(centerX: 300);

        session.AddImage(img1);
        session.AddImage(img2);
        session.AddImage(img3);
        Assert.Equal([img1.Id, img2.Id, img3.Id], session.CurrentPage.Images.Select(i => i.Id).ToArray());

        session.UpdateImageTransform(img2.Id, 500, 600, 800, 600, 30);
        var transformed = session.CurrentPage.Images[1];
        Assert.Equal(500, transformed.CenterX);
        Assert.Equal(600, transformed.CenterY);
        Assert.Equal(800, transformed.Width);
        Assert.Equal(600, transformed.Height);
        Assert.Equal(30, transformed.RotationDegrees);

        Assert.True(session.Undo());
        Assert.Equal(img2, session.CurrentPage.Images[1]);
        Assert.True(session.Redo());
        Assert.Equal(30, session.CurrentPage.Images[1].RotationDegrees);

        session.RemoveImage(img2.Id);
        Assert.Equal([img1.Id, img3.Id], session.CurrentPage.Images.Select(i => i.Id).ToArray());

        // Undo remove restores exact Z-order (middle index 1)
        Assert.True(session.Undo());
        Assert.Equal([img1.Id, img2.Id, img3.Id], session.CurrentPage.Images.Select(i => i.Id).ToArray());
        Assert.Equal(30, session.CurrentPage.Images[1].RotationDegrees);

        // Redo remove removes it again
        Assert.True(session.Redo());
        Assert.Equal([img1.Id, img3.Id], session.CurrentPage.Images.Select(i => i.Id).ToArray());
    }

    [Fact]
    public void Session_ClearCurrentPage_WithOnlyImages_ClearsAndRestoresAtomically()
    {
        var session = new BoardSessionService();
        var img = CreateImage();
        session.AddImage(img);
        Assert.Empty(session.CurrentPage.Strokes);
        Assert.Single(session.CurrentPage.Images);

        session.ClearCurrentPage();
        Assert.Empty(session.CurrentPage.Images);

        Assert.True(session.Undo());
        var restored = Assert.Single(session.CurrentPage.Images);
        Assert.Equal(img.Id, restored.Id);
    }

    [Fact]
    public void Session_ClearCurrentPage_WithStrokesAndImages_ClearsAndRestoresBothInSingleUndo()
    {
        var session = new BoardSessionService();
        var stroke = CreateStroke(15);
        var img1 = CreateImage(centerX: 111);
        var img2 = CreateImage(centerX: 222);

        session.AddStroke(stroke);
        session.AddImage(img1);
        session.AddImage(img2);

        session.ClearCurrentPage();
        Assert.Empty(session.CurrentPage.Strokes);
        Assert.Empty(session.CurrentPage.Images);

        Assert.True(session.Undo());
        var restoredStroke = Assert.Single(session.CurrentPage.Strokes);
        Assert.Equal(stroke.Id, restoredStroke.Id);
        Assert.Equal([img1.Id, img2.Id], session.CurrentPage.Images.Select(i => i.Id).ToArray());

        Assert.True(session.Redo());
        Assert.Empty(session.CurrentPage.Strokes);
        Assert.Empty(session.CurrentPage.Images);
    }

    [Fact]
    public void Session_ClearCurrentPageStrokes_PreservesImagesAndSupportsUndoRedo()
    {
        var session = new BoardSessionService();
        var stroke = CreateStroke(15);
        var img1 = CreateImage(centerX: 111);

        session.AddImage(img1);
        session.AddStroke(stroke);

        session.ClearCurrentPageStrokes();
        Assert.Empty(session.CurrentPage.Strokes);
        var preserved = Assert.Single(session.CurrentPage.Images);
        Assert.Equal(img1.Id, preserved.Id);

        Assert.True(session.Undo());
        Assert.Single(session.CurrentPage.Strokes);
        Assert.Single(session.CurrentPage.Images);

        Assert.True(session.Redo());
        Assert.Empty(session.CurrentPage.Strokes);
        Assert.Single(session.CurrentPage.Images);

        // Calling again when only images remain must be a no-op and not push an empty undo entry.
        session.ClearCurrentPageStrokes();
        Assert.Single(session.CurrentPage.Images);
        Assert.True(session.Undo());
        Assert.Single(session.CurrentPage.Strokes);
    }

    [Fact]
    public void Commands_AddRemoveUpdateImage_WorkDirectlyAndPreservePreExistingDuplicate()
    {
        var duplicateId = Guid.NewGuid();
        var existing = CreateImage(id: duplicateId, centerX: 50);
        var page = new BoardPage(Guid.NewGuid(), BoardBackground.White, images: [existing]);

        var duplicateAttempt = CreateImage(id: duplicateId, centerX: 999);
        var dupCmd = new AddImageCommand(page, duplicateAttempt);
        dupCmd.Execute();
        Assert.Single(page.Images);
        Assert.Equal(50, page.Images[0].CenterX);
        dupCmd.Undo();
        Assert.Single(page.Images);

        var added = CreateImage(centerX: 150);
        var addCmd = new AddImageCommand(page, added);
        addCmd.Execute();
        Assert.Equal(2, page.Images.Count);
        addCmd.Undo();
        Assert.Single(page.Images);
        addCmd.Execute();
        Assert.Equal(2, page.Images.Count);

        var missingUpdate = new UpdateImageTransformCommand(page, Guid.NewGuid(), 1, 2, 3, 4, 5);
        missingUpdate.Execute();
        missingUpdate.Undo();
        Assert.Equal(2, page.Images.Count);

        var missingRemove = new RemoveImageCommand(page, Guid.NewGuid());
        missingRemove.Execute();
        missingRemove.Undo();
        Assert.Equal(2, page.Images.Count);
    }

    [Fact]
    public void JsonDocumentSerializer_RoundTripsImagesAndSupportsLegacyFilesOmittingImages()
    {
        var serializer = new JsonDocumentSerializer();
        var pageId = Guid.NewGuid();
        var stroke = CreateStroke(12);
        var image1 = CreateImage(
            bytes: [1, 2, 3, 4, 5, 6],
            centerX: 640.5,
            centerY: 360.25,
            width: 800,
            height: 600,
            rotationDegrees: -22.5);
        var image2 = CreateImage(
            mediaType: "image/png",
            bytes: [137, 80, 78, 71],
            centerX: 120,
            centerY: 90,
            width: 240,
            height: 180,
            rotationDegrees: 90);

        var doc = new InkDocument([
            new BoardPage(pageId, BoardBackground.WarmYellow, [stroke], BoardPaperPattern.Ruled, [image1, image2])
        ]);

        var json = serializer.Serialize(doc);
        Assert.Contains("\"images\"", json);

        var roundTripped = serializer.Deserialize(json);
        var rp = Assert.Single(roundTripped.Pages);
        Assert.Single(rp.Strokes);
        Assert.Equal(2, rp.Images.Count);

        Assert.Equal(image1.Id, rp.Images[0].Id);
        Assert.Equal("image/jpeg", rp.Images[0].MediaType);
        Assert.Equal(image1.ImageBytes, rp.Images[0].ImageBytes);
        Assert.Equal(640.5, rp.Images[0].CenterX);
        Assert.Equal(360.25, rp.Images[0].CenterY);
        Assert.Equal(800, rp.Images[0].Width);
        Assert.Equal(600, rp.Images[0].Height);
        Assert.Equal(-22.5, rp.Images[0].RotationDegrees);

        Assert.Equal(image2.Id, rp.Images[1].Id);
        Assert.Equal("image/png", rp.Images[1].MediaType);
        Assert.Equal(image2.ImageBytes, rp.Images[1].ImageBytes);
        Assert.Equal(90, rp.Images[1].RotationDegrees);

        const string legacyJson = """
            {
              "schemaVersion": 1,
              "activePageIndex": 0,
              "pages": [
                {
                  "id": "11111111-1111-1111-1111-111111111111",
                  "background": "White",
                  "strokes": []
                }
              ]
            }
            """;

        var legacyDoc = serializer.Deserialize(legacyJson);
        var legacyPage = Assert.Single(legacyDoc.Pages);
        Assert.Empty(legacyPage.Images);
    }

    [Theory]
    [InlineData("""{ "schemaVersion": 1, "pages": [ { "id": "11111111-1111-1111-1111-111111111111", "background": "White", "strokes": [], "images": null } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "pages": [ { "id": "11111111-1111-1111-1111-111111111111", "background": "White", "strokes": [], "images": [ null ] } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "pages": [ { "id": "11111111-1111-1111-1111-111111111111", "background": "White", "strokes": [], "images": [ { "id": "00000000-0000-0000-0000-000000000000", "mediaType": "image/jpeg", "imageBytes": "AQID", "centerX": 10, "centerY": 20, "width": 100, "height": 100 } ] } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "pages": [ { "id": "11111111-1111-1111-1111-111111111111", "background": "White", "strokes": [], "images": [ { "id": "22222222-2222-2222-2222-222222222222", "imageBytes": "AQID", "centerX": 10, "centerY": 20, "width": 100, "height": 100 } ] } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "pages": [ { "id": "11111111-1111-1111-1111-111111111111", "background": "White", "strokes": [], "images": [ { "id": "22222222-2222-2222-2222-222222222222", "mediaType": "   ", "imageBytes": "AQID", "centerX": 10, "centerY": 20, "width": 100, "height": 100 } ] } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "pages": [ { "id": "11111111-1111-1111-1111-111111111111", "background": "White", "strokes": [], "images": [ { "id": "22222222-2222-2222-2222-222222222222", "mediaType": "image/jpeg", "imageBytes": "", "centerX": 10, "centerY": 20, "width": 100, "height": 100 } ] } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "pages": [ { "id": "11111111-1111-1111-1111-111111111111", "background": "White", "strokes": [], "images": [ { "id": "22222222-2222-2222-2222-222222222222", "mediaType": "image/jpeg", "imageBytes": "!!!not-base64!!!", "centerX": 10, "centerY": 20, "width": 100, "height": 100 } ] } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "pages": [ { "id": "11111111-1111-1111-1111-111111111111", "background": "White", "strokes": [], "images": [ { "id": "22222222-2222-2222-2222-222222222222", "mediaType": "image/jpeg", "imageBytes": "AQID", "centerX": 10, "centerY": 20, "width": 0, "height": 100 } ] } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "pages": [ { "id": "11111111-1111-1111-1111-111111111111", "background": "White", "strokes": [], "images": [ { "id": "22222222-2222-2222-2222-222222222222", "mediaType": "image/jpeg", "imageBytes": "AQID", "centerX": 10, "centerY": 20, "width": 100, "height": -1 } ] } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "pages": [ { "id": "11111111-1111-1111-1111-111111111111", "background": "White", "strokes": [], "images": [ { "id": "22222222-2222-2222-2222-222222222222", "mediaType": "image/jpeg", "imageBytes": "AQID", "centerX": 1e309, "centerY": 20, "width": 100, "height": 100 } ] } ] }""")]
    [InlineData("""{ "schemaVersion": 1, "pages": [ { "id": "11111111-1111-1111-1111-111111111111", "background": "White", "strokes": [], "images": [ { "id": "22222222-2222-2222-2222-222222222222", "mediaType": "image/jpeg", "imageBytes": "AQID", "centerX": 10, "centerY": 20, "width": 100, "height": 100, "rotationDegrees": "NaN" } ] } ] }""")]
    public void JsonDocumentSerializer_InvalidImagesPayload_ThrowsFormatException(string json)
    {
        var serializer = new JsonDocumentSerializer();
        Assert.Throws<FormatException>(() => serializer.Deserialize(json));
    }
}
