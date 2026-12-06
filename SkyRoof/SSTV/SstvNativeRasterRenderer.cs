using System;
using System.Drawing;
using VE3NEA.SkySSTV;

namespace SkyRoof.SSTV;

internal sealed class SstvNativeRasterRenderer
{
    private double[]? previousY, previousCr;
    private int previousRow = -1;

    public void Render(Bitmap picture, SstvTxModeProfile mode, int line, float[] hz, SstvRxRasterOptions options = default)
    {
        var spec = SstvModes.Get(mode.Native ?? throw new ArgumentException("Native raster required."));
        double at = spec.SyncMs + spec.SyncPorchMs;
        double[] y = SstvOfflineRasterDecoder.Scan(hz, at, spec.ScanYMs, spec.Width, options: options);
        at += spec.ScanYMs;
        if (spec.Layout == SstvColorLayout.Pd)
        {
            double[] cr = SstvOfflineRasterDecoder.Scan(hz, at, spec.ScanChromaMs, spec.Width, options: options);
            at += spec.ScanChromaMs;
            double[] cb = SstvOfflineRasterDecoder.Scan(hz, at, spec.ScanChromaMs, spec.Width, options: options);
            at += spec.ScanChromaMs;
            double[] y2 = SstvOfflineRasterDecoder.Scan(hz, at, spec.ScanYMs, spec.Width, options: options);
            Paint(picture, 2 * line, y, cr, cb);
            Paint(picture, 2 * line + 1, y2, cr, cb);
        }
        else if (spec.Layout == SstvColorLayout.Robot72)
        {
            at += spec.SepMs + spec.SepPorchMs;
            double[] cr = SstvOfflineRasterDecoder.Scan(hz, at, spec.ScanChromaMs, spec.Width, options: options);
            at += spec.ScanChromaMs + spec.SepMs + spec.SepPorchMs;
            double[] cb = SstvOfflineRasterDecoder.Scan(hz, at, spec.ScanChromaMs, spec.Width, options: options);
            Paint(picture, line, y, cr, cb);
        }
        else if (spec.Layout == SstvColorLayout.Robot36)
            RenderRobot36(picture, line, hz, spec, y, options);
        else throw new NotSupportedException(spec.Layout.ToString());
    }

    private void RenderRobot36(Bitmap picture, int line, float[] hz, SstvModeSpec spec, double[] y, SstvRxRasterOptions options)
    {
        double at = spec.SyncMs + spec.SyncPorchMs + spec.ScanYMs;
        double separator = SstvOfflineRasterDecoder.Scan(hz, at, spec.SepMs, 1, options: options with { BlackOffsetHz = 0, WhiteOffsetHz = 0 })[0];
        double[] chroma = SstvOfflineRasterDecoder.Scan(hz,
            at + spec.SepMs + spec.SepPorchMs, spec.ScanChromaMs, spec.Width, options: options);
        double[] neutral = new double[spec.Width];
        Array.Fill(neutral, 128);
        if (separator < 128)
        {
            previousY = y;
            previousCr = chroma;
            previousRow = line;
            Paint(picture, line, y, chroma, neutral);
        }
        else
        {
            double[] cr = previousRow == line - 1 && previousCr != null ? previousCr : neutral;
            if (previousRow == line - 1 && previousY != null)
                Paint(picture, previousRow, previousY, cr, chroma);
            Paint(picture, line, y, cr, chroma);
            previousRow = -1;
            previousY = previousCr = null;
        }
    }

    private static void Paint(Bitmap picture, int row, double[] y, double[] cr, double[] cb)
    {
        if (row >= picture.Height) return;
        for (int x = 0; x < picture.Width; x++)
        {
            var (r, g, b) = YCrCb.ToRgb(y[x], cr[x], cb[x]);
            picture.SetPixel(x, row, Color.FromArgb(Level(r), Level(g), Level(b)));
        }
    }

    private static int Level(double value) => Math.Clamp((int)Math.Round(value), 0, 255);
}
