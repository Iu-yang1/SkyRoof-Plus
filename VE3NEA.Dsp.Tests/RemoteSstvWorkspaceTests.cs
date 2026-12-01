using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using SkyRoof;
using SkyRoof.Remote.Ipc;
using SkyRoof.RemoteDesktop;
using SkyRoof.SSTV;
using Xunit;

namespace VE3NEA.Dsp.Tests;

[Collection("BilingualUiAcceptance")]
public sealed class RemoteSstvWorkspaceTests
{
    [Fact]
    public void StationModeUsesOriginalFourTabEditorWithoutHardware()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var client = new StationIpcClient("skyroof-sstv-ui-" + Guid.NewGuid().ToString("N"));
                using var panel = new SstvConsolePanel(client, "K1ABC", "FN42", "RS-44");
                var tabs = panel.Controls.OfType<TabControl>().Single();
                Assert.Equal(4, tabs.TabPages.Count);
                Assert.Equal(43, Field<ComboBox>(panel, "modeBox").Items.Count);
                Assert.Equal("Station AF", Field<ComboBox>(panel, "rxSourceBox").SelectedItem);
                Assert.Equal("Station TX", Field<ComboBox>(panel, "txOutputBox").SelectedItem?.ToString());
                Assert.Equal("K1ABC", Field<TextBox>(panel, "myCallInput").Text);
                Assert.Equal("FN42", Field<TextBox>(panel, "stationGrid").Text);
                Assert.False(Field<Button>(panel, "txSendButton").Enabled);
                Assert.IsType<RemoteSstvTransmitSession>(Field<ISstvTransmitSession>(panel, "transmitSession"));
                using var image = new Bitmap(160, 120);
                var setImage = panel.GetType().GetMethod("SetTxImage", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new InvalidOperationException("Missing image editor.");
                setImage.Invoke(panel, [new Bitmap(image)]);
                Field<ComboBox>(panel, "templateBox").SelectedItem = "QSL 卡片";
                Field<TextBox>(panel, "overlayText").Text = "{MYGRID} {SAT}";
                Assert.NotNull(Field<PictureBox>(panel, "txPicture").Image);
                Assert.True(Field<Button>(panel, "txSendButton").Enabled);
                Assert.False(Field<ISstvTransmitSession>(panel, "transmitSession").IsSending);
            }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        if (failure is not null) throw new InvalidOperationException("Remote SSTV UI failed", failure);
    }

    [Fact]
    public void StationSstvAdifRoundTripPreservesIdentityAndPictureMetadata()
    {
        var record = new QsoRecord
        {
            Id = Guid.NewGuid().ToString("N"), UtcMilliseconds = 1780000000123,
            Call = "K1ABC", StationCall = "N0XYZ", MyGrid = "FN42", Mode = "SSTV",
            Satellite = "RS-44", Propagation = "SAT", Band = RemoteSstvQso.BandFor(145960000),
            TxHz = 145960000, RxHz = 435640000, Notes = "picture exchange"
        };
        record.ExtraAdifFields["APP_SKYROOF_SSTV_MODE"] = "Robot 36";
        record.ExtraAdifFields["APP_SKYROOF_SSTV_PICTURE"] = "receive.png";
        record.ExtraAdifFields["QTH"] = "Boston";
        var restored = Assert.Single(StationAdif.Parse(RemoteSstvQso.ExportAdif([record]), ""));
        Assert.Equal(record, restored);
        Assert.Equal("Robot 36", RemoteSstvQso.ToImageRecord(restored).SstvMode);
        Assert.Equal("receive.png", RemoteSstvQso.ToImageRecord(restored).PictureFile);
    }

    private static T Field<T>(SstvConsolePanel panel, string name) =>
        (T)(panel.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(panel)
            ?? throw new InvalidOperationException("Missing field " + name));
}
