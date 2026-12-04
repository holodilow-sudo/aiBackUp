using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AIBackup {
public sealed partial class MainForm {
    // Shared aliases are also used by the storage, speed-test and recovery views.
    static Color Navy {get{return Slate.Shell;}}
    static Color Ocean {get{return Slate.Face;}}
    static Color Ice {get{return Slate.Ink;}}
    static Color Muted {get{return Slate.Muted;}}
    static Color Success {get{return Slate.Good;}}
    static Color Warning {get{return Slate.Error;}}
    static Color Edge {get{return Slate.Rule;}}
    static readonly TextFormatFlags DrawFlags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding
        | TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping;
    static readonly Font SectionFont = ClientFonts.Heading(17), CardFont = ClientFonts.Heading(13),
        SmallIcon = new Font("Segoe MDL2 Assets",11), IconFont = new Font("Segoe MDL2 Assets",17);

    static GraphicsPath Rounded(Rectangle rect, int radius = 14) {
        var path = new GraphicsPath();
        int diameter = Math.Min(2*radius, Math.Min(rect.Width, rect.Height));
        if(diameter < 1) return path;
        path.AddArc(rect.Left,rect.Top,diameter,diameter,180,90);
        path.AddArc(rect.Right-diameter,rect.Top,diameter,diameter,270,90);
        path.AddArc(rect.Right-diameter,rect.Bottom-diameter,diameter,diameter,0,90);
        path.AddArc(rect.Left,rect.Bottom-diameter,diameter,diameter,90,90);
        path.CloseFigure();
        return path;
    }
    static int Px(Graphics g, int logical) {
        return (int)Math.Round(logical * g.DpiX / 96f, MidpointRounding.AwayFromZero);
    }
    static Color Blend(Color a, Color b, float t) {
        return Color.FromArgb((int)(a.A+(b.A-a.A)*t),(int)(a.R+(b.R-a.R)*t),
            (int)(a.G+(b.G-a.G)*t),(int)(a.B+(b.B-a.B)*t));
    }
    static void PaintShell(Graphics g, Rectangle bounds) {
        if(bounds.Width < 1 || bounds.Height < 1) return;
        // The native caption is a single colour across its width. Continue that
        // colour through the client header before shading the rest of the shell.
        int headerHeight=Math.Min(bounds.Height,Px(g,48));
        using(var fill=new SolidBrush(Slate.ShellLight))
            g.FillRectangle(fill,bounds.X,bounds.Y,bounds.Width,headerHeight);
        if(headerHeight==bounds.Height)return;
        var body=new Rectangle(bounds.X,bounds.Y+headerHeight,bounds.Width,bounds.Height-headerHeight);
        using(var shade=new LinearGradientBrush(body,Slate.ShellLight,Navy,LinearGradientMode.Vertical))
            g.FillRectangle(shade,body);
    }
    internal static void PaintBackdrop(Control control, Graphics g) {
        // Transparent ButtonBase painting can ask WM_PRINT to reprint siblings.
        // Instead, draw only the enclosing shell and card in local coordinates.
        Rectangle shell=control.ClientRectangle;
        var card=control as DashboardCard;
        Point cardOrigin=Point.Empty;
        Point origin=Point.Empty;
        for(Control part=control;part.Parent!=null;part=part.Parent) {
            origin.Offset(-part.Left,-part.Top);
            var parent=part.Parent;
            var area=new Rectangle(origin,parent.ClientSize);
            if(card==null&&parent is DashboardCard){card=(DashboardCard)parent;cardOrigin=origin;}
            if(parent is BlueSurface || parent is Form){shell=area;break;}
        }
        var state=g.Save();
        g.SetClip(control.ClientRectangle,CombineMode.Intersect);
        if(card==null)PaintShell(g,shell);
        else card.DrawMaterial(g,cardOrigin,shell.Y-cardOrigin.Y,shell.Height);
        g.Restore(state);
    }
    static void PaintFolderGlyph(Graphics g, Rectangle slot,Color ink) {
        float scale=Math.Min(Px(g,20),Math.Min(slot.Width,slot.Height))/24f;
        if(scale<=0)return;
        float left=slot.Left+(slot.Width-24*scale)/2f;
        float top=slot.Top+(slot.Height-24*scale)/2f;
        using(var path=new GraphicsPath())
        using(var transform=new Matrix(scale,0,0,scale,left,top))
        using(var pen=new Pen(ink,1.65f*scale){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round}) {
            path.AddLine(3,8,3,6);
            path.AddBezier(3,6,3,4.8f,3.8f,4,5,4);
            path.AddLine(5,4,10,4);path.AddLine(10,4,12.2f,7);path.AddLine(12.2f,7,19,7);
            path.AddBezier(19,7,20.3f,7,21,7.8f,21,9);
            path.AddLine(21,9,21,17.5f);path.AddBezier(21,17.5f,21,18.7f,20.1f,19.5f,19,19.5f);
            path.AddLine(19,19.5f,5,19.5f);path.AddBezier(5,19.5f,3.8f,19.5f,3,18.7f,3,17.5f);
            path.CloseFigure();path.StartFigure();path.AddLine(3,10,21,10);
            path.Transform(transform);g.SmoothingMode=SmoothingMode.AntiAlias;g.DrawPath(pen,path);
        }
    }

    // Keep the blur and cast shadow inside the control, including at the
    // edges of a table-layout cell. The light source is above and to the left.
    static void PaintCard(Graphics g,Rectangle bounds) {
        int side=Px(g,5), bottomPad=Px(g,7), radius=Px(g,20);
        var face=new Rectangle(bounds.X+side,bounds.Y+side,bounds.Width-2*side-1,bounds.Height-side-bottomPad-1);
        if(face.Width < 2 || face.Height < 2) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        const int shadowDepth=8;
        for(int layer=shadowDepth; layer>=1; layer--) {
            float fade = layer/(float)shadowDepth;
            int spread = Px(g,(layer+1)/3);
            var shadow = Rectangle.Inflate(face,spread,spread);
            shadow.Offset(Px(g,layer/5),Px(g,Math.Max(1,layer*2/3)));
            int opacity=(int)((1-fade)*42+4);
            using(var shape=Rounded(shadow,radius+spread))
            using(var brush=new SolidBrush(Color.FromArgb(opacity,Slate.Dark?Color.Black:Color.FromArgb(15,23,29))))
                g.FillPath(brush,shape);
        }
        var material=Ocean;
        var top=Blend(material,Slate.FaceLight,.95f);
        var bottom=Blend(material,Color.Black,.05f);
        using(var outline=Rounded(face,radius))
        using(var fill=new LinearGradientBrush(face,top,bottom,52f))
        using(var bevel=new LinearGradientBrush(face,
            Blend(material,Color.White,Slate.Dark ? 0.03f : 0.75f),
            Blend(material,Color.Black,Slate.Dark ? 0.17f : 0.31f),55f))
        using(var edge=new Pen(bevel,Math.Max(1f,g.DpiX/96f))) {
            fill.InterpolationColors=new ColorBlend {
                Positions=new[]{0f,.56f,1f}, Colors=new[]{top,material,bottom}
            };
            g.FillPath(fill,outline);
            g.DrawPath(edge,outline);
        }
    }

    sealed class HoverFade : IDisposable {
        readonly Timer timer = new Timer{Interval=16};
        readonly Control owner;
        float from,to;
        double start;
        public float Value { get; private set; }
        public HoverFade(Control owner) {
            this.owner=owner;
            timer.Tick+=(s,e)=>{
                float t=(float)Math.Min(1,(AnimatedProgress.AnimationSeconds-start)/.205);
                Value=from+(to-from)*t*t*(3-2*t);
                owner.Invalidate();
                if(t>=1)timer.Stop();
            };
        }
        public void Set(bool over) {
            float next=over?1:0;
            if(!SystemInformation.IsMenuAnimationEnabled){
                timer.Stop();Value=to=next;owner.Invalidate();return;
            }
            if(to==next)return;
            from=Value;to=next;start=AnimatedProgress.AnimationSeconds;timer.Start();
        }
        public void Dispose(){timer.Dispose();}
    }
    sealed class DashboardCard : Panel {
        Bitmap material;
        bool materialDark;
        int shellOffset,shellHeight;
        float materialDpi;
        public DashboardCard() {
            DoubleBuffered=true;
            ResizeRedraw=true;
            BackColor=Navy;
            Dock=DockStyle.Fill; Padding=new Padding(24,19,24,19); Margin=Padding.Empty;
        }
        internal void DrawMaterial(Graphics g,Point origin,int offset,int height) {
            if(Width<=0||Height<=0)return;
            if(material==null||material.Size!=ClientSize||materialDark!=Slate.Dark||materialDpi!=g.DpiX||
                    shellOffset!=offset||shellHeight!=height){
                if(material!=null)material.Dispose();
                material=new Bitmap(ClientSize.Width,ClientSize.Height,System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                material.SetResolution(g.DpiX,g.DpiY);
                using(var background=Graphics.FromImage(material)){
                    PaintShell(background,new Rectangle(0,offset,Width,height));
                    PaintCard(background,ClientRectangle);
                }
                materialDark=Slate.Dark;materialDpi=g.DpiX;shellOffset=offset;shellHeight=height;
            }
            g.DrawImageUnscaled(material,origin);
        }
        protected override void OnPaintBackground(PaintEventArgs e){PaintBackdrop(this,e.Graphics);}
        protected override void Dispose(bool disposing){
            if(disposing&&material!=null){material.Dispose();material=null;}base.Dispose(disposing);
        }
    }
    static Label CardHeading(string title,string symbol) {
        var label=Caption(title,CardFont);
        label.Dock=DockStyle.Top;label.Height=32;label.Padding=new Padding(30,0,0,0);
        label.Paint+=(s,e)=>{
            int size=Px(e.Graphics,20);
            var rect=new Rectangle(0,(label.Height-size)/2,size,size);
            TextRenderer.DrawText(e.Graphics,symbol,SmallIcon,rect,Muted,
                DrawFlags|TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
        };
        return label;
    }
    readonly List<Button> navButtons=new List<Button>();
    readonly List<Control> sections=new List<Control>();
    Panel rail,deck;
    class CapsuleButton : Button {
        readonly HoverFade fade;
        bool primary,pointerInside;
        protected bool Highlighted {get{return Enabled&&(pointerInside||(Focused&&ShowFocusCues));}}
        string glyph="";
        protected bool pressed;
        public bool Primary {
            get {return primary;}
            set {if(primary!=value){primary=value;Invalidate();}}
        }
        public string Glyph {
            get {return glyph;}
            set {glyph=value??"";Invalidate();}
        }
        public CapsuleButton() {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw,true);
            fade=new HoverFade(this);
            FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
            UseVisualStyleBackColor=false;BackColor=Navy;ForeColor=Ice;
            Cursor=Cursors.Hand;
        }
        public override Size GetPreferredSize(Size proposedSize) {
            var preferred=base.GetPreferredSize(proposedSize);
            // The base button accounts for its text and font/DPI. Reserve room
            // for the capsule ends, icon and shadow.
            float scale=DeviceDpi/96f;
            int pad=(int)Math.Ceiling(16*scale);
            int height=Math.Max(preferred.Height,Font.Height+pad+2);
            int icon=String.IsNullOrEmpty(glyph)?0:Font.Height+4;
            return new Size(preferred.Width+pad+icon,height);
        }
        protected Rectangle PaintButton(Graphics g) {
            PaintBackdrop(this,g);
            bool large=Height>=Px(g,72);
            int side=Px(g,large?11:7),top=Px(g,large?8:5),bottom=Px(g,large?13:9);
            var face=new Rectangle(side,top,Width-2*side-1,Height-top-bottom-1);
            if(face.Width<2||face.Height<2)return Rectangle.Empty;
            bool down=Enabled&&pressed;
            float hover=fade.Value, scale=g.DpiX/96f;
            int radius=(Math.Min(face.Width,face.Height)+1)/2;
            g.SmoothingMode=SmoothingMode.AntiAlias;

            // The contact shadow stays on the panel as the face and its label move.
            float centerY=face.Bottom+(down?0:2+hover)*scale;
            float halfWidth=face.Width*(down?.39f:.46f-.025f*hover);
            float halfHeight=Math.Min(scale*(down?4:7+2*hover),Height-centerY-1);
            var shadow=new RectangleF(face.Left+face.Width/2f-halfWidth,centerY-halfHeight,2*halfWidth,2*halfHeight);
            using(var oval=new GraphicsPath()){
                oval.AddEllipse(shadow);
                using(var shade=new PathGradientBrush(oval)){
                    int shadowAlpha=Slate.Dark?222:162;
                    shade.CenterColor=Color.FromArgb(Enabled?shadowAlpha:75+(int)((shadowAlpha-75)*hover),Color.Black);
                    shade.SurroundColors=new[]{Color.FromArgb(0,Color.Black)};
                    shade.FocusScales=new PointF(.26f,.12f);
                    g.FillPath(shade,oval);
                }
            }
            float offset=(down?1f:-3f*hover)*scale;
            var state=g.Save();
            g.TranslateTransform(0,offset);
            Color cap=Primary?Slate.KeyTop:Slate.SecondaryKeyTop;
            Color foot=Primary?Slate.KeyBottom:Slate.SecondaryKeyBottom;
            if(!Enabled&&!(Primary&&this is ActionTile)){cap=Blend(cap,Navy,.32f);foot=Blend(foot,Navy,.32f);}
            var lip=face;lip.Offset(0,Px(g,1));
            using(var basePath=Rounded(lip,radius))
            using(var edge=new SolidBrush(Blend(foot,Color.Black,.18f)))
            using(var outline=Rounded(face,radius))
            using(var fill=new LinearGradientBrush(face,cap,foot,65f)){
                g.FillPath(edge,basePath);g.FillPath(fill,outline);
            }
            if(Focused && ShowFocusCues) {
                var focus=Rectangle.Inflate(face,-Px(g,3),-Px(g,3));
                if(focus.Width>1 && focus.Height>1) {
                    using(var outline=Rounded(focus,Math.Max(2,radius-Px(g,3))))
                    using(var pen=new Pen(InkColor,Math.Max(1.25f,g.DpiX/76.8f)))
                        g.DrawPath(pen,outline);
                }
            }
            g.Restore(state);
            face.Offset(0,(int)Math.Round(offset));
            return face;
        }
        protected Color InkColor {get{return Primary&&!Slate.Dark?Color.FromArgb(253,251,245):Enabled?Ice:Muted;}}
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;
            Rectangle face=PaintButton(g);
            var flags=DrawFlags|TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter
                |TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis;
            var textRect=Rectangle.Inflate(face,-Px(g,4),0);
            if(textRect.Width<=1 || textRect.Height<=1)return;
            if(!String.IsNullOrEmpty(Glyph)) {
                if(String.IsNullOrEmpty(Text)) {
                    if(Glyph=="\uE8B7")PaintFolderGlyph(g,face,InkColor);
                    else TextRenderer.DrawText(g,Glyph,SmallIcon,face,InkColor,flags);
                    return;
                }
                int icon=Px(g,18),gap=Px(g,5);
                int textWidth=Math.Min(TextRenderer.MeasureText(g,Text,Font,Size.Empty,DrawFlags).Width,
                    Math.Max(1,textRect.Width-icon-gap));
                int left=textRect.Left+Math.Max(0,(textRect.Width-icon-gap-textWidth)/2);
                var iconRect=new Rectangle(left,face.Top,icon,face.Height);
                if(Glyph=="\uE8B7")PaintFolderGlyph(g,iconRect,InkColor);
                else TextRenderer.DrawText(g,Glyph,SmallIcon,iconRect,InkColor,flags);
                textRect.X=left+icon+gap;textRect.Width=textWidth;
            }
            TextRenderer.DrawText(g,Text,Font,textRect,InkColor,flags);
        }
        void UpdateLift(){fade.Set(Highlighted);}
        internal void HoverWhileDisabled(bool over){if(!Enabled)fade.Set(over);}
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);pointerInside=true;UpdateLift();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);pointerInside=false;UpdateLift();}
        protected override void OnGotFocus(EventArgs e){base.OnGotFocus(e);UpdateLift();}
        protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);pressed=false;UpdateLift();}
        protected override void OnMouseDown(MouseEventArgs e){
            base.OnMouseDown(e);if(e.Button==MouseButtons.Left){pressed=true;Invalidate();}
        }
        protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);pressed=false;Invalidate();}
        protected override void OnMouseCaptureChanged(EventArgs e){base.OnMouseCaptureChanged(e);pressed=false;Invalidate();}
        protected override void OnKeyDown(KeyEventArgs e){
            base.OnKeyDown(e);if(e.KeyCode==Keys.Space){pressed=true;Invalidate();}
        }
        protected override void OnKeyUp(KeyEventArgs e){
            base.OnKeyUp(e);if(e.KeyCode==Keys.Space){pressed=false;Invalidate();}
        }
        protected override void OnEnabledChanged(EventArgs e){base.OnEnabledChanged(e);pressed=false;UpdateLift();Invalidate();}
        protected override void Dispose(bool disposing){if(disposing)fade.Dispose();base.Dispose(disposing);}
    }
    sealed class ActionTile : CapsuleButton {
        readonly string symbol,subtitle;
        string message="";
        public string Message {
            get{return message;}
            set{
                if(message==value)return;
                message=value;
                AccessibleDescription=String.IsNullOrEmpty(value)?subtitle:value;
                Invalidate();
            }
        }
        public ActionTile(string title,string description,string symbol) {
            Text=AccessibleName=title;AccessibleDescription=description;
            subtitle=description;this.symbol=symbol;
            Dock=DockStyle.Fill;Margin=Padding.Empty;
        }
        static void PaintUploadArrow(Graphics g,Rectangle circle,Color ink){
            float cx=circle.Left+circle.Width/2f,cy=circle.Top+circle.Height/2f;
            float scale=circle.Width/45f,halfWidth=6.5f*scale,halfHeight=10f*scale;
            float tip=cy-6f*scale;
            using(var pen=new Pen(ink,1.5f*scale){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round}){
                g.DrawLine(pen,cx-halfWidth,cy-halfHeight,cx+halfWidth,cy-halfHeight);
                g.DrawLine(pen,cx,tip,cx,cy+halfHeight);
                g.DrawLines(pen,new[]{new PointF(cx-halfWidth,tip+halfWidth),new PointF(cx,tip),new PointF(cx+halfWidth,tip+halfWidth)});
            }
        }
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;var face=PaintButton(g);
            if(face.Width<Px(g,68)||face.Height<Px(g,32))return;
            int icon=Px(g,45), gap=Px(g,13), inset=Px(g,16);
            var flags=DrawFlags|TextFormatFlags.WordBreak|TextFormatFlags.EndEllipsis;
            if(Primary)flags|=TextFormatFlags.HorizontalCenter;
            int maxWidth=Math.Max(1,face.Width-icon-gap-2*inset);
            int textWidth=Math.Min(maxWidth,Math.Max(
                TextRenderer.MeasureText(g,Text,CardFont,Size.Empty,DrawFlags).Width,
                TextRenderer.MeasureText(g,subtitle,Font,Size.Empty,DrawFlags).Width));
            if(!String.IsNullOrEmpty(message))textWidth=maxWidth;
            int left=face.Left+(face.Width-icon-gap-textWidth)/2;
            Rectangle circle=new Rectangle(left, face.Top+(face.Height-icon)/2,icon,icon);
            using(var fill=new SolidBrush(Color.FromArgb(24,Slate.Core)))
            using(var rim=new Pen(Primary?Color.FromArgb(55,255,255,255):Slate.Rule)) {
                g.FillEllipse(fill,circle);g.DrawEllipse(rim,circle);
            }
            Color disabledInk=Color.FromArgb(177,181,181);
            Color iconInk=Primary?(Enabled?Slate.Core:disabledInk):Muted;
            if(symbol=="\uE898")PaintUploadArrow(g,circle,iconInk);
            else TextRenderer.DrawText(g,symbol,IconFont,circle,iconInk,
                    DrawFlags|TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);

            int heading=TextRenderer.MeasureText(g,Text,CardFont,new Size(textWidth,face.Height),flags).Height;
            int detail=TextRenderer.MeasureText(g,subtitle,Font,new Size(textWidth,face.Height),flags).Height;
            int spacing=Px(g,2);
            int errH=String.IsNullOrEmpty(message)?0:Math.Min(Font.Height*2,
                Math.Max(Font.Height,face.Height-heading-detail-Px(g,14)));
            int y=Math.Max(face.Top+Px(g,4),face.Top+(face.Height-heading-detail-spacing-errH)/2);
            int x=circle.Right+gap;
            TextRenderer.DrawText(g,Text,CardFont,new Rectangle(x,y,textWidth,heading),Primary&&!Enabled?disabledInk:InkColor,flags);
            y+=heading+spacing;
            TextRenderer.DrawText(g,subtitle,Font,new Rectangle(x,y,textWidth,detail),
                Primary?(!Enabled?disabledInk:Slate.Dark?Color.FromArgb(222,222,222):Color.FromArgb(224,225,218)):Muted,flags);
            if(errH>0)TextRenderer.DrawText(g,message,Font,new Rectangle(x,y+detail,textWidth,errH),
                Primary?Color.FromArgb(255,224,174):Warning,flags);
        }
    }
    static readonly Font NavFont=ClientFonts.Body(8.5f);
    class ClientDialog : Form {
        public ClientDialog() {
            SuspendLayout();
            FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=false;MinimizeBox=false;
            SizeGripStyle=SizeGripStyle.Hide;
            AutoScaleDimensions=new SizeF(96f,96f);AutoScaleMode=AutoScaleMode.Dpi;
            Font=ClientFonts.Body(10);BackColor=Navy;ForeColor=Ice;DoubleBuffered=true;
        }
        protected override void OnHandleCreated(EventArgs e) {
            base.OnHandleCreated(e);ThemeCaption(Handle);
        }
        protected override void OnPaintBackground(PaintEventArgs e) {
            PaintShell(e.Graphics,ClientRectangle);
        }
        protected override void OnLoad(EventArgs e) {
            if(Owner!=null)Icon=Owner.Icon;
            var client=Owner as MainForm;
            if(client!=null)Opacity=1-client.settings.TransparencyPercent/100d;
            ApplyTheme(this);
            ResumeLayout(true);
            base.OnLoad(e);
        }
        static bool HasOwnBackground(Control c) {
            return System.ComponentModel.TypeDescriptor.GetProperties(c)["BackColor"].ShouldSerializeValue(c);
        }
        static void ApplyTheme(Control parent) {
            foreach(Control c in parent.Controls) {
                var button=c as Button;
                if(button!=null) {
                    if(!(button is CapsuleButton))SkinButton(button,Ocean);
                } else if(c is TextBoxBase||c is ListView||c is ListBox||c is ComboBox||c is NumericUpDown) {
                    if(!HasOwnBackground(c)) c.BackColor=Slate.FaceLight;
                    if(c.ForeColor==SystemColors.WindowText) c.ForeColor=Ice;
                } else if(c is Panel||c is Label||c is CheckBox||c is GroupBox) {
                    if(!HasOwnBackground(c))c.BackColor=Color.Transparent;
                    if(c.ForeColor==SystemColors.ControlText)c.ForeColor=Ice;
                    if(c.HasChildren)ApplyTheme(c);
                }
            }
        }
    }
    sealed class BlueSurface : Panel {
        public BlueSurface(){DoubleBuffered=true;BackColor=Navy;}
        protected override CreateParams CreateParams{
            get{var p=base.CreateParams;p.ExStyle|=0x02000000;return p;} // Composite child windows into a single frame.
        }
        protected override void OnPaintBackground(PaintEventArgs e){PaintShell(e.Graphics,ClientRectangle);}
    }
    static Label Caption(string text,Font font) {
        return new Label {Text=text,Font=font,ForeColor=Ice,BackColor=Color.Transparent,
            Dock=DockStyle.Fill,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft};
    }
    static void SkinButton(Button button,Color color) {
        button.FlatStyle=FlatStyle.Flat;button.FlatAppearance.BorderSize=1;
        button.UseVisualStyleBackColor=false;button.BackColor=color;button.ForeColor=Ice;
        button.FlatAppearance.BorderColor=Edge;
        button.FlatAppearance.MouseDownBackColor=Navy;
        button.FlatAppearance.MouseOverBackColor=Blend(Ocean,Slate.Glow,.25f);
        button.Cursor=Cursors.Hand;
    }
    void BuildShell(){
        BackColor=Navy;
        deck=new Panel {Dock=DockStyle.Fill,BackColor=Ocean};
        rail=new Panel {Dock=DockStyle.Left,Width=115,BackColor=Navy};
        Controls.Add(deck);Controls.Add(rail);
        var brand=Caption(Program.DisplayName,CardFont);
        brand.Dock=DockStyle.Top;brand.TextAlign=ContentAlignment.MiddleCenter;brand.Height=40;rail.Controls.Add(brand);
    }
    void AddSection(string label,string glyph,Control section,Action action){
        int index=navButtons.Count;
        var button=new Button {Text=label,Font=NavFont,AccessibleName=label,Location=new Point(0,40+index*78),Size=new Size(rail.Width,78),
            TextAlign=ContentAlignment.BottomCenter,Padding=new Padding(0,0,0,8),TabIndex=index};
        SkinButton(button,Navy);button.Paint+=(s,e)=>TextRenderer.DrawText(e.Graphics,glyph,IconFont,
            new Rectangle(0,8,button.Width,36),button.ForeColor,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
        button.Click+=(s,e)=>{if(section!=null)SelectPage(index);if(action!=null)action();};
        navButtons.Add(button);sections.Add(section);rail.Controls.Add(button);button.BringToFront();
        if(section!=null){section.Dock=DockStyle.Fill;section.Visible=false;deck.Controls.Add(section);}
    }
    void SelectPage(int index){
        for(int i=0;i<navButtons.Count;i++){
            navButtons[i].BackColor=i==index?Ocean:Navy;
            if(sections[i]!=null)sections[i].Visible=i==index;
        }
    }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);
    static void ThemeCaption(IntPtr window,bool frameless=false) {
        if(SystemInformation.HighContrast)return;
        int light=Slate.Dark?1:0;
        if(DwmSetWindowAttribute(window,20,ref light,sizeof(int))!=0)
            DwmSetWindowAttribute(window,19,ref light,sizeof(int));
        // Windows 11 paints the rounded edge of the native frame.
        int corners=2, shell=ColorTranslator.ToWin32(Slate.ShellLight), ink=ColorTranslator.ToWin32(Ice),
            border=frameless?-2:ColorTranslator.ToWin32(Edge);
        DwmSetWindowAttribute(window,33,ref corners,sizeof(int));
        DwmSetWindowAttribute(window,34,ref border,sizeof(int));
        DwmSetWindowAttribute(window,35,ref shell,sizeof(int));
        DwmSetWindowAttribute(window,36,ref ink,sizeof(int));
    }
    protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);ThemeCaption(Handle,true);}
    BlueSurface Page(Control body) {
        BackColor=Navy;ForeColor=Ice;
        var page=new BlueSurface{Padding=new Padding(20,12,20,20)};
        body.Dock=DockStyle.Fill;page.Controls.Add(body);return page;
    }
}
}
