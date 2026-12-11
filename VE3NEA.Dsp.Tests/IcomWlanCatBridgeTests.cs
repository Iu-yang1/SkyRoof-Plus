using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SkyRoof;
using Xunit;

namespace VE3NEA.Dsp.Tests;

// These tests drive a synchronous CAT client against asynchronous local pipe
// peers. Do not compete with unrelated CPU-bound DSP fixtures for continuations.
[CollectionDefinition("WlanCatBridge", DisableParallelization = true)]
public sealed class WlanCatBridgeCollection { }

[Collection("WlanCatBridge")]
public sealed class IcomWlanCatBridgeTests
{
    private static Task RunBlockingAsync(Action action, CancellationToken token) =>
        Task.Factory.StartNew(action, token, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    [Fact]
    public async Task CommandAndReplyUseOnePipeWithoutComPort()
    {
        string name = "SkyRoof-test-" + Guid.NewGuid().ToString("N");
        using var bridge = new IcomWlanCatBridge(name);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        byte[] request = [0xFE, 0xFE, 0xA4, 0xE0, 0x25, 0, 0xFD];
        byte[] reply = [0xFE, 0xFE, 0xE0, 0xA4, 0x25, 0, 0, 0, 8, 0x32, 4, 0xFD];
        var received = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task server = bridge.RunAsync((frame, _) =>
        {
            received.TrySetResult(frame);
            bridge.Offer(reply);
            return Task.CompletedTask;
        }, deadline.Token);
        var transport = new SkyCatWlanPipeTransport(name);
        try
        {
            await RunBlockingAsync(transport.Open, deadline.Token);
            Assert.True(transport.IsOpen);
            Assert.False(transport.EchoExpected);
            transport.Write(request, 0, request.Length);
            Assert.Equal(request, await received.Task.WaitAsync(deadline.Token));
            var actual = new byte[reply.Length];
            await RunBlockingAsync(() =>
            {
                for (int i = 0; i < actual.Length; i++)
                    actual[i] = (byte)transport.ReadByte();
            }, deadline.Token);
            Assert.Equal(reply, actual);
            transport.ReplyTimedOut();
            Assert.False(transport.IsOpen);
        }
        finally
        {
            transport.Close();
            deadline.Cancel();
            try { await server; }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
        }
    }

    [Fact]
    public async Task Ic705AfGainUsesTheExistingWlanPipeAndConfirmsHardwareReadback()
    {
        string name = "SkyRoof-test-" + Guid.NewGuid().ToString("N");
        using var bridge = new IcomWlanCatBridge(name);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        byte high = 0, low = 0;
        Task server = bridge.RunAsync((frame, _) =>
        {
            Assert.Equal(new byte[] { 0xFE, 0xFE, 0xA4, 0xE0, 0x14, 0x01 }, frame[..6]);
            if (frame.Length == 9)
            {
                high = frame[6]; low = frame[7];
                bridge.Offer([0xFE, 0xFE, 0xE0, 0xA4, 0xFB, 0xFD]);
            }
            else
            {
                Assert.Equal(7, frame.Length);
                bridge.Offer([0xFE, 0xFE, 0xE0, 0xA4, 0x14, 0x01, high, low, 0xFD]);
            }
            return Task.CompletedTask;
        }, deadline.Token);
        var transport = new SkyCatWlanPipeTransport(name);
        try
        {
            await RunBlockingAsync(transport.Open, deadline.Token);
            var interpreter = new skycatd.CommandInterpreter(
                new skycatd.Options { Model = "30850", RigFile = "WLAN" }, null, transport);
            await RunBlockingAsync(() =>
            {
                Assert.Equal("RPRT 0", interpreter.Execute("U AF_GAIN 128"));
                Assert.Equal("128", interpreter.Execute("U AF_GAIN_READ"));
                Assert.Equal("OK", skycatd.IcomSwitchCommands.Execute(interpreter.CommandSender, "SET AF_GAIN 0255"));
                Assert.Equal("VALUE 0255", skycatd.IcomSwitchCommands.Execute(interpreter.CommandSender, "GET AF_GAIN"));
                Assert.Equal("RPRT -1", interpreter.Execute("U AF_GAIN 256"));
            }, deadline.Token);
        }
        finally
        {
            transport.Close();
            deadline.Cancel();
            try { await server; }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
        }
    }
}
