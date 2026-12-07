using System;
using System.Drawing;
using System.Threading;
using VE3NEA.SkySSTV;

namespace SkyRoof.SSTV;

public sealed partial class SstvAudioReceiveSession
{
    private sealed partial class ReceivePipeline
    {
        private bool Current => Volatile.Read(ref owner.epoch) == version && !owner.disposed;

        private void OnReceiveState(string state)
        {
            if (Current) owner.PublishReceiveState(state);
        }

        private void OnSync(SstvSyncClockSnapshot snapshot)
        {
            if (Current) owner.PublishSync(snapshot);
        }

        private void OnSpectrum(float[] spectrum)
        {
            if (Current) owner.PublishSpectrum(spectrum);
        }

        private void OnRasterImage(Bitmap bitmap, string mode, bool final, double offset)
        {
            if (Current) owner.PublishRaster(bitmap, mode, final, offset);
            else bitmap.Dispose();
        }

        private void OnNativeOffset(double offset)
        {
            if (Current && owner.AutoVisEnabled)
                nativeCorrection = Math.Clamp((int)Math.Round(-offset), -500, 500);
        }

        private void OnStationIdentified(string call)
        {
            if (Current) owner.PublishFskId(call);
        }

        private void OnVis(SstvVisAfcLock detected)
        {
            if (!Current) return;
            SstvModeSpec? native = SstvModes.FromVisByte(detected.VisByte);
            if (native != null) MarkNativeHeader(recording, native, detected);
            if (native != null && owner.AutoVisEnabled)
            {
                nativeCorrection = Math.Clamp((int)Math.Round(-detected.OffsetHz), -500, 500);
                nativeSync.Begin(detected, native);
                Volatile.Write(ref owner.autoVisCorrectionHz, nativeCorrection);
            }
            else
            {
                nativeCorrection = 0;
                nativeSync.Disable();
            }
            owner.PublishVis(detected);
        }

        private void OnImage(SstvImageEvent evt)
        {
            if (evt.Final)
            {
                nativeSync.Disable();
                nativeCorrection = 0;
            }
            if (Current && !raster.IsDecoding && !raster.IsWaitingForSync && !raster.ManagedNative)
                owner.PublishImage(evt);
        }
    }

    private void PublishReceiveState(string state) => ReceiveStateChanged?.Invoke(state);
    private void PublishSync(SstvSyncClockSnapshot snapshot) => SyncClockUpdated?.Invoke(snapshot);
    private void PublishSpectrum(float[] spectrum) => SpectrumAvailable?.Invoke(spectrum);
    private void PublishFskId(string call) => FskStationIdentified?.Invoke(call);
    private void PublishVis(SstvVisAfcLock detected) => VisSynchronized?.Invoke(detected);
    private void PublishImage(SstvImageEvent evt) => ImageAvailable?.Invoke(evt);

    private void PublishRaster(Bitmap bitmap, string mode, bool final, double offset)
    {
        var handler = RasterImageAvailable;
        if (handler == null) bitmap.Dispose();
        else handler(bitmap, mode, final, offset);
    }
}
