using SkyRoof.Remote.Foundation.Signals;

internal static class ReplayRunControlProbe
{
    internal static void Run() => CheckAsync().GetAwaiter().GetResult();

    private static async Task CheckAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var control = new ReplayRunControl();
        control.Start();
        Check(control.State == ReplayRunState.Running);
        Check(control.Pause());
        Task blocked = control.WaitAsync(1, timeout.Token);
        Check(!blocked.IsCompleted);
        Check(control.Resume());
        await blocked.WaitAsync(timeout.Token);
        Check(control.Pause());
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(control.Token, timeout.Token);
        blocked = control.WaitAsync(2, linked.Token);
        Check(control.Cancel());
        try { await blocked.WaitAsync(timeout.Token); throw new InvalidDataException("Cancelled pause returned normally."); }
        catch (OperationCanceledException) when (control.Token.IsCancellationRequested) { }
        control.Finish(ReplayRunState.Cancelled);
        Check(control.State == ReplayRunState.Cancelled);
        Check(!control.Resume() && !control.TryBeginFinalize());

        using var paced = new ReplayRunControl(2);
        paced.Start();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await paced.WaitAsync(0.2, timeout.Token);
        Check(clock.Elapsed >= TimeSpan.FromMilliseconds(75));
        Check(paced.TryBeginFinalize());
        Check(paced.State == ReplayRunState.Finalizing);
        Check(!paced.Cancel() && !paced.Pause());
        paced.Finish(ReplayRunState.Completed);
        Check(paced.State == ReplayRunState.Completed);
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new InvalidDataException("Replay task lifecycle regression.");
    }
}
