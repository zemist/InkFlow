using InkFlow.Core.Input;
using InkFlow.Core.Models;

namespace InkFlow.Core.Tests;

public class ContractSmokeTests
{
    [Fact]
    public void ColorRgba_HexRoundTrip_Works()
    {
        var red = ColorRgba.Red;
        var parsed = ColorRgba.FromHex(red.ToHex());
        Assert.Equal(red, parsed);
    }

    [Fact]
    public void InkDocument_DefaultsToSingleWhitePage()
    {
        var doc = new InkDocument();
        Assert.Equal(InkDocument.CurrentSchemaVersion, doc.SchemaVersion);
        Assert.Single(doc.Pages);
        Assert.Equal(0, doc.ActivePageIndex);
        Assert.Equal(BoardBackground.White, doc.Pages[0].Background);
    }

    [Fact]
    public void UniformWidthPolicy_ClampsMinimumThickness()
    {
        var policy = new UniformWidthPolicy();
        Assert.Equal(3.5, policy.ComputeWidth(3.5, new StrokePoint(0, 0), new StrokePoint(10, 10), TimeSpan.FromMilliseconds(16)));
        Assert.Equal(0.5, policy.ComputeWidth(0.0, new StrokePoint(0, 0), new StrokePoint(10, 10), TimeSpan.FromMilliseconds(16)));
    }
}
