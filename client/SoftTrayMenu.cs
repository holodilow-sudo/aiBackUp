using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AIBackup {
public sealed partial class MainForm {
    sealed class SoftTrayMenu:ContextMenuStrip {
        readonly TrayWashRenderer wash;
        readonly ToolStripSystemRenderer highContrast=new ToolStripSystemRenderer();
        readonly Timer timer=new Timer{Interval=16};
        internal SoftTrayMenu(){
            wash=new TrayWashRenderer(this);
            SyncTheme();
            timer.Tick+=(s,e)=>{timer.Stop();Invalidate();};
            SetStyle(ControlStyles.OptimizedDoubleBuffer,true);
        }
        internal void NextFrame(){if(!timer.Enabled&&Visible)timer.Start();}
        internal void SyncTheme(){
            Renderer=SystemInformation.HighContrast?(ToolStripRenderer)highContrast:wash;
            BackColor=SystemInformation.HighContrast?SystemColors.Menu:(Slate.Dark?Slate.Shell:Slate.Face);
            ForeColor=SystemInformation.HighContrast?SystemColors.MenuText:Slate.Ink;
            Invalidate(true);
        }
        protected override void OnOpening(CancelEventArgs e){
            SyncTheme();
            base.OnOpening(e);
        }
        protected override void OnOpened(EventArgs e){
            var old=Region;
            if(!SystemInformation.HighContrast){
                using(var shape=Rounded(ClientRectangle,(int)Math.Round(8*DeviceDpi/96f)))Region=new Region(shape);
            }else Region=null;
            if(old!=null)old.Dispose();
            base.OnOpened(e);
        }
        protected override void OnClosed(ToolStripDropDownClosedEventArgs e){
            timer.Stop();wash.Reset();base.OnClosed(e);
        }
        protected override void Dispose(bool disposing){if(disposing)timer.Dispose();base.Dispose(disposing);}
    }

    sealed class TrayWashRenderer:ToolStripProfessionalRenderer {
        sealed class Fade {
            public float From,To,Value;
            public double Start;
        }
        readonly SoftTrayMenu menu;
        readonly Dictionary<ToolStripItem,Fade> fades=new Dictionary<ToolStripItem,Fade>();
        internal TrayWashRenderer(SoftTrayMenu owner){menu=owner;RoundedEdges=false;}
        internal void Reset(){fades.Clear();}
        float Amount(ToolStripItem item){
            float next=item.Selected&&item.Enabled?1:0;
            if(!SystemInformation.IsMenuAnimationEnabled)return next;
            Fade f;
            if(!fades.TryGetValue(item,out f))fades[item]=f=new Fade();
            double now=AnimatedProgress.AnimationSeconds;
            float t=(float)Math.Min(1,(now-f.Start)/.16);
            f.Value=f.From+(f.To-f.From)*t*(2-t);
            if(next!=f.To){f.From=f.Value;f.To=next;f.Start=now;}
            if(Math.Abs(f.Value-f.To)>.001f)menu.NextFrame();
            return f.Value;
        }
        static Color Surface{get{return Slate.Dark?Slate.Shell:Slate.Face;}}
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e){e.Graphics.Clear(Surface);}
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e){}
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e){
            var rect=e.ToolStrip.ClientRectangle;rect.Width--;rect.Height--;
            if(rect.Width<2||rect.Height<2)return;
            e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
            using(var path=Rounded(rect,Px(e.Graphics,8)))using(var pen=new Pen(Slate.Rule))e.Graphics.DrawPath(pen,path);
        }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e){
            var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
            float amount=Amount(e.Item);
            if(amount>0){
                var area=new Rectangle(Point.Empty,e.Item.Size);area.Inflate(-Px(g,2),-Px(g,1));
                area.Width=(int)Math.Round(area.Width*(.87+.13*amount));
                if(area.Width>0&&area.Height>0){
                    float strength=e.Item.Pressed?.22f:Slate.Dark?.105f:.09f;
                    using(var path=Rounded(area,Px(g,5)))
                    using(var brush=new SolidBrush(Blend(Surface,Slate.Ink,amount*strength)))g.FillPath(brush,path);
                }
            }
            var color=e.Item.Enabled?Slate.Muted:Blend(Surface,Slate.Ink,.42f);
            if(menu.ShowImageMargin)DrawSymbol(g,menu.Items.IndexOf(e.Item),e.Item.Height,color);
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e){
            e.TextColor=e.Item.Enabled?Slate.Ink:Blend(Surface,Slate.Ink,.53f);base.OnRenderItemText(e);
        }
        static void DrawSymbol(Graphics g,int index,int height,Color ink){
            var state=g.Save();
            float s=g.DpiX/96f;
            g.TranslateTransform(11*s,(height-14*s)/2);g.ScaleTransform(s,s);
            using(var pen=new Pen(ink,1.22f){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round}){
                switch(index){
                case 0:
                    g.DrawRectangle(pen,1,2,12,10);g.DrawLine(pen,1,5,13,5);g.DrawLine(pen,4,3,4,4);break;
                case 1:
                    foreach(int y in new[]{3,9}){g.DrawLines(pen,new[]{new Point(1,y),new Point(2,y+1),new Point(4,y-1)});g.DrawLine(pen,6,y,13,y);}break;
                case 4:
                    g.DrawRectangle(pen,1,1,9,7);
                    g.DrawLines(pen,new[]{new Point(3,8),new Point(3,12),new Point(6,9)});
                    g.DrawLine(pen,7,10,14,10);
                    g.DrawLines(pen,new[]{new Point(11,7),new Point(14,10),new Point(11,13)});break;
                case 5:case 6:
                    g.DrawLines(pen,new[]{new Point(2,2),new Point(10,2),new Point(10,8),new Point(5,8),new Point(2,10),new Point(2,2)});
                    g.DrawLines(pen,new[]{new Point(12,5),new Point(13,5),new Point(13,13),new Point(10,11),new Point(7,11)});break;
                case 2:
                    g.DrawRectangle(pen,1,2,12,3);g.DrawRectangle(pen,2,5,10,7);g.DrawLine(pen,5,7,9,7);break;
                case 3:
                    g.DrawArc(pen,2,2,10,10,197,305);g.DrawLines(pen,new[]{new Point(1,3),new Point(1,6),new Point(4,6)});
                    g.DrawLines(pen,new[]{new Point(7,4),new Point(7,7),new Point(9,8)});break;
                case 7:
                    if(Slate.Dark){
                        g.DrawEllipse(pen,4,4,6,6);
                        for(int i=0;i<8;i++){
                            var ray=g.Save();g.TranslateTransform(7,7);g.RotateTransform(i*45);
                            g.DrawLine(pen,0,-6,0,-5);g.Restore(ray);
                        }
                    }else{
                        g.DrawArc(pen,1,1,12,12,20,251);
                        g.DrawBezier(pen,7,1,4,7,8,11,13,9);
                    }
                    break;
                case 8:
                    g.DrawArc(pen,2,2,10,10,35,285);
                    g.DrawLines(pen,new[]{new Point(9,4),new Point(12,4),new Point(12,1)});break;
                case 9:
                    g.DrawEllipse(pen,1,1,12,12);
                    g.DrawLine(pen,7,4,7,7);
                    g.DrawLine(pen,7,10,7,10.2f);break;
                case 10:
                    g.DrawLines(pen,new[]{new Point(6,2),new Point(2,2),new Point(2,12),new Point(6,12)});g.DrawLine(pen,5,7,13,7);
                    g.DrawLines(pen,new[]{new Point(10,4),new Point(13,7),new Point(10,10)});break;
                }
            }
            g.Restore(state);
        }
    }
}
}
