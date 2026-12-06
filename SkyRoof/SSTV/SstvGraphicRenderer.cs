using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace SkyRoof.SSTV;

internal static class SstvGraphicRenderer
{
    internal static void Draw(Graphics g, Size canvas, IEnumerable<SstvGraphicLayer> layers)
    {
        foreach (var layer in layers)
        {
            var area = new RectangleF(canvas.Width * layer.X / 100, canvas.Height * layer.Y / 100,
                canvas.Width * layer.Width / 100, canvas.Height * layer.Height / 100);
            if (layer.Kind == "image") { DrawImage(g, area, layer); continue; }
            Color color = Color.FromArgb(layer.Opacity, ColorTranslator.FromHtml(layer.Color));
            using var brush = new SolidBrush(color);
            using var pen = new Pen(color, Math.Max(1, canvas.Width * layer.Stroke / 100));
            if (layer.Kind == "line") g.DrawLine(pen, area.Left, area.Top, area.Right, area.Bottom);
            else if (layer.Kind == "ellipse")
            {
                if (layer.Stroke == 0) g.FillEllipse(brush, area);
                else g.DrawEllipse(pen, area);
            }
            else if (layer.Stroke == 0) g.FillRectangle(brush, area);
            else g.DrawRectangle(pen, area.X, area.Y, area.Width, area.Height);
        }
    }

    private static void DrawImage(Graphics g, RectangleF area, SstvGraphicLayer layer)
    {
        using var stream = new MemoryStream(layer.Png ?? throw new InvalidDataException("SSTV image layer has no PNG data."));
        using var source = new Bitmap(stream);
        using var attributes = new ImageAttributes();
        if (layer.KeyColor is { } key)
        {
            Color c = ColorTranslator.FromHtml(key);
            int t = layer.KeyTolerance;
            attributes.SetColorKey(Color.FromArgb(Math.Max(0, c.R-t), Math.Max(0,c.G-t), Math.Max(0,c.B-t)),
                Color.FromArgb(Math.Min(255,c.R+t), Math.Min(255,c.G+t), Math.Min(255,c.B+t)));
        }
        attributes.SetColorMatrix(new ColorMatrix { Matrix33 = layer.Opacity / 255f });
        g.DrawImage(source, Rectangle.Round(area), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
    }

    internal static byte[] CapturePng(Image image)
    {
        using var scaled = SstvImageLibrary.ScaleForEditing(image, 320);
        using var stream = new MemoryStream();
        scaled.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }
}
