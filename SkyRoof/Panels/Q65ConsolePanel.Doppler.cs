using SkyRoof.Orbit.Contracts;
using VE3NEA;

namespace SkyRoof;

internal sealed partial class Q65ConsolePanel
{
    private sealed record DopplerInput(string Local, double Height, string Peer, double Dial, double Af,
        int Period, bool Eme);
    private (DopplerInput Input, long Slot, CatControlEngine Engine)? lastRxPlan;
    private bool changingCat;

    private DopplerInput CaptureDoppler(double af) => new(
        Local: ctx.Settings.User.Square,
        Height: ctx.Settings.User.Altitude,
        Peer: dxGrid.Text.Trim(),
        Dial: (double)rfMHz.Value * 1e6,
        Af: af,
        Period: Geometry().Seconds,
        Eme: catDoppler.Checked);

    private void ChangeDoppler()
    {
        if (changingCat || closed) return;
        changingCat = true;
        try
        {
            lastRxPlan = null;
            if (!q65Cat.Checked) { ReleaseDoppler(); return; }
            if (!ctx.CatControl.TryAcquireQ65Cat(this))
                throw new InvalidOperationException("CAT is owned by another transmission or Q65 workspace.");
            if (ctx.CatControl.Rx == null && ctx.CatControl.Tx == null)
                throw new InvalidOperationException("Enable a CAT backend in station settings.");
            txStatus.Text = catDoppler.Checked ? "EME CAT: slot-centred correction" : "Q65 CAT: nominal dial";
        }
        catch (Exception ex)
        {
            q65Cat.Checked = catDoppler.Checked = false;
            ReleaseDoppler();
            txStatus.Text = ex.Message;
        }
        finally { changingCat = false; }
    }

    private void ReleaseDoppler()
    {
        lastRxPlan = null;
        if (ctx.CatControl.ReleaseQ65Cat(this))
            ctx.FrequencyControl.RestoreAfterQ65Cat();
    }

    private double CatOffset(double rf, bool transmit)
    {
        var settings = ctx.Settings.Transverter;
        if (!(transmit ? settings.TxCatOffsetEnabled : settings.RxCatOffsetEnabled)) return 0;
        var band = settings.GetCatBand(rf) ?? throw new InvalidOperationException("No matching CAT transverter band.");
        return band.LoOffset;
    }

    private static double RxRf(DopplerInput input, DateTimeOffset utc) =>
        input.Eme ? Q65Astronomy.RxDial(input.Dial, input.Af,
            Q65Astronomy.Predict(input.Local, input.Height, input.Peer, utc)) : input.Dial;

    private static double TxRf(DopplerInput input, DateTimeOffset utc) =>
        input.Eme ? Q65Astronomy.TxDial(input.Dial, input.Af,
            Q65Astronomy.Predict(input.Local, input.Height, input.Peer, utc)) : input.Dial;

    private async Task RefreshDopplerRxAsync()
    {
        if (closed || !q65Cat.Checked || !ctx.CatControl.OwnsQ65Cat(this) ||
            ctx.CatControl.Rx is not { } radio || radio.Ptt || radio.HasTimedAudioPttLease ||
            ctx.CatControl.Tx?.Ptt == true || ctx.CatControl.Tx?.HasTimedAudioPttLease == true) return;
        var input = CaptureDoppler((double)rxHz.Value);
        long slot = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / input.Period;
        if (lastRxPlan is { } last && last.Input == input && last.Slot == slot && ReferenceEquals(last.Engine, radio)) return;
        var center = DateTimeOffset.FromUnixTimeSeconds(slot * input.Period).AddSeconds(input.Period / 2.0);
        double rf = await Task.Run(() => RxRf(input, center));
        if (closed || !q65Cat.Checked || !ctx.CatControl.OwnsQ65Cat(this) ||
            !ReferenceEquals(ctx.CatControl.Rx, radio) || CaptureDoppler((double)rxHz.Value) != input ||
            DateTimeOffset.UtcNow.ToUnixTimeSeconds() / input.Period != slot || radio.Ptt ||
            ctx.CatControl.Tx?.Ptt == true || ctx.CatControl.Tx?.HasTimedAudioPttLease == true) return;
        double cat = rf - CatOffset(rf, false);
        radio.SetQ65RxFrequency(cat);
        lastRxPlan = (input, slot, radio);
    }

    private Func<DateTimeOffset, double>? CaptureTxDoppler(CatControlEngine radio, double af)
    {
        if (!q65Cat.Checked) return null;
        if (!ctx.CatControl.OwnsQ65Cat(this) || !radio.Q65FrequencyControl)
            throw new InvalidOperationException("Q65 CAT ownership changed.");
        var input = CaptureDoppler(af);
        if (input.Eme && !string.IsNullOrWhiteSpace(input.Peer))
            _ = GridSquare.ToGeoPoint(input.Peer);
        // Capture the configured LO on the UI thread; the EME calculation runs
        // on the TX worker at the actual emitted waveform midpoint.
        double lo = CatOffset(input.Dial, true);
        return utc => TxRf(input, utc) - lo;
    }
}
