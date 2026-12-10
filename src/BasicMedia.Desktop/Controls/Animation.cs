using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace BasicMedia.Desktop.Controls;

/// <summary>The frames of an animated picture (a GIF), each with how long it shows.</summary>
public sealed record ImageAnimation(IReadOnlyList<BitmapSource> Frames, IReadOnlyList<TimeSpan> Delays)
{
    public long Bytes => Frames.Sum(f => (long)f.PixelWidth * f.PixelHeight * 4);
}

/// <summary>Shows frames in turn on the UI thread until stopped: an animation's own timing, or a fixed pace.</summary>
internal sealed class FramePlayer
{
    private readonly DispatcherTimer _timer;
    private readonly int _count;
    private readonly Func<int, TimeSpan> _delay;
    private readonly Action<int> _show;
    private int _at;

    /// <param name="first">How long before the first frame shows (zero: at once).</param>
    public FramePlayer(int count, Func<int, TimeSpan> delay, Action<int> show, TimeSpan first)
    {
        (_count, _delay, _show) = (count, delay, show);
        _at = -1;
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = first > TimeSpan.Zero ? first : TimeSpan.FromMilliseconds(1) };
        _timer.Tick += (_, _) =>
        {
            _at = (_at + 1) % _count;
            _timer.Interval = _delay(_at);
            _show(_at);
        };
        _timer.Start();
    }

    public static FramePlayer Play(ImageAnimation a, Action<BitmapSource> show) =>
        new(a.Frames.Count, i => a.Delays[i], i => show(a.Frames[i]), TimeSpan.Zero);

    public void Stop() => _timer.Stop();
}

/// <summary>
/// Decodes every frame of an animated GIF into whole pictures. A GIF stores each frame as a patch (an offset, a size,
/// see-through pixels) drawn over the frames before it, and says what to do with the patch afterwards (keep it, clear
/// it, or go back to the picture before it); this puts that together. Frames are kept at most the asked size, and the
/// whole animation within a memory budget (smaller frames when there are many).
/// </summary>
internal static class GifFrames
{
    private const long Budget = 96L << 20;
    private const int MaxFrames = 600;

    /// <summary>The frames (null: not a GIF, or a single frame). Same box rules as a still: cover it, or fit it.</summary>
    public static ImageAnimation? Decode(Stream stream, int w, int h, bool fit)
    {
        var dec = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        var n = Math.Min(dec.Frames.Count, MaxFrames);
        if (n < 2) return null;
        var sw = Read(dec.Metadata, "/logscrdesc/Width") ?? dec.Frames[0].PixelWidth;
        var sh = Read(dec.Metadata, "/logscrdesc/Height") ?? dec.Frames[0].PixelHeight;
        if (sw <= 0 || sh <= 0) return null;

        // the size kept: like a still in the same box, never above the GIF's own, and within the budget
        double bx = w > 0 ? (double)w / sw : double.MaxValue, by = h > 0 ? (double)h / sh : double.MaxValue;
        var scale = w <= 0 && h <= 0 ? 1 : fit ? Math.Min(bx, by) : Math.Max(w > 0 ? bx : 0, h > 0 ? by : 0);
        scale = Math.Min(Math.Min(1, scale), Math.Sqrt(Budget / (4.0 * sw * sh * n)));
        int ow = Math.Max(1, (int)Math.Round(sw * scale)), oh = Math.Max(1, (int)Math.Round(sh * scale));

        var canvas = new int[sw * sh]; // the whole picture so far, BGRA
        int[]? before = null;          // the picture before a frame that asks to be undone afterwards
        (int X, int Y, int W, int H, int Disposal)? last = null;
        var frames = new List<BitmapSource>(n);
        var delays = new List<TimeSpan>(n);
        for (var i = 0; i < n; i++)
        {
            if (last is { } p)
            {
                if (p.Disposal == 2) Clear(canvas, sw, sh, p.X, p.Y, p.W, p.H);
                else if (p.Disposal == 3 && before is not null) Array.Copy(before, canvas, canvas.Length);
            }
            var f = dec.Frames[i];
            var md = f.Metadata as BitmapMetadata;
            int x = Read(md, "/imgdesc/Left") ?? 0, y = Read(md, "/imgdesc/Top") ?? 0;
            var disposal = Read(md, "/grctlext/Disposal") ?? 0;
            var delay = Read(md, "/grctlext/Delay") ?? 0;
            if (disposal == 3)
            {
                before ??= new int[canvas.Length];
                Array.Copy(canvas, before, canvas.Length);
            }

            var patch = new FormatConvertedBitmap(f, PixelFormats.Bgra32, null, 0);
            int pw = patch.PixelWidth, ph = patch.PixelHeight;
            var px = new int[pw * ph];
            patch.CopyPixels(px, pw * 4, 0);
            for (var row = 0; row < ph; row++)
            {
                var cy = y + row;
                if (cy < 0 || cy >= sh) continue;
                for (var col = 0; col < pw; col++)
                {
                    var cx = x + col;
                    var v = px[row * pw + col];
                    if (cx >= 0 && cx < sw && (uint)v >> 24 != 0) canvas[cy * sw + cx] = v;
                }
            }
            last = (x, y, pw, ph, disposal);

            BitmapSource frame = BitmapSource.Create(sw, sh, 96, 96, PixelFormats.Bgra32, null, canvas, sw * 4);
            if (ow != sw || oh != sh)
            {
                var small = new int[ow * oh];
                new TransformedBitmap(frame, new ScaleTransform((double)ow / sw, (double)oh / sh)).CopyPixels(small, ow * 4, 0);
                frame = BitmapSource.Create(ow, oh, 96, 96, PixelFormats.Bgra32, null, small, ow * 4);
            }
            frame.Freeze();
            frames.Add(frame);
            // browsers show "no delay" frames for a tenth of a second; so do we
            delays.Add(TimeSpan.FromMilliseconds(delay < 2 ? 100 : delay * 10));
        }
        return new ImageAnimation(frames, delays);
    }

    private static void Clear(int[] canvas, int sw, int sh, int x, int y, int w, int h)
    {
        for (var row = Math.Max(0, y); row < Math.Min(sh, y + h); row++)
            Array.Clear(canvas, row * sw + Math.Max(0, x), Math.Max(0, Math.Min(sw, x + w) - Math.Max(0, x)));
    }

    private static int? Read(BitmapMetadata? md, string query)
    {
        try { return md?.GetQuery(query) is { } v ? Convert.ToInt32(v) : null; }
        catch { return null; }
    }
}
