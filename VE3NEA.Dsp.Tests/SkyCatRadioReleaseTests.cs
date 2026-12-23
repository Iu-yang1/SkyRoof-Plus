using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using Newtonsoft.Json;
using System.Net;
using System.Net.Sockets;
using System.Text;
using SkyRoof;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class SkyCatRadioReleaseTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void ReleaseDisablesBothClientsAndTheRealOwnerWithoutLosingProfile(bool rx, bool tx)
    {
        var settings = new CatSettings();
        settings.Embedded.Enabled = true;
        settings.Embedded.SerialPort = "COM22";
        settings.RxCat.Enabled = rx;
        settings.TxCat.Enabled = tx;
        settings.RequestRadioRelease();
        Assert.True(settings.RadioReleased);
        Assert.False(settings.RxCat.Enabled || settings.TxCat.Enabled || settings.Embedded.Enabled);
        Assert.Equal("COM22", settings.Embedded.SerialPort);
        settings.Embedded.Enabled = true; // operator can intentionally reconnect
        Assert.False(settings.RadioReleased);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    public void RestoresExactlyWhichRolesWereReleasedEvenAcrossRestart(bool rx, bool tx, bool worker)
    {
        var cat = new CatSettings();
        cat.RxCat.Enabled = rx; cat.TxCat.Enabled = tx; cat.Embedded.Enabled = worker;
        for (int i = 0; i < 2; i++)
        {
            cat.RequestRadioRelease(); cat.RequestRadioRelease();
            cat = JsonConvert.DeserializeObject<CatSettings>(JsonConvert.SerializeObject(cat))
                ?? throw new InvalidOperationException("Missing saved CAT settings");
            Assert.True(cat.RadioReleased);
            Assert.True(cat.TryRestoreRadioRoles());
            Assert.False(cat.TryRestoreRadioRoles());
            Assert.Equal(rx, cat.RxCat.Enabled);
            Assert.Equal(tx, cat.TxCat.Enabled);
            Assert.Equal(worker, cat.Embedded.Enabled);
        }
    }

    [Fact]
    public void NoSnapshotCannotGuessRolesOrStartAnUnconfiguredWorker()
    {
        var cat = new CatSettings();
        Assert.False(cat.TryRestoreRadioRoles());
        cat.RadioReleaseRequested = true; // old on-disk format
        Assert.False(cat.TryRestoreRadioRoles());
        Assert.False(cat.TryRestoreLegacyWorkerOnly());
        cat.Embedded.SerialPort = "COM22";
        Assert.True(cat.CanOfferLegacyWorkerRestore);
        Assert.False(cat.TryRestoreRadioRoles()); // needs explicit worker-only consent
        Assert.True(cat.TryRestoreLegacyWorkerOnly());
        Assert.Equal(CatRadioRoles.Embedded, cat.ActiveRoles);
    }

    [Fact]
    public void StatusGlyphAndLabelUseCatStylesAndShareBothClickTargets()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var bar = new StatusStrip();
                using var glyphFont = new Font("Webdings", 9);
                using var textFont = new Font("Segoe UI", 10);
                var glyph = new ToolStripStatusLabel("n") { Font = glyphFont, Margin = new Padding(4) };
                var caption = new ToolStripStatusLabel("RX CAT") { Font = textFont, TextAlign = ContentAlignment.MiddleLeft };
                bar.Items.Add(glyph); bar.Items.Add(caption);
                int clicks = 0;
                var (led, text) = MainForm.InsertSkyCatIndicator(bar, glyph, caption,
                    (_, _) => clicks++, (_, _) => { }, (_, _) => { });
                Assert.Equal(glyph.Text, led.Text);
                Assert.Equal(glyph.Font, led.Font);
                Assert.Equal(glyph.Margin, led.Margin);
                Assert.Equal(caption.Font, text.Font);
                Assert.Equal(caption.TextAlign, text.TextAlign);
                Assert.Equal(caption.ForeColor, text.ForeColor);
                Assert.Equal("SkyCAT", text.Text);
                Assert.Same(led, bar.Items[0]); Assert.Same(text, bar.Items[1]);
                led.PerformClick(); text.PerformClick();
                Assert.Equal(2, clicks);
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        Assert.Null(error);
    }

    [Fact]
    public async Task ReleaseTerminatesAnActualListenerAndResistsStaleRestarts()
    {
        // Simulate only the child protocol and TCP ownership; no rig or serial
        // port is touched. The real host manages the pipe, process and shutdown.
        using var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        int port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        using var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        int spectrum = ((IPEndPoint)other.LocalEndpoint).Port;
        other.Stop(); reservation.Stop();
        int launches = 0, restarts = 0;
        var settings = new CatSettings();
        var cat = settings.Embedded;
        cat.Enabled = true; cat.SerialPort = "SIM";
        cat.CatPort = port; cat.SpectrumPort = spectrum;
        cat.CwEnabled = cat.SwitchEnabled = cat.WsjtXEnabled = false;
        using var host = new EmbeddedSkyCatHost(start =>
        {
            Interlocked.Increment(ref launches);
            string script = $$"""
                $ErrorActionPreference='Stop'
                $tcp=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, {{port}})
                $tcp.Start()
                $pipe=[IO.Pipes.NamedPipeClientStream]::new('.', '{{start.ArgumentList[1]}}', [IO.Pipes.PipeDirection]::InOut)
                try {
                  $pipe.Connect(3000); $pipe.WriteByte(82); $pipe.Flush()
                  if ($pipe.ReadByte() -ne 83) { exit 2 }
                  Start-Sleep -Milliseconds 500
                } finally { $tcp.Stop(); $pipe.Dispose() }
                """;
            var sim = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            sim.ArgumentList.Add("-NoProfile"); sim.ArgumentList.Add("-NonInteractive");
            sim.ArgumentList.Add("-EncodedCommand");
            sim.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
            return Process.Start(sim);
        });
        host.ReapplyRequested += (_, _) => Interlocked.Increment(ref restarts);
        host.Apply(cat);
        await WaitFor(() => host.State == EmbeddedSkyCatHost.WorkerState.Ready);
        Assert.False(EmbeddedSkyCatHost.PortAvailable(port));
        settings.RequestRadioRelease();
        host.Apply(cat);
        Assert.Equal(EmbeddedSkyCatHost.WorkerState.Stopping, host.State);
        // A quick enable followed by a second release cancels the queued
        // reconnect, and polling settings must not open a second listener.
        cat.Enabled = true; host.Apply(cat);
        settings.RequestRadioRelease(); host.Apply(cat);
        await WaitFor(() => host.State == EmbeddedSkyCatHost.WorkerState.Off);
        using var nextOwner = new TcpListener(IPAddress.Loopback, port);
        nextOwner.Start();
        host.Apply(cat);
        Assert.Equal(1, launches);
        Assert.Equal(0, Volatile.Read(ref restarts));
        Assert.True(settings.TryRestoreRadioRoles());
        host.Apply(cat); // foreign owner still has the port: must not report ready
        Assert.Equal(EmbeddedSkyCatHost.WorkerState.Off, host.State);
        Assert.Equal(1, launches);
        nextOwner.Stop();
        host.AllowOperatorRetry(); host.Apply(cat);
        await WaitFor(() => host.IsRunning);
        Assert.Equal(2, launches);
        Assert.False(settings.TxCat.Enabled || settings.RxCat.Enabled);
        settings.RequestRadioRelease(); host.Apply(cat);
        // The second click is accepted immediately, but must not create a
        // second owner before the first child has actually exited.
        Assert.True(host.QueueReapplyWhileStopping(true));
        Assert.True(host.QueueReapplyWhileStopping(false));
        Assert.True(host.QueueReapplyWhileStopping(true));
        Assert.Equal(2, launches);
        await WaitFor(() => Volatile.Read(ref restarts) == 1);
        Assert.True(EmbeddedSkyCatHost.PortAvailable(port));
        Assert.True(settings.TryRestoreRadioRoles());
        host.Apply(cat);
        await WaitFor(() => host.IsRunning);
        Assert.Equal(3, launches);
        settings.RequestRadioRelease(); host.Apply(cat);
        await WaitFor(() => host.State == EmbeddedSkyCatHost.WorkerState.Off);
        Assert.True(EmbeddedSkyCatHost.PortAvailable(port));
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!condition()) await Task.Delay(25, deadline.Token);
    }
}
