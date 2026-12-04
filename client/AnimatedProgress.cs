using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AIBackup {
public sealed partial class AnimatedProgress : Control {
    static readonly Stopwatch clock = Stopwatch.StartNew();
    const double TransitionSeconds = .21;
    readonly Timer timer;
    Bitmap frame;
    Font ringFont;
    int value;
    double displayed, transitionFrom, transitionStart;
    bool running, indeterminate, transitioning;

    public bool SearchVisual { get; set; }
    public bool DialVisual { get; set; }
    public static double AnimationSeconds { get { return clock.Elapsed.TotalSeconds; } }

    public AnimatedProgress() {
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw |
                 ControlStyles.SupportsTransparentBackColor, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        AccessibleRole = AccessibleRole.ProgressBar;
        AccessibleName = "Прогресс копирования";
        BackColor = Color.Transparent;
        timer = new Timer { Interval = 25 };
        timer.Tick += delegate {
            Advance(AnimationSeconds);
            RefreshAnimation();
            Invalidate();
        };
    }

    public int Value {
        get { return value; }
        set {
            int next = Math.Max(0, Math.Min(100, value));
            if (this.value == next) return;
            double now = AnimationSeconds;
            Advance(now);
            this.value = next;
            // A reset starts a new operation from an empty rail.
            transitioning = next != 0 && running && !indeterminate && CanAnimate;
            if (transitioning) {
                transitionFrom = displayed;
                transitionStart = now;
            } else {
                displayed = next;
            }
            if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
            RefreshAnimation();
            Invalidate();
        }
    }

    public bool Indeterminate {
        get { return indeterminate; }
        set {
            if (indeterminate == value) return;
            indeterminate = value;
            SnapToValue();
            if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
            RefreshAnimation();
            Invalidate();
        }
    }

    public bool Running {
        get { return running; }
        set {
            if (running == value) return;
            running = value;
            if (!running) SnapToValue();
            RefreshAnimation();
            Invalidate();
        }
    }

    bool CanAnimate {
        get { return IsHandleCreated && Visible && Enabled && SystemInformation.IsMenuAnimationEnabled; }
    }

    void Advance(double now) {
        if (!transitioning) return;
        double elapsed = (now - transitionStart) / TransitionSeconds;
        if (elapsed >= 1) {
            SnapToValue();
            return;
        }
        double ease = 1 - Math.Pow(1 - elapsed, 3);
        displayed = transitionFrom + (value - transitionFrom) * ease;
    }

    void SnapToValue() {
        transitioning = false;
        displayed = value;
    }

    void RefreshAnimation() {
        if (timer == null || IsDisposed || Disposing) return;
        bool active = running && CanAnimate;
        if (!active) SnapToValue();
        timer.Enabled = active && (indeterminate || transitioning);
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); RefreshAnimation(); }
    protected override void OnHandleDestroyed(EventArgs e) {
        if (timer != null) timer.Stop();
        base.OnHandleDestroyed(e);
    }
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); RefreshAnimation(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); RefreshAnimation(); }
    protected override void Dispose(bool disposing) {
        if (disposing) {
            if (timer != null) timer.Dispose();
            if (frame != null) frame.Dispose();
            if (ringFont != null) ringFont.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);
        if (ClientSize.Width < 6 || ClientSize.Height < 4) return;
        if(DialVisual){DrawRing(e.Graphics);return;}
        if (frame == null || frame.Size != ClientSize) {
            if (frame != null) frame.Dispose();
            frame = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
        }
        DrawBar(e.Graphics, ClientRectangle, frame, displayed, indeterminate, running,
                running && CanAnimate ? AnimationSeconds : 0);
    }
    protected override void OnPaintBackground(PaintEventArgs e){
        if(DialVisual&&Parent!=null)MainForm.PaintBackdrop(this,e.Graphics);
        else base.OnPaintBackground(e);
    }

    void DrawRing(Graphics g){
        float diameter=Math.Min(Math.Min(ClientSize.Width,ClientSize.Height),126*g.DpiX/96f)*.80f;
        if(diameter<6)return;
        var circle=new RectangleF((Width-diameter)/2,(Height-diameter)/2,diameter,diameter);
        float width=diameter*.084f;
        float start=indeterminate&&running&&CanAnimate?(float)((AnimationSeconds*130)%360)-90:-90;
        float sweep=indeterminate?(running?86f:0f):(float)(displayed*3.6);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var track=new Pen(Slate.Track,width+1))g.DrawEllipse(track,circle);
        if(sweep>.01f){
            for(int i=5;i>=0;i--){
                using(var pen=new Pen(i==0?PaperRed:Color.FromArgb(15+(5-i)*8,redGlow),width*(1+i*.23f))){
                    pen.StartCap=pen.EndCap=LineCap.Round;
                    if(sweep>=359.99f)g.DrawEllipse(pen,circle);else g.DrawArc(pen,circle,start,sweep);
                }
            }
        }
        int pixels=Math.Max(9,(int)Math.Round(diameter*.265));
        if(ringFont==null||(int)ringFont.Size!=pixels){
            if(ringFont!=null)ringFont.Dispose();
            ringFont=ClientFonts.Heading(pixels,GraphicsUnit.Pixel);
        }
        string text=indeterminate?(running?"…":"—"):value+"%";
        TextRenderer.DrawText(g,text,ringFont,ClientRectangle,Slate.Ink,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding|TextFormatFlags.SingleLine);
    }

    sealed class ProgressAccessibility : ControlAccessibleObject {
        readonly AnimatedProgress owner;
        internal ProgressAccessibility(AnimatedProgress owner) : base(owner) { this.owner = owner; }
        public override string Value {
            get { return owner.Indeterminate ? "Процент пока неизвестен" : owner.Value + "%"; }
        }
    }
    protected override AccessibleObject CreateAccessibilityInstance() { return new ProgressAccessibility(this); }

    static readonly Color railTop = Color.FromArgb(58, 45, 37);
    static readonly Color railMiddle = Color.FromArgb(89, 73, 60);
    static readonly Color railBottom = Color.FromArgb(104, 88, 74);
    internal static readonly Color PaperRed = Color.FromArgb(233,68,59);
    static readonly Color redGlow=Color.FromArgb(243,107,90);
    static readonly Color[] diffuser=BuildDiffuser(PaperRed,redGlow);

    static double Unit(double t) { return Math.Max(0, Math.Min(1, t)); }
    static Color Mix(Color a, Color b, double t) {
        return Color.FromArgb((int)Math.Round(a.R + (b.R - a.R) * t),
                              (int)Math.Round(a.G + (b.G - a.G) * t),
                              (int)Math.Round(a.B + (b.B - a.B) * t));
    }
    static Color[] BuildDiffuser(Color core,Color halo) {
        var colors = new Color[513];
        for (int i = 0; i < colors.Length; i++) {
            double t = i / (double)(colors.Length - 1);
            double fade = t * t * (3 - 2 * t);
            int alpha = (int)Math.Round(255 * Math.Pow(1 - fade, 1.4));
            colors[i] = Color.FromArgb(alpha, Mix(core, halo, fade));
        }
        return colors;
    }
    // Distance from the centre segment of a capsule, sampled at pixel centres.
    static double Distance(double x, double dy, double start, double end) {
        double dx = Math.Max(0, Math.Max(start - x, x - end));
        return dx == 0 ? dy : Math.Sqrt(dx * dx + dy * dy);
    }
    static int Composite(Color light, double lightAlpha, Color rail, double railAlpha) {
        double baseAlpha = (1 - lightAlpha) * railAlpha;
        int a = (int)Math.Round(255 * (lightAlpha + baseAlpha));
        int r = (int)Math.Round(light.R * lightAlpha + rail.R * baseAlpha);
        int g = (int)Math.Round(light.G * lightAlpha + rail.G * baseAlpha);
        int b = (int)Math.Round(light.B * lightAlpha + rail.B * baseAlpha);
        return (a << 24) | (r << 16) | (g << 8) | b;
    }

    public static void PaintBar(Graphics g, Rectangle bounds, double percentage, bool indeterminate,
                                bool running, double timeSeconds) {
        if (bounds.Width < 6 || bounds.Height < 4) return;
        using (var image = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb))
            DrawBar(g, bounds, image, percentage, indeterminate, running, timeSeconds);
    }

    static void DrawBar(Graphics g, Rectangle bounds, Bitmap image, double percentage,
                        bool indeterminate, bool running, double timeSeconds) {
        double scale = Math.Min(g.DpiY / 96d, bounds.Height / 40d);
        double left = Math.Min(24 * scale, bounds.Width / 6d), right = bounds.Width - left;
        double length = indeterminate ? 0 : (right - left) * Unit(percentage / 100);
        double tip = left + length;
        double radius = Math.Min(6.8 * scale, length / 2), reach = 13 * scale;
        double railRadius = Math.Min(7.5 * scale, (right - left) / 2);
        double strength = Unit(length / (5 * scale));
        double pulse = indeterminate && running ? (16 + 10 * Math.Sin(timeSeconds * Math.PI / 1.8)) / 255 : 0;
        var row = new int[image.Width];
        var data = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.WriteOnly, image.PixelFormat);
        try {
            for (int y = 0; y < image.Height; y++) {
                double offsetY = y + .5 - image.Height / 2d, dy = Math.Abs(offsetY);
                double depth = Unit(offsetY / (2 * railRadius) + .5);
                Color rail = depth < .58 ? Mix(railTop, railMiddle, depth / .58)
                                         : Mix(railMiddle, railBottom, (depth - .58) / .42);
                if (pulse > 0) rail = Mix(rail, PaperRed, pulse);
                for (int x = 0; x < row.Length; x++) {
                    double px = x + .5;
                    double railAlpha = percentage >= 100 && !indeterminate ? 0 :
                        Unit(railRadius + .5 - Distance(px, dy, left + railRadius, right - railRadius));
                    Color light = Color.Transparent;
                    if (length > 0) {
                        // Dissolve the recess behind the filled part, including at its rounded tip.
                        railAlpha *= 1 - strength * Unit((tip + .8 * reach - px) / (3 * scale + .8 * reach));
                        double distance = Distance(px, dy, left + radius, tip - radius) - radius;
                        int index = (int)Math.Round(Unit(distance / reach) * (diffuser.Length - 1));
                        light = diffuser[index];
                    }
                    row[x] = Composite(light, strength * light.A / 255, rail, railAlpha);
                }
                Marshal.Copy(row, 0, IntPtr.Add(data.Scan0, y * data.Stride), row.Length);
            }
        } finally { image.UnlockBits(data); }
        g.DrawImage(image, bounds, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
    }
}
}
