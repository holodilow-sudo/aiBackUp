using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace AIBackup {
public sealed partial class MainForm {
    ScheduleSwitch scheduleSwitch,closePermission,changedChatsSwitch,archiveSwitch;
    DashboardCard scheduleCard;
    Panel scheduleHost;
    TableLayoutPanel dateGrid;
    Button scheduleType;
    MaskedTextBox scheduleTime;
    TableLayoutPanel scheduleLayout;
    SoftTrayMenu kindMenu;
    RadioButton weekMode,dateMode;
    Button prevMonth,nextMonth;
    Label monthLabel;
    readonly Button[] dateCells=new Button[42];
    readonly Label[] weekdays=new Label[7];
    DateTime displayMonth;
    bool bindingCalendar,calendarExpanded;
    bool? displayedDates;
    int displayedDpi;
    readonly Timer calendarMotion=new Timer{Interval=15};
    Size collapsedSize;
    Rectangle motionFrom,motionTo;
    int extraWidth,extraHeight,openExtent,fromExtent,toExtent;
    double motionStart;
    bool beside;
    static readonly string[] Kinds={"full","differential","incremental"};
    static readonly string[] KindNames={"Полное","Разностное","Инкрементное"};
    static readonly string[] DayNames={"Пн","Вт","Ср","Чт","Пт","Сб","Вс"};

    sealed class CalendarGrid:TableLayoutPanel {
        internal CalendarGrid(){DoubleBuffered=true;ResizeRedraw=true;}
        protected override void OnPaintBackground(PaintEventArgs e){PaintBackdrop(this,e.Graphics);}
    }
    sealed class CalendarViewport:Panel {
        internal CalendarViewport(){DoubleBuffered=true;ResizeRedraw=true;}
        protected override void OnPaintBackground(PaintEventArgs e){PaintBackdrop(this,e.Graphics);}
    }

    sealed class ScheduleSwitch:Button {
        internal bool On;
        readonly bool calendar;
        internal ScheduleSwitch(bool calendar){
            this.calendar=calendar;FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;Cursor=Cursors.Hand;
            AccessibleRole=AccessibleRole.CheckButton;
            SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.Opaque|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
        }
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;PaintBackdrop(this,g);g.SmoothingMode=SmoothingMode.AntiAlias;
            var frame=g.Save();float w=calendar?54:35,h=calendar?27:20;
            float inset=(calendar?8:4)*g.DpiX/96f;
            float scale=Math.Min((Width-inset)/w,(Height-inset)/h);if(scale<=0){g.Restore(frame);return;}
            g.TranslateTransform((Width-w*scale)/2,(Height-h*scale)/2);g.ScaleTransform(scale,scale);
            Color track=On?(Slate.Dark?Slate.DarkSwitchRed:AnimatedProgress.PaperRed):Slate.Track;
            using(var shape=Rounded(new Rectangle(0,0,(int)w,(int)h),(int)h/2))
            using(var brush=new SolidBrush(Enabled?track:Slate.Rule))g.FillPath(brush,shape);
            g.FillEllipse(Brushes.White,On?w-h+3:3,3,h-6,h-6);
            if(calendar){
                float x=On?8:w-21;
                using(var p=new Pen(Color.White,1.35f)){
                    g.DrawRectangle(p,x,9,12,10);g.DrawLine(p,x,12,x+12,12);
                    g.DrawLine(p,x+3,7,x+3,10);g.DrawLine(p,x+9,7,x+9,10);
                    g.DrawLine(p,x+3,15,x+5,15);g.DrawLine(p,x+7,15,x+9,15);
                }
            }
            g.Restore(frame);if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-1,-1));
        }
    }

    sealed class CalendarButton:Button {
        internal bool Selected, Framed, Dropdown;
        bool hovering,pressed;
        internal CalendarButton(){SetStyle(ControlStyles.UserPaint|ControlStyles.Opaque|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);}
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hovering=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hovering=pressed=false;Invalidate();}
        protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);pressed=true;Invalidate();}
        protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);pressed=false;Invalidate();}
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;PaintBackdrop(this,g);g.SmoothingMode=SmoothingMode.AntiAlias;
            int inset=Px(g,1);
            var r=new Rectangle(inset,inset,Width-2*inset-1,Height-2*inset-1);
            if(r.Width<2||r.Height<2)return;
            Color accent=AnimatedProgress.PaperRed;
            if(Framed||Selected||hovering||Focused){
                using(var shape=Rounded(r,Math.Min(r.Height/2,Px(g,10))))
                using(var fill=new SolidBrush(Selected?Slate.CalendarSelectionFill:
                    (hovering||pressed)?Slate.SecondaryKeyBottom:Slate.Face))
                using(var line=new Pen(Focused&&ShowFocusCues?Slate.Ink:Selected?accent:Slate.Rule)){
                    g.FillPath(fill,shape);g.DrawPath(line,shape);
                }
            }
            Color ink=!Enabled?Slate.Muted:Selected?Slate.CalendarSelectionText:Slate.Ink;
            if(Dropdown){
                int x=r.Right-Px(g,14),y=r.Top+r.Height/2;
                using(var pen=new Pen(ink,1.3f)){g.DrawLines(pen,new[]{new Point(x-3,y-1),new Point(x,y+2),new Point(x+3,y-1)});}
                r.X+=Px(g,7);r.Width-=Px(g,25);
            }
            TextRenderer.DrawText(g,Text,Font,r,ink,TextFormatFlags.NoPadding|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|
                (Dropdown?TextFormatFlags.Left:TextFormatFlags.HorizontalCenter));
        }
    }
    sealed class CalendarTimeFrame:Panel {
        internal CalendarTimeFrame(){DoubleBuffered=true;}
        protected override void OnPaintBackground(PaintEventArgs e){
            var g=e.Graphics;PaintBackdrop(this,g);g.SmoothingMode=SmoothingMode.AntiAlias;
            var r=Rectangle.Inflate(ClientRectangle,-2,-2);if(r.Width<3||r.Height<3)return;
            using(var shape=Rounded(r,Math.Min(r.Height/2,Px(g,10))))
            using(var fill=new SolidBrush(Slate.Face))
            using(var edge=new Pen(ContainsFocus?Slate.Ink:Slate.Rule)){g.FillPath(fill,shape);g.DrawPath(edge,shape);}
        }
    }
    sealed class ModeTrack:TableLayoutPanel {
        internal ModeTrack(){
            Dock=DockStyle.Fill;Margin=new Padding(1,5,1,3);Padding=new Padding(3);BackColor=Color.Transparent;
            DoubleBuffered=true;ColumnCount=2;RowCount=1;
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            RowStyles.Add(new RowStyle(SizeType.Percent,100));
        }
        internal void DrawTrack(Graphics g){
            var r=ClientRectangle;r.Width--;r.Height--;
            if(r.Width<3||r.Height<3)return;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var shape=Rounded(r,r.Height/2))
            using(var fill=new SolidBrush(Slate.Dark?Color.FromArgb(26,26,26):Color.FromArgb(229,227,218)))
            using(var edge=new Pen(Slate.Rule)){g.FillPath(fill,shape);g.DrawPath(edge,shape);}
        }
        protected override void OnPaintBackground(PaintEventArgs e){PaintBackdrop(this,e.Graphics);DrawTrack(e.Graphics);}
    }
    sealed class ModeChoice:RadioButton {
        internal ModeChoice(string label){
            Text=AccessibleName=label;AutoSize=false;Dock=DockStyle.Fill;Margin=Padding.Empty;Cursor=Cursors.Hand;
            Appearance=Appearance.Button;FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
            SetStyle(ControlStyles.UserPaint|ControlStyles.Opaque|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
        }
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;var track=(ModeTrack)Parent;
            PaintBackdrop(this,g);
            var transform=g.Save();g.TranslateTransform(-Left,-Top);track.DrawTrack(g);g.Restore(transform);
            var r=ClientRectangle;r.Width--;r.Height--;if(r.Width<3||r.Height<3)return;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            Color ink=Checked?Slate.CalendarSelectionText:Slate.Muted;
            using(var shape=Rounded(r,r.Height/2)){
                if(Checked){
                    using(var fill=new SolidBrush(Slate.CalendarSelectionFill))g.FillPath(fill,shape);
                }
                if(Focused&&ShowFocusCues)using(var pen=new Pen(Slate.Ink))g.DrawPath(pen,shape);
            }
            const TextFormatFlags flags=TextFormatFlags.SingleLine|TextFormatFlags.NoPadding|TextFormatFlags.VerticalCenter;
            if(Checked){
                int gap=Px(g,5),mark=Px(g,10);
                int text=TextRenderer.MeasureText(g,Text,Font,Size.Empty,flags).Width;
                int x=Math.Max(2,(Width-text-gap-mark)/2),y=Height/2;
                using(var pen=new Pen(ink,Math.Max(1.5f,g.DpiX/56f))){pen.StartCap=pen.EndCap=LineCap.Round;pen.LineJoin=LineJoin.Round;
                    g.DrawLines(pen,new[]{new Point(x,y),new Point(x+mark/3,y+mark/3),new Point(x+mark,y-mark/3)});}
                r.X=x+mark+gap;r.Width=Width-r.X;TextRenderer.DrawText(g,Text,Font,r,ink,flags);
            }else TextRenderer.DrawText(g,Text,Font,r,ink,flags|TextFormatFlags.HorizontalCenter);
        }
    }
    static CalendarButton CalendarKey(string text,Action click){
        var btn=new CalendarButton{Text=text,Dock=DockStyle.Fill,FlatStyle=FlatStyle.Flat,Margin=new Padding(1),Padding=Padding.Empty,Cursor=Cursors.Hand,UseVisualStyleBackColor=false};
        btn.FlatAppearance.BorderSize=0;btn.Click+=(s,e)=>click();return btn;
    }
    static TableLayoutPanel CalendarRow(int first,int second){
        var r=new CalendarGrid{Dock=DockStyle.Fill,Margin=Padding.Empty,BackColor=Color.Transparent,ColumnCount=2,RowCount=1};
        r.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        r.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,first));
        r.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,second));return r;
    }
    void BuildCalendar(Panel workspace,Panel header){
        if(settings.Calendar==null)settings.Calendar=new BackupCalendar();
        if(settings.Calendar.Dates==null)settings.Calendar.Dates=new System.Collections.Generic.List<string>();
        if(settings.Calendar.Dates.Count==0&&settings.Calendar.ChangedUtc==DateTime.MinValue)settings.Calendar.Dates.Add(BackupCalendar.DateKey(DateTime.Today));
        displayMonth=new DateTime(DateTime.Today.Year,DateTime.Today.Month,1);
        scheduleSwitch=new ScheduleSwitch(true){Name="scheduleSwitch",AccessibleName="Копирование по расписанию",Dock=DockStyle.Right,Width=64};
        header.Controls.Add(scheduleSwitch);dashboardHints.SetToolTip(scheduleSwitch,"Копирование по расписанию");
        scheduleSwitch.Click+=(s,e)=>{if(ChangeCalendar(c=>c.Enabled=!c.Enabled,true))ExpandCalendar(settings.Calendar.Enabled);};
        scheduleHost=new CalendarViewport{Dock=DockStyle.Right,Width=272,BackColor=Color.Transparent,Visible=false};
        workspace.Controls.Add(scheduleHost);scheduleHost.SendToBack();
        scheduleCard=new DashboardCard{Name="scheduleCard",Dock=DockStyle.None,Height=374,Padding=new Padding(13,10,13,12)};
        scheduleHost.Controls.Add(scheduleCard);
        calendarMotion.Tick+=(s,e)=>CalendarFrame(false);
        Disposed+=(s,e)=>calendarMotion.Dispose();
        var grid=scheduleLayout=new CalendarGrid{Dock=DockStyle.Fill,ColumnCount=1,RowCount=10,BackColor=Color.Transparent,Margin=Padding.Empty};
        foreach(int px in new[]{29,19,34,39,27,154,3,28,28})grid.RowStyles.Add(new RowStyle(SizeType.Absolute,px));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        scheduleCard.Controls.Add(grid);grid.Controls.Add(CardHeading("Расписание","\uE787"),0,0);
        var labels=CalendarRow(57,43);labels.Controls.Add(Caption("Тип копии",Font),0,0);labels.Controls.Add(Caption("Время",Font),1,0);grid.Controls.Add(labels,0,1);
        var fields=CalendarRow(57,43);
        kindMenu=new SoftTrayMenu{ShowImageMargin=false,ShowCheckMargin=false};
        for(int i=0;i<Kinds.Length;i++){string kind=Kinds[i];kindMenu.Items.Add(KindNames[i],null,(a,b)=>ChangeCalendar(c=>c.Kind=kind,false));}
        var typeKey=CalendarKey("",()=>kindMenu.Show(scheduleType,new Point(0,scheduleType.Height)));typeKey.Framed=typeKey.Dropdown=true;
        scheduleType=typeKey;scheduleType.Name="scheduleType";scheduleType.AccessibleName="Тип копии";scheduleType.ContextMenuStrip=kindMenu;
        scheduleType.Disposed+=(a,b)=>kindMenu.Dispose();fields.Controls.Add(scheduleType,0,0);
        var frame=new CalendarTimeFrame{Dock=DockStyle.Fill,Margin=new Padding(2,1,0,1)};
        scheduleTime=new MaskedTextBox("00:00"){Name="scheduleTime",AccessibleName="Время запуска",TextAlign=HorizontalAlignment.Center,
            Culture=CultureInfo.InvariantCulture,BorderStyle=BorderStyle.None,Font=Font};
        frame.Controls.Add(scheduleTime);frame.Resize+=(a,b)=>{
            int margin=(int)Math.Round(10*frame.DeviceDpi/96d);
            scheduleTime.SetBounds(margin,(frame.Height-scheduleTime.PreferredHeight)/2,Math.Max(1,frame.Width-2*margin),scheduleTime.PreferredHeight);
        };
        frame.Click+=(a,b)=>scheduleTime.Focus();scheduleTime.Enter+=(a,b)=>frame.Invalidate();
        scheduleTime.Leave+=(a,b)=>{CommitTime();frame.Invalidate();};
        scheduleTime.KeyDown+=(a,b)=>{if(b.KeyCode==Keys.Enter){CommitTime();b.SuppressKeyPress=true;}};
        fields.Controls.Add(frame,1,0);grid.Controls.Add(fields,0,2);
        var modes=new ModeTrack();
        weekMode=new ModeChoice("Дни недели");dateMode=new ModeChoice("Даты");
        weekMode.CheckedChanged+=(a,b)=>{if(!bindingCalendar&&weekMode.Checked&&settings.Calendar.ByDate)ChangeCalendar(c=>c.ByDate=false,true);};
        dateMode.CheckedChanged+=(a,b)=>{if(!bindingCalendar&&dateMode.Checked&&!settings.Calendar.ByDate)ChangeCalendar(c=>c.ByDate=true,true);};
        modes.Controls.Add(weekMode,0,0);modes.Controls.Add(dateMode,1,0);grid.Controls.Add(modes,0,3);
        var nav=new CalendarGrid{Dock=DockStyle.Fill,ColumnCount=3,RowCount=1,BackColor=Color.Transparent,Margin=Padding.Empty};
        nav.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));nav.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,30));nav.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,30));
        monthLabel=Caption("",Font);nav.Controls.Add(monthLabel,0,0);
        prevMonth=CalendarKey("‹",()=>MoveMonth(-1));prevMonth.AccessibleName="Предыдущий месяц";
        nextMonth=CalendarKey("›",()=>MoveMonth(1));nextMonth.AccessibleName="Следующий месяц";
        nav.Controls.Add(prevMonth,1,0);nav.Controls.Add(nextMonth,2,0);grid.Controls.Add(nav,0,4);
        dateGrid=new CalendarGrid{Dock=DockStyle.Fill,ColumnCount=7,RowCount=7,BackColor=Color.Transparent,Margin=Padding.Empty};
        dateGrid.RowStyles.Add(new RowStyle(SizeType.Absolute,19));
        for(int i=0;i<7;i++){
            dateGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/7));
            weekdays[i]=Caption(DayNames[i],ClientFonts.Body(8));weekdays[i].TextAlign=ContentAlignment.MiddleCenter;
            dateGrid.Controls.Add(weekdays[i],i,0);
        }
        for(int i=0;i<42;i++){
            if(i%7==0)dateGrid.RowStyles.Add(new RowStyle(SizeType.Percent,100f/6));
            int index=i;
            var day=CalendarKey("",()=>SelectCalendarDay(index));day.Font=ClientFonts.Body(8.5f);
            dateCells[i]=day;dateGrid.Controls.Add(day,i%7,1+i/7);
        }
        grid.Controls.Add(dateGrid,0,5);grid.Controls.Add(Divider(),0,6);
        var foot=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty,BackColor=Color.Transparent};
        closePermission=new ScheduleSwitch(false){AccessibleName="Разрешить полное закрытие Codex",Name="scheduleClose",Dock=DockStyle.Right,Width=40};
        var caption=Caption("Разрешить полное\r\nзакрытие Codex",ClientFonts.Body(9));foot.Controls.Add(caption);foot.Controls.Add(closePermission);
        dashboardHints.SetToolTip(closePermission,"Только по расписанию. Через 12 секунд оставшиеся процессы Codex будут завершены принудительно.");
        closePermission.Click+=(a,b)=>ChangeCalendar(c=>c.AllowClose=!c.AllowClose,false);
        var filter=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty,BackColor=Color.Transparent};
        const string changedLabel="Только изменившиеся чаты";
        changedChatsSwitch=new ScheduleSwitch(false){AccessibleName=changedLabel,Name="scheduleChangedChats",Dock=DockStyle.Right,Width=40};
        filter.Controls.Add(Caption(changedLabel,ClientFonts.Body(9)));filter.Controls.Add(changedChatsSwitch);
        changedChatsSwitch.Click+=(a,b)=>ChangeCalendar(c=>c.OnlyChangedChats=!c.OnlyChangedChats,false);
        dashboardHints.SetToolTip(changedChatsSwitch,"Сверяет историю и связанные файлы. Проверяет предыдущие копии по SHA-256. Сохраняет новые и изменённые чаты, а также замену повреждённой копии.");
        var archive=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty,BackColor=Color.Transparent};
        const string archiveLabel="Архивация ZIP";
        archiveSwitch=new ScheduleSwitch(false){AccessibleName=archiveLabel,Name="scheduleArchive",Dock=DockStyle.Right,Width=40};
        archive.Controls.Add(Caption(archiveLabel,ClientFonts.Body(9)));archive.Controls.Add(archiveSwitch);
        archiveSwitch.Click+=(a,b)=>ChangeCalendar(c=>c.ArchiveZip=!c.ArchiveZip,false);
        dashboardHints.SetToolTip(archiveSwitch,"Сжимать копии по расписанию. Ручные копии всегда сохраняются в ZIP.");
        grid.Controls.Add(archive,0,7);grid.Controls.Add(filter,0,8);grid.Controls.Add(foot,0,9);RefreshCalendar();
    }
    void CommitTime(){
        if(bindingCalendar)return;
        DateTime parsed;
        if(DateTime.TryParseExact(scheduleTime.Text,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out parsed)){
            int minute=parsed.Hour*60+parsed.Minute;
            if(minute!=settings.Calendar.Minute)ChangeCalendar(c=>c.Minute=minute,true);
        }else{
            RefreshCalendar();
            if(Visible)dashboardHints.Show("Введите время от 00:00 до 23:59",scheduleTime,0,scheduleTime.Height,2500);
        }
    }
    protected override void OnLoad(EventArgs e){
        base.OnLoad(e);
        if(settings.Calendar.Enabled)ExpandCalendar(true,false);
    }
    void ExpandCalendar(bool show,bool animate=true){
        if(show==calendarExpanded)return;
        EndThemeFade();
        var area=Screen.FromControl(this).WorkingArea;
        if(show&&!calendarMotion.Enabled&&!scheduleHost.Visible){
            collapsedSize=Size;
            int width=(int)Math.Round(272*DeviceDpi/96d);
            beside=Width+width<=area.Width;
            scheduleHost.Dock=beside?DockStyle.Right:DockStyle.Bottom;
            extraWidth=beside?width:0;extraHeight=beside?0:Math.Max(0,Math.Min(scheduleCard.Height+8,area.Height-Height));
            openExtent=beside?width:extraHeight>130?extraHeight:Math.Min(ClientSize.Height/2,scheduleCard.Height+8);
            int gap=(int)Math.Round((beside?10:6)*DeviceDpi/96d);
            scheduleCard.Location=beside?new Point(gap,0):new Point(0,gap);
            scheduleCard.Width=beside?width-gap:scheduleHost.Parent.ClientSize.Width-SystemInformation.VerticalScrollBarWidth;
            if(beside)scheduleHost.Width=0;else scheduleHost.Height=0;
        }
        calendarExpanded=show;
        scheduleHost.AutoScroll=false;
        fromExtent=beside?scheduleHost.Width:scheduleHost.Height;
        toExtent=show?openExtent:0;
        motionFrom=Bounds;
        var size=show?new Size(collapsedSize.Width+extraWidth,collapsedSize.Height+extraHeight):collapsedSize;
        motionTo=new Rectangle(Math.Max(area.Left,Math.Min(Left,area.Right-size.Width)),
            Math.Max(area.Top,Math.Min(Top,area.Bottom-size.Height)),size.Width,size.Height);
        scheduleHost.Visible=true;
        motionStart=AnimatedProgress.AnimationSeconds;
        if(animate&&Visible&&WindowState==FormWindowState.Normal&&!SystemInformation.HighContrast
            &&SystemInformation.IsMenuAnimationEnabled&&fromExtent!=toExtent)calendarMotion.Start();
        else CalendarFrame(true);
    }
    static int Between(int start,int end,double amount){return start+(int)Math.Round((end-start)*amount);}
    void CalendarFrame(bool finish){
        double t=finish?1:Math.Min(1,(AnimatedProgress.AnimationSeconds-motionStart)/.245);
        double blend=t*t*(3-2*t);
        int extent=Between(fromExtent,toExtent,blend);
        var workspace=scheduleHost.Parent;
        workspace.SuspendLayout();
        try{
            if(beside)scheduleHost.Width=extent;else scheduleHost.Height=extent;
            Bounds=new Rectangle(Between(motionFrom.Left,motionTo.Left,blend),Between(motionFrom.Top,motionTo.Top,blend),
                Between(motionFrom.Width,motionTo.Width,blend),Between(motionFrom.Height,motionTo.Height,blend));
            if(t>=1){
                calendarMotion.Stop();scheduleHost.Visible=calendarExpanded;
                scheduleHost.AutoScroll=calendarExpanded&&scheduleHost.ClientSize.Height<scheduleCard.Bottom;
            }
        }finally{workspace.ResumeLayout(true);}
    }
    bool ChangeCalendar(Action<BackupCalendar> edit,bool timing){
        var before=settings.Calendar;
        var copy=Json.Serializer().Deserialize<BackupCalendar>(Json.Serializer().Serialize(before));edit(copy);
        if(timing)copy.ChangedUtc=DateTime.UtcNow;
        settings.Calendar=copy;
        try{settings.Save();}
        catch(Exception ex){settings.Calendar=before;RefreshCalendar();MessageBox.Show(this,ex.Message,"Не удалось сохранить расписание");return false;}
        if(timing&&scheduledWait!=null){scheduledWait=null;retryPending=false;currentState="Готово";}
        RefreshCalendar();return true;
    }
    void MoveMonth(int offset){displayMonth=displayMonth.AddMonths(offset);RefreshCalendar();}
    DateTime CellDate(int i){return displayMonth.AddDays(i-((int)displayMonth.DayOfWeek+6)%7);}
    void SelectCalendarDay(int i){
        ChangeCalendar(c=>{
            if(!c.ByDate){c.WeekMask^=1<<i;return;}
            string key=BackupCalendar.DateKey(CellDate(i));if(!c.Dates.Remove(key))c.Dates.Add(key);
        },true);
    }
    static void TintCalendarKey(Button key,bool selected){
        var button=(CalendarButton)key;
        if(button.Selected!=selected){button.Selected=selected;button.Invalidate();}
        key.AccessibleDescription=selected?"Выбрано":null;
    }
    void RefreshCalendar(){
        var c=settings.Calendar;bindingCalendar=true;
        bool resize=displayedDates!=c.ByDate||displayedDpi!=scheduleCard.DeviceDpi;
        dateGrid.SuspendLayout();scheduleLayout.SuspendLayout();scheduleCard.SuspendLayout();
        try{
            scheduleSwitch.On=c.Enabled;closePermission.On=c.AllowClose;changedChatsSwitch.On=c.OnlyChangedChats;
            archiveSwitch.On=c.ArchiveZip;
            foreach(var key in new[]{scheduleSwitch,closePermission,changedChatsSwitch,archiveSwitch}){key.AccessibleDescription=key.On?"Включено":"Выключено";key.Invalidate();}
            int kind=Math.Max(0,Array.IndexOf(Kinds,c.Kind));scheduleType.Text=KindNames[kind];
            scheduleTime.BackColor=Slate.Face;scheduleTime.ForeColor=Slate.Ink;scheduleTime.Parent.Invalidate();
            string time=DateTime.Today.AddMinutes(Math.Max(0,Math.Min(1439,c.Minute))).ToString("HH:mm",CultureInfo.InvariantCulture);
            if(scheduleTime.Text!=time)scheduleTime.Text=time;
            if(resize){
                displayedDates=c.ByDate;displayedDpi=scheduleCard.DeviceDpi;
                float zoom=displayedDpi/96f;
                scheduleCard.Height=(int)Math.Round((c.ByDate?424:303)*zoom);
                scheduleLayout.RowStyles[5].Height=(c.ByDate?154:33)*zoom;
                dateGrid.RowStyles[0].Height=c.ByDate?19*zoom:0;
                for(int i=1;i<=6;i++)dateGrid.RowStyles[i].Height=c.ByDate?100f/6:i==1?100:0;
            }
            weekMode.Checked=!c.ByDate;dateMode.Checked=c.ByDate;weekMode.Invalidate();dateMode.Invalidate();
            TintCalendarKey(prevMonth,false);TintCalendarKey(nextMonth,false);
            monthLabel.Text=c.ByDate?displayMonth.ToString("MMMM yyyy",CultureInfo.GetCultureInfo("ru-RU")):"Выберите дни недели";
            prevMonth.Visible=nextMonth.Visible=c.ByDate;
            prevMonth.Enabled=displayMonth>DateTime.Today.AddDays(1-DateTime.Today.Day);
            nextMonth.Enabled=displayMonth.Year<9998;
            foreach(var w in weekdays)w.Visible=c.ByDate;
            for(int i=0;i<dateCells.Length;i++){
                var b=dateCells[i];var date=CellDate(i);
                b.Visible=c.ByDate?date.Month==displayMonth.Month:i<7;
                b.Enabled=!c.ByDate||date>=DateTime.Today;
                b.Text=c.ByDate?date.Day.ToString():DayNames[i%7];b.AccessibleName=c.ByDate?date.ToString("dd.MM.yyyy"):DayNames[i%7];((CalendarButton)b).Framed=!c.ByDate;
                TintCalendarKey(b,c.ByDate?c.Dates.Contains(BackupCalendar.DateKey(date)):(c.WeekMask&(1<<(i%7)))!=0);
            }
        }finally{
            dateGrid.ResumeLayout(true);scheduleLayout.ResumeLayout(true);scheduleCard.ResumeLayout(true);
            if(calendarExpanded&&!calendarMotion.Enabled)scheduleHost.AutoScroll=scheduleHost.ClientSize.Height<scheduleCard.Bottom;
            if(resize)scheduleHost.Invalidate(true);
            bindingCalendar=false;
        }
    }
}
}
