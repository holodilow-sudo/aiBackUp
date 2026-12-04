using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace AIBackup {
public sealed class BackupIconAnimation : IDisposable {
    const int FrameCount = 24;
    readonly Form form;
    readonly NotifyIcon tray;
    readonly Timer timer = new Timer { Interval = 100 };
    readonly Icon[] frames = new Icon[2 * FrameCount];
    int current = -1;
    bool active, disposed;

    public BackupIconAnimation(Form form, NotifyIcon tray) {
        this.form = form;
        this.tray = tray;
        ShowFrame(0);
        form.Disposed += FormDisposed;
        form.VisibleChanged += VisibilityChanged;
        timer.Tick += Tick;
    }

    public void SetActive(bool value) {
        if (disposed) return;
        active = value;
        bool visible = form.Visible || (tray != null && tray.Visible);
        timer.Enabled = active && visible;
        if (!timer.Enabled) ShowFrame(0);
    }

    void Tick(object sender, EventArgs e) {
        if (!active) return;
        ShowFrame((int)(AnimatedProgress.AnimationSeconds * 10 % FrameCount));
    }
    void VisibilityChanged(object sender, EventArgs e) { SetActive(active); }
    void FormDisposed(object sender, EventArgs e) { Dispose(); }

    internal void RefreshTheme() {
        if (!disposed) ShowFrame(current < 0 ? 0 : current % FrameCount);
    }

    void ShowFrame(int n) {
        int index = (Slate.Dark ? FrameCount : 0) + n;
        if (current == index) return;
        if (frames[index] == null) {
            // Clone the decoded icon to give the form/tray a stable HICON independent of the stream.
            using (var stream = new MemoryStream()) {
                WriteIcon(stream, n, new[] { 16, 24, 32, 48 });
                stream.Position = 0;
                using (var icon = new Icon(stream, SystemInformation.IconSize))
                    frames[index] = (Icon)icon.Clone();
            }
        }
        form.Icon = frames[index];
        if (tray != null) tray.Icon = frames[index];
        current = index;
    }

    public void Dispose() {
        if (disposed) return;
        disposed = true;
        timer.Dispose();
        form.Disposed -= FormDisposed;
        form.VisibleChanged -= VisibilityChanged;
        foreach (var icon in frames) if (icon != null) icon.Dispose();
    }

    // Both the Explorer icon and all animation frames use this same drawing.
    internal static void WriteIcon(Stream output, int frame, int[] sizes) {
        var images = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++) {
            using (var bitmap = Render(sizes[i], frame))
            using (var png = new MemoryStream()) {
                bitmap.Save(png, ImageFormat.Png);
                images[i] = png.ToArray();
            }
        }
        using (var writer = new BinaryWriter(output, System.Text.Encoding.UTF8, true)) {
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++) {
                writer.Write((byte)(sizes[i] % 256));
                writer.Write((byte)(sizes[i] % 256));
                writer.Write((byte)0);
                writer.Write((byte)0);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write(images[i].Length);
                writer.Write(offset);
                offset += images[i].Length;
            }
            foreach (var image in images) writer.Write(image);
        }
    }

    static Bitmap Render(int size, int frame) {
        using (var large = new Bitmap(size * 3, size * 3, PixelFormat.Format32bppPArgb)) {
            using (var g = Graphics.FromImage(large)) {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.ScaleTransform(large.Width / 64f, large.Height / 64f);
                var orbit = new RectangleF(6, 6, 52, 52);
                using (var grad = new LinearGradientBrush(new Rectangle(2, 2, 60, 60),
                    AnimatedProgress.PaperRed, Slate.CalendarSelectionText, 25f))
                using (var ring = new Pen(grad, 4.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) {
                    float end = -116 + frame * (360f / FrameCount);
                    g.DrawArc(ring, orbit, end - 286, 286);
                    // Local x points outwards; positive y follows the clockwise tangent.
                    var state = g.Save();
                    g.TranslateTransform(32, 32);
                    g.RotateTransform(end);
                    using (var tip = new SolidBrush(AnimatedProgress.PaperRed))
                        g.FillPolygon(tip, new[] { new PointF(19.7f,-2), new PointF(31.7f,-2), new PointF(26,6.1f) });
                    g.Restore(state);
                }
                using (var pins = new Pen(Slate.Muted, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) {
                    foreach (int pos in new[] { 26, 32, 38 }) {
                        g.DrawLine(pins, pos, 13, pos, 19);
                        g.DrawLine(pins, pos, 45, pos, 51);
                        g.DrawLine(pins, 13, pos, 19, pos);
                        g.DrawLine(pins, 45, pos, 51, pos);
                    }
                }
                using (var chip = new GraphicsPath())
                using (var body = new LinearGradientBrush(new Rectangle(17,17,30,30),
                    Slate.SecondaryKeyTop, Slate.SecondaryKeyBottom, 55f))
                using (var edge = new Pen(Slate.Muted, 1.4f)) {
                    chip.AddArc(16,16,9,9,180,90);
                    chip.AddArc(39,16,9,9,270,90);
                    chip.AddArc(39,39,9,9,0,90);
                    chip.AddArc(16,39,9,9,90,90);
                    chip.CloseFigure();
                    g.FillPath(body, chip);
                    g.DrawPath(edge, chip);
                }
                using (var ink = new Pen(Slate.Ink, 3.4f) { StartCap = LineCap.Round,
                    EndCap = LineCap.Round, LineJoin = LineJoin.Round }) {
                    g.DrawLines(ink, new[] { new PointF(22.5f,38.5f), new PointF(28,25), new PointF(33.5f,38.5f) });
                    g.DrawLine(ink, 25, 34, 31, 34);
                    g.DrawLine(ink, 39.5f, 25.5f, 39.5f, 38.5f);
                }
            }
            var result = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(result)) {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(large, new Rectangle(0, 0, size, size));
            }
            return result;
        }
    }
}
}
