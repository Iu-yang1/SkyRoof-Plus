using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SkyRoof;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class IcomWlanCatBridgeTests
{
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
            await Task.Run(transport.Open, deadline.Token);
            Assert.True(transport.IsOpen);
            Assert.False(transport.EchoExpected);
            transport.Write(request, 0, request.Length);
            Assert.Equal(request, await received.Task.WaitAsync(deadline.Token));
            var actual = new byte[reply.Length];
            await Task.Run(() =>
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
}
