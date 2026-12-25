using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using TunnelTree.App.Models;

namespace TunnelTree.App.Services;

/// <summary>Status badges over the existing application icon. Generated in memory for tray use.</summary>
internal static class TrayIconFactory
{
    private static readonly Uri LogoUri = new("avares://TunnelTree.App/Assets/avalonia-logo.ico");

    public static WindowIcon Create(TrayStatusKind status)
    {
        using var logo = new Bitmap(AssetLoader.Open(LogoUri));
        var bitmap = new RenderTargetBitmap(new PixelSize(32, 32), new Vector(96, 96));
        using (var context = bitmap.CreateDrawingContext())
        {
            context.DrawImage(logo, new Rect(logo.Size), new Rect(0, 0, 32, 32));
            context.DrawEllipse(new SolidColorBrush(ColorOf(status)), new Pen(Brushes.White, 1), new Point(24, 24), 7, 7);
        }
        using var png = new MemoryStream();
        bitmap.Save(png, PngBitmapEncoderOptions.Default);
        bitmap.Dispose();
        png.Position = 0;
        using var ico = new MemoryStream(WrapPngAsIco(png.ToArray(), 32));
        return new WindowIcon(ico);
    }

    private static Color ColorOf(TrayStatusKind status) => status switch
    {
        TrayStatusKind.Running => Color.Parse("#2E7D32"),
        TrayStatusKind.Transition => Color.Parse("#F9A825"),
        TrayStatusKind.Error => Color.Parse("#C62828"),
        _ => Color.Parse("#757575")
    };

    // Windows tray icons require ICO. A PNG-compressed 32x32 image is valid on modern Windows.
    internal static byte[] WrapPngAsIco(byte[] png, int size)
    {
        using var stream = new MemoryStream(22 + png.Length);
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        writer.Write((byte)(size >= 256 ? 0 : size));
        writer.Write((byte)(size >= 256 ? 0 : size));
        writer.Write((byte)0);
        writer.Write((byte)0);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(png.Length);
        writer.Write(22);
        writer.Write(png);
        writer.Flush();
        return stream.ToArray();
    }
}
