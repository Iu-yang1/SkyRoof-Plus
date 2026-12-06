using System.IO;
using System.Linq;
using SkyRoof.SSTV;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class SstvExchangeOpacityTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(127)]
    [InlineData(255)]
    public void RoundTripKeepsOptionalOpacity(int? opacity)
    {
        var draft = Create(opacity);
        var restored = SstvExchange.Parse(draft.Serialize());
        Assert.Equal(opacity, restored.Template!.Layers[0].Opacity);
        Assert.Equal("#123456", restored.Template.Layers[0].Color);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(256)]
    public void RejectsInvalidOpacity(int opacity)
        => Assert.Throws<InvalidDataException>(() => Create(opacity).Serialize());

    private static SstvExchange Create(int? opacity)
    {
        var layers = Enumerable.Repeat(new SstvExchangeCaption("CQ", 4, 4, 6, "#123456", opacity), 8).ToArray();
        return new SstvExchange(1, "Test", new SstvExchangeTemplate("Martin 1", layers, "", false, false, null), null);
    }
}
