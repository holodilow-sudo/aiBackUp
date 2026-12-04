using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AIBackup {
public sealed partial class MainForm {
    sealed class StorageSpeedTile : CapsuleButton {
        enum MeterState {Idle, Running, Done, Failed}
        readonly Timer motion=new Timer{Interval=16};
        static readonly string[] Labels={"Запись","Чтение"};
        static readonly Font Legend=ClientFonts.Body(8.5f),Reading=ClientFonts.Heading(10);
        readonly double[] rates=new double[2];
        MeterState state;
        int stage;
        double drawn,target,from,started;

        internal StorageSpeedTile(){
            Text=AccessibleName="Проверить скорость";
            motion.Tick+=(s,e)=>{Advance();Invalidate();};
        }
        void Advance(){
            double t=Math.Min(1,(AnimatedProgress.AnimationSeconds-started)/.16);
            drawn=from+(target-from)*t*(2-t);
            if(t>=1)motion.Stop();
        }
        void Aim(double next){
            if(next!=target){
                if(motion.Enabled)Advance();
                from=drawn;target=next;started=AnimatedProgress.AnimationSeconds;
                if(Visible&&SystemInformation.IsMenuAnimationEnabled)motion.Start();
                else{drawn=target;motion.Stop();}
            }
            Invalidate();
        }
        internal void Clear(){
            motion.Stop();drawn=target=from=0;stage=0;state=MeterState.Idle;
            Array.Clear(rates,0,rates.Length);AccessibleName=Text;AccessibleDescription="";Invalidate();
        }
        internal void Begin(){
            Clear();state=MeterState.Running;AccessibleDescription="Замер скорости";Invalidate();
        }
        internal void Sample(int step,double fraction,double rate){
            if(state!=MeterState.Running)return;
            stage=step;
            if(step==1||step==2){
                int index=step-1;
                if(rate>0)rates[index]=rate;
                AccessibleDescription=Labels[index]+(rate>0?" · "+Speed(rate):"");
                Aim(index+fraction);
            }else Aim(2);
        }
        internal void Complete(double[] result){
            Array.Copy(result,rates,rates.Length);state=MeterState.Done;
            AccessibleName="Повторить замер скорости";
            AccessibleDescription="Запись "+Speed(rates[0])+" · Чтение "+Speed(rates[1]);Aim(2);
        }
        internal void Fail(string reason){
            motion.Stop();drawn=target;state=MeterState.Failed;
            AccessibleName="Повторить замер скорости";AccessibleDescription="Ошибка замера. "+reason;Invalidate();
        }
        static string Speed(double rate){return rate.ToString("0.#")+" МБ/с";}
        protected override void OnVisibleChanged(EventArgs e){
            base.OnVisibleChanged(e);
            if(!Visible&&motion!=null){motion.Stop();drawn=target;}
        }
        protected override void Dispose(bool disposing){if(disposing)motion.Dispose();base.Dispose(disposing);}

        static void DrawProgressArc(Graphics g,Pen pen,float cx,float cy,float radius,float degrees){
            double radians=degrees*Math.PI/180;
            // GDI+ can fail to stroke subpixel arcs with round caps. Skip the
            // invisible part and trace the rest with evenly spaced segments.
            if(radius*radians<.5)return;
            int segments=(int)Math.Ceiling(degrees/10);
            var points=new PointF[segments+1];
            for(int i=0;i<=segments;i++){
                double angle=radians*i/segments;
                points[i]=new PointF(cx+radius*(float)Math.Sin(angle),cy-radius*(float)Math.Cos(angle));
            }
            g.DrawLines(pen,points);
        }

        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;
            var face=PaintButton(g);
            if(face.Width<1||face.Height<1)return;
            float d=g.DpiX/96f,r=Math.Min(17*d,face.Height*.32f);
            float cx=face.Left+r+Px(g,14),cy=face.Top+face.Height*.50f;
            var first=Slate.Dark?Color.FromArgb(255,174,130):Color.FromArgb(171,79,45);
            var second=Slate.Dark?Color.FromArgb(246,126,71):Color.FromArgb(145,61,30);
            Rectangle bounds=Rectangle.FromLTRB((int)(cx+r+Px(g,13)),face.Top+1,
                face.Right-Px(g,12),face.Bottom-1);
            var flags=DrawFlags|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            for(int i=0;i<2;i++){
                float rad=r*(i==0?1:.78f),sweep=i==0?116:240;
                float fraction=(float)Math.Max(0,Math.Min(1,drawn-i));
                var arc=new RectangleF(cx-rad,cy-rad,2*rad,2*rad);
                Color color=i==0?first:second;
                Color track=Blend(Slate.SecondaryKeyTop,Muted,.44f);
                using(var pen=new Pen(track,Math.Max(1.35f,1.6f*d)){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round}){
                    g.DrawArc(pen,arc,-90,sweep);
                    if(fraction>0){pen.Color=color;DrawProgressArc(g,pen,cx,cy,rad,sweep*fraction);}
                    double angle=(sweep-90)*Math.PI/180;float dx=(float)Math.Cos(angle),dy=(float)Math.Sin(angle);
                    float ex=cx+dx*(rad+4*d),ey=cy+dy*(rad+4*d);
                    pen.Color=fraction>=.999f?color:track;pen.Width=d;
                    g.DrawLine(pen,cx+dx*rad,cy+dy*rad,ex,ey);
                    using(var dot=new SolidBrush(pen.Color))g.FillEllipse(dot,ex-1.5f*d,ey-1.5f*d,3*d,3*d);
                }
            }
            using(var nib=new Pen(state==MeterState.Failed?Warning:Muted,1.35f*d){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round}){
                if((state==MeterState.Done||state==MeterState.Failed)&&Highlighted){
                    float size=5*d;
                    g.DrawArc(nib,cx-size,cy-size,2*size,2*size,-55,300);
                    g.DrawLines(nib,new[]{new PointF(cx+size,cy-size),new PointF(cx+size,cy-d),new PointF(cx+d,cy-d)});
                }
                else if(state==MeterState.Done)g.DrawLines(nib,new[]{new PointF(cx-4*d,cy),new PointF(cx-d,cy+3*d),new PointF(cx+4*d,cy-3*d)});
                else if(state==MeterState.Failed){g.DrawLine(nib,cx,cy-4*d,cx,cy+d);g.DrawLine(nib,cx,cy+4*d,cx,cy+4.5f*d);}
                else {
                    double a=(-135+100*drawn)*Math.PI/180;
                    g.DrawLine(nib,cx,cy,cx+(float)Math.Cos(a)*r*.5f,cy+(float)Math.Sin(a)*r*.5f);
                }
            }
            if(bounds.Width<=0)return;
            if(state==MeterState.Idle){
                TextRenderer.DrawText(g,Text,Font,bounds,Enabled?Ice:Muted,flags);return;
            }
            if(state==MeterState.Failed){
                TextRenderer.DrawText(g,"Ошибка замера · Повторить",Legend,bounds,Warning,flags);return;
            }
            for(int i=0;i<2;i++){
                int col=bounds.Width/2,x=bounds.Left+col*i;
                int h1=Legend.Height,h2=Reading.Height,top=bounds.Top+(bounds.Height-h1-h2)/2;
                TextRenderer.DrawText(g,Labels[i],Legend,new Rectangle(x,top,col,h1),
                    state==MeterState.Running&&stage==i+1?(i==0?first:second):Muted,flags);
                TextRenderer.DrawText(g,rates[i]>0?Speed(rates[i]):"—",Reading,new Rectangle(x,top+h1,col,h2),Ice,flags);
            }
        }
    }
}
}
