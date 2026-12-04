using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AIBackup {
public sealed partial class MainForm {
    sealed class GlassThemeButton:Button {
        readonly Timer motion=new Timer{Interval=16};
        readonly ContextMenuStrip options=new ContextMenuStrip{Padding=Padding.Empty};
        readonly Label caption;
        readonly TrackBar slider;
        readonly Panel panel;
        const double SlideSeconds = .53;
        double position,from,to,start;
        float stretch,initialStretch;
        internal GlassThemeButton(Action<bool> choose,int transparency,Action<int> preview,Func<int,int> save){
            Name="themeSwitch";AccessibleName="Сменить тему";
            FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;Cursor=Cursors.Hand;
            SetStyle(ControlStyles.UserPaint|ControlStyles.Opaque|ControlStyles.AllPaintingInWmPaint|
                ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
            Click+=(s,e)=>choose(!Slate.Dark);
            motion.Tick+=(s,e)=>{Advance();Invalidate();};
            position=from=to=Slate.Dark?1:0;
            caption=new Label{TextAlign=ContentAlignment.MiddleLeft,Dock=DockStyle.Top,AutoSize=false,
                Height=25,Text="Прозрачность  "+transparency+"%"};
            slider=new TrackBar{Name="transparency",AccessibleName="Прозрачность окна",Minimum=0,Maximum=Settings.MaxTransparency,
                Value=transparency,LargeChange=5,SmallChange=1,Dock=DockStyle.Fill,AutoSize=false,TickStyle=TickStyle.None};
            panel=new Panel{Padding=new Padding(9,2,9,2),Size=new Size(190,59),Font=ClientFonts.Body(10)};
            panel.Controls.Add(slider);panel.Controls.Add(caption);
            options.ShowImageMargin=false;options.ShowCheckMargin=false;
            var host=new ToolStripControlHost(panel){Margin=Padding.Empty,Padding=Padding.Empty,AutoSize=false,Size=panel.Size};
            options.Items.Add(host);ContextMenuStrip=options;
            options.Opening+=(s,e)=>{
                float scale=DeviceDpi/96f;
                host.Size=new Size((int)Math.Round(190*scale),(int)Math.Round(59*scale));
                caption.Height=(int)Math.Round(25*scale);
            };
            options.Opened+=(s,e)=>slider.Focus();
            Action commit=()=>{int saved=save(slider.Value);if(saved!=slider.Value)slider.Value=saved;};
            slider.ValueChanged+=(s,e)=>{
                caption.Text="Прозрачность  "+slider.Value+"%";preview(slider.Value);
                if(!slider.Capture)commit();
            };
            slider.MouseCaptureChanged+=(s,e)=>{if(!slider.Capture&&!Disposing&&!IsDisposed)commit();};
            SyncTheme();
        }
        internal void SyncTheme(){
            panel.BackColor=slider.BackColor=options.BackColor=Slate.Face;
            caption.ForeColor=Slate.Ink;
            AccessibleDescription=(Slate.Dark?"Тёмная":"Светлая")+" тема. Правый щелчок или стрелка вниз — прозрачность.";
            double target=Slate.Dark?1:0;
            if(target!=to){
                if(motion.Enabled)Advance();
                from=position;to=target;initialStretch=stretch;start=AnimatedProgress.AnimationSeconds;
                if(SystemInformation.IsMenuAnimationEnabled&&Visible)motion.Start();
                else{position=target;stretch=0;motion.Stop();}
            }
            Invalidate();
        }
        static double Ease(double t){
            t=Math.Min(1,Math.Max(0,t));return t*t*(3-2*t);
        }
        void Advance(){
            double t=Math.Min(1,(AnimatedProgress.AnimationSeconds-start)/SlideSeconds);
            if(t>=1){position=to;stretch=0;motion.Stop();return;}
            double travel=Ease(t);
            position=from+(to-from)*travel;
            double settle=Math.Sin(Math.PI*Math.Max(0,(t-.65)/.35));
            stretch=(float)(initialStretch*(1-travel)+Math.Abs(to-from)*(5.2*Math.Sin(Math.PI*t)-3.8*settle));
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys key){
            if(key==Keys.Down||key==(Keys.Shift|Keys.F10)||key==Keys.Apps){
                options.Show(this,new Point(Width,Height),ToolStripDropDownDirection.BelowLeft);return true;
            }
            return base.ProcessCmdKey(ref msg,key);
        }
        static void DrawSymbol(Graphics g,bool sun,double opacity,float angle,Color ink){
            if(opacity<.008)return;
            var state=g.Save();
            g.TranslateTransform(sun?31:97,32);
            g.RotateTransform(angle);
            float size=(float)(.62+.38*opacity);
            g.ScaleTransform(size,size);
            using(var pen=new Pen(Color.FromArgb((int)Math.Round(255*opacity),ink),2.2f)){
                pen.StartCap=pen.EndCap=LineCap.Round;
                pen.LineJoin=LineJoin.Round;
                if(sun){
                    g.DrawEllipse(pen,-6.1f,-6.1f,12.2f,12.2f);
                    float tip=(float)(9.1+2.8*opacity);
                    for(int i=0;i<8;i++){
                        double angleRad=i*Math.PI/4;
                        float x=(float)Math.Cos(angleRad),y=(float)Math.Sin(angleRad);
                        g.DrawLine(pen,9*x,9*y,tip*x,tip*y);
                    }
                }else{
                    using(var path=new GraphicsPath()){
                        path.AddBezier(3.6f,-10,-8.4f,-11.5f,-12.2f,-.2f,-6.4f,6.5f);
                        path.AddBezier(-6.4f,6.5f,-2.1f,11.7f,6.6f,10.9f,10,4.2f);
                        path.AddBezier(10,4.2f,2.4f,5.5f,-3.1f,-3.2f,3.6f,-10);
                        path.CloseFigure();g.DrawPath(pen,path);
                    }
                }
            }
            g.Restore(state);
        }
        static void DrawThumb(Graphics g,float x,float stretch,Brush fill){
            float rx=24+stretch,ry=24-Math.Max(stretch,0)*.38f;
            if(Math.Abs(rx-ry)<.01f){
                g.FillEllipse(fill,x-rx,32-ry,2*rx,2*ry);return;
            }
            using(var path=new GraphicsPath()){
                float diameter=2*Math.Min(rx,ry);
                if(rx>ry){
                    path.AddArc(x-rx,32-ry,diameter,diameter,90,180);
                    path.AddArc(x+rx-diameter,32-ry,diameter,diameter,270,180);
                }else{
                    path.AddArc(x-rx,32-ry,diameter,diameter,180,180);
                    path.AddArc(x-rx,32+ry-diameter,diameter,diameter,0,180);
                }
                path.CloseFigure();g.FillPath(fill,path);
            }
        }
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;PaintBackdrop(this,g);g.SmoothingMode=SmoothingMode.AntiAlias;
            float inset=4*g.DpiX/96f;
            float scale=Math.Min((Width-2*inset)/128,(Height-2*inset)/64);
            if(scale<=0)return;
            var state=g.Save();
            g.TranslateTransform((Width-128*scale)/2,(Height-64*scale)/2);
            g.ScaleTransform(scale,scale);
            bool highContrast=SystemInformation.HighContrast;
            Color track=highContrast?SystemColors.Window:Blend(AnimatedProgress.PaperRed,Color.Black,(float)position);
            Color ink=highContrast?SystemColors.WindowText:Color.White;
            using(var shape=Rounded(new Rectangle(1,1,126,62),31))
            using(var fill=new SolidBrush(track)){
                g.FillPath(fill,shape);
                if(highContrast)using(var rim=new Pen(ink,2))g.DrawPath(rim,shape);
            }
            double day=1-position;
            double sun=Ease((day-.35)/.65),moon=Ease((.65-day)/.65);
            DrawSymbol(g,true,sun,(float)((1-sun)*24),ink);
            DrawSymbol(g,false,moon,(float)(-day*24),ink);
            using(var thumb=new SolidBrush(ink))DrawThumb(g,(float)(31+66*day),stretch,thumb);
            g.Restore(state);
            if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-1,-1),Slate.Ink,Slate.Shell);
        }
        protected override void Dispose(bool disposing){if(disposing){motion.Dispose();options.Dispose();}base.Dispose(disposing);}
    }
}
}
