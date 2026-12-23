using System.Diagnostics;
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
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!condition()) await Task.Delay(25, deadline.Token);
    }
}
