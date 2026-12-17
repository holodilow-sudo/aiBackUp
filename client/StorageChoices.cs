using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AIBackup {
public sealed partial class MainForm {
    static readonly string[] StorageNames={"Локальная папка","Облако","Сетевая папка"};
    readonly StorageRow[] storageRows=new StorageRow[3];

    void InitializeStorageRows(TableLayoutPanel layout){
        if(settings.StoragePaths==null||settings.StoragePaths.Length!=3)settings.StoragePaths=new string[3];
        int index=settings.StorageIndex;
        if(index<0||index>=3||!String.Equals(settings.StoragePaths[index],settings.Share,StringComparison.OrdinalIgnoreCase)){
            index=StorageLocation.Kind(settings.Share);
            settings.StoragePaths[index]=settings.Share;
        }
        settings.StorageIndex=index;
        for(int i=0;i<storageRows.Length;i++){
            var row=storageRows[i]=new StorageRow(i);
            row.SetPath(settings.StoragePaths[i]);
            row.Click+=(sender,e)=>{
                if(busy||selectingSources)return;
                if(row.Index!=0||row.Index==settings.StorageIndex||String.IsNullOrEmpty(row.Path)||!row.Available)
                    ChooseFolderPath(false,false,row.Index);
                else try{ApplyStoragePath(row.Path,row.Index,true);}
                     catch(Exception ex){MessageBox.Show(this,ex.Message,"Хранилище");}
            };
            layout.Controls.Add(row,0,i+1);
        }
    }

    sealed class StorageRow:Button {
        static readonly string[] icons={"\uE8B7","\uE753","\uE968"};
        static readonly Font titleFont=ClientFonts.Heading(9),detailFont=ClientFonts.Body(8.5f);
        public readonly int Index;
        public string Path {get;private set;}
        DateTime attempted,confirmed;
        string problem,line;
        bool pending,selected,hover,retrySaved=true;
        int generation,status;
        public bool Available {get{return confirmed!=DateTime.MinValue&&DateTime.UtcNow-confirmed<TimeSpan.FromSeconds(25);}}
        public StorageRow(int index){
            Index=index;Name="storage"+new[]{"Local","Cloud","Network"}[index];AccessibleName=StorageNames[index];
            Dock=DockStyle.Fill;Margin=Padding.Empty;Cursor=Cursors.Hand;FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
            SetStyle(ControlStyles.Opaque|ControlStyles.OptimizedDoubleBuffer|
                ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.ResizeRedraw,true);
            UseVisualStyleBackColor=false;BackColor=Ocean;
        }
        public void SetPath(string path,bool verified=false){
            Path=path??"";generation++;attempted=confirmed=verified?DateTime.UtcNow:DateTime.MinValue;
            problem=null;pending=false;retrySaved=true;
        }
        public async void CheckAccess(Action updated){
            if(Path.Length==0||pending||DateTime.UtcNow-attempted<TimeSpan.FromSeconds(10))return;
            string path=Path;int current=generation;attempted=DateTime.UtcNow;pending=true;
            string error=null;
            bool useSaved=retrySaved;
            try{
                path=await Task.Run(()=>{
                    string resolved=StorageLocation.WritableRoot(path);
                    StorageLogin.Verify(resolved,useSaved);
                    return resolved;
                });
            }catch(Exception ex){error=ex.Message;}
            if(IsDisposed||current!=generation)return;
            if(error==null)Path=path;
            pending=false;problem=error;retrySaved=error==null;confirmed=error==null?DateTime.UtcNow:DateTime.MinValue;
            updated();
        }
        public void ShowStatus(bool active,ToolTip hints){
            int next=Available?1:Path.Length==0||problem!=null?-1:0;
            string detail=next>0?StorageLocation.Display(Path):next<0?"Нет доступа":"Проверяем доступ…";
            string hint=AccessibleName+". "+(active?"Выбрано. ":"")+(next>0?"Доступ подтверждён. ":"")+
                (Path.Length>0?StorageLocation.Display(Path)+". ":"")+(problem==null?"":problem+". ")+
                (Index==1?"Выбрать облачную папку.":Index==2?"Нажмите для входа.":active||next!=1?"Нажмите для настройки.":"Нажмите для выбора.");
            if(hint!=AccessibleDescription){AccessibleDescription=hint;hints.SetToolTip(this,hint);}
            if(next!=status||line!=detail||selected!=active){status=next;selected=active;line=detail;Invalidate();}
        }
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hover=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover=false;Invalidate();}
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;
            PaintBackdrop(this,g);
            var face=Rectangle.Inflate(ClientRectangle,-1,-1);
            if(face.Width<2||face.Height<2)return;
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            if(selected||hover&&Enabled){
                using(var shape=Rounded(face,Px(g,8)))
                using(var brush=new SolidBrush(Blend(Ocean,Slate.Dark?Color.Black:Slate.Rule,hover?.37f:.22f)))g.FillPath(brush,shape);
            }
            if(Index<2)using(var pen=new Pen(Edge))g.DrawLine(pen,0,Height-1,Width,Height-1);
            var flags=DrawFlags|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis;
            Color ink=Enabled?Ice:Muted,accent=status>0?Success:status<0?Warning:Muted;
            int mid=Height/2,left=Px(g,40),labelWidth=Math.Max(1,Width-left-Px(g,27));
            var icon=new Rectangle(Px(g,8),mid-Px(g,14),Px(g,20),Px(g,20));
            if(Index==0)PaintFolderGlyph(g,icon,accent);
            else TextRenderer.DrawText(g,icons[Index],SmallIcon,icon,accent,flags);
            TextRenderer.DrawText(g,status>0?"✓":status<0?"×":"·",detailFont,
                new Rectangle(Px(g,21),mid,Px(g,15),Px(g,16)),accent,flags);
            int titleHeight=titleFont.Height+1,detailHeight=detailFont.Height+1,top=(Height-titleHeight-detailHeight)/2;
            TextRenderer.DrawText(g,StorageNames[Index],titleFont,new Rectangle(left,top,labelWidth,titleHeight),ink,flags);
            var detailFlags=status>0?(flags&~TextFormatFlags.EndEllipsis)|TextFormatFlags.PathEllipsis:flags;
            TextRenderer.DrawText(g,line??"",detailFont,new Rectangle(left,top+titleHeight,labelWidth,detailHeight),Muted,detailFlags);
            if(selected)TextRenderer.DrawText(g,"✓",Font,new Rectangle(Width-Px(g,24),0,Px(g,20),Height),ink,flags);
            if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(face,-2,-2),Ice,Ocean);
        }
    }
}
}
