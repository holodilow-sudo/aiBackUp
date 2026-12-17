"""Presentation widgets shared by the main window and selection dialogs."""
import datetime as dt
import json
import sys
from pathlib import Path
from PySide6.QtCore import Qt, QDate, QTime, QRectF, QVariantAnimation, QEasingCurve
from PySide6.QtGui import QPainter, QPen, QColor, QFont, QTextCharFormat
from PySide6.QtWidgets import (QWidget,QDialog,QLabel,QLineEdit,QComboBox,QTimeEdit,QPushButton,QFrame,
    QVBoxLayout,QHBoxLayout,QCalendarWidget,QTreeWidget,QTreeWidgetItem,QFileDialog,QCheckBox,QSizePolicy)
from engine_mac import KINDS


def style(dark):
    bg,card,fg,muted,edge,field,btn,main,accent,green=(
        ('#1f1f1f','#272727','#f4f4f3','#c1c0c0','#414141','#202020','#373737','#131313','#ff7066','#73d8aa')
        if dark else ('#ebeae4','#f8f7f2','#22272b','#585b5c','#d6d3ca','#fffef9','#e6e5df','#282d30','#be3126','#157254'))
    return f"""
    QWidget {{color:{fg};font-size:13px;}}
    QWidget#main,QDialog,QMenu,QMessageBox {{background:{bg}}}
    QFrame#card,QFrame#schedule {{background:{card};border-radius:18px;border:1px solid {edge}}}
    QLabel {{background:transparent}}
    QLabel#brand {{font-size:24px;font-weight:650}}
    QLabel#head {{font-size:17px;font-weight:600}}
    QLabel#caption {{color:{muted};font-size:12px}}
    QLabel#error {{color:{accent}}}
    QLabel#ok {{color:{green}}}
    QPushButton {{background:{btn};border-radius:13px;padding:7px 12px;border:1px solid transparent}}
    QPushButton#store {{text-align:left;background:transparent;border-radius:10px;padding:5px 10px}}
    QPushButton#chip {{padding:5px 6px;min-width:16px}}
    QPushButton#store:checked {{background:{btn}}}
    QPushButton:checked,QPushButton#chip:checked {{background:#da4036;color:white}}
    QPushButton#mainButton,QPushButton#secondary {{font-weight:600;font-size:17px;border-radius:43px}}
    QPushButton#mainButton,QPushButton#primary {{background:{main};color:white}}
    QPushButton:hover,QPushButton#store:hover,QPushButton#secondary:hover {{border-color:{muted}}}
    QPushButton#mainButton:hover,QPushButton#primary:hover {{background:#40464b}}
    QPushButton:focus {{border-color:{accent}}}
    QPushButton:pressed,QPushButton#mainButton:pressed {{background:#696868;color:white}}
    QPushButton:disabled {{color:{muted}}}
    QTreeWidget,QLineEdit,QComboBox,QTimeEdit,QListWidget,QPlainTextEdit {{background:{field};border:1px solid {edge};border-radius:9px;padding:6px;selection-background-color:#99463e;selection-color:white}}
    QTreeWidget::item,QListWidget::item {{height:27px}}
    QMenu::item {{padding:6px 16px}}
    QMenu::item:selected {{background:{btn}}}
    QMenu::item:disabled {{color:{muted}}}
    QMenu::separator {{height:1px;background:{edge};margin:4px 10px}}
    QCalendarWidget QWidget {{background:{card};font-size:12px;color:{fg}}}
    QCalendarWidget QToolButton {{background:transparent;color:{fg};font-weight:bold}}
    QCalendarWidget QAbstractItemView {{selection-background-color:{card};selection-color:{fg};alternate-background-color:{field}}}
    """


def label(text,name=None):
    l=QLabel(text)
    l.setTextFormat(Qt.PlainText)
    if name:l.setObjectName(name)
    return l


def button(text,fn,name=None):
    b=QPushButton(text)
    b.setCursor(Qt.PointingHandCursor)
    b.setAutoDefault(False)
    b.clicked.connect(lambda _:fn())
    if name:b.setObjectName(name)
    return b


def row(*items):
    layout=QHBoxLayout()
    for w in items:
        if w is None:layout.addStretch()
        else:layout.addWidget(w)
    return layout


def card(title,name='card'):
    w=QFrame()
    w.setObjectName(name)
    box=QVBoxLayout(w)
    box.setContentsMargins(18,15,18,15)
    box.setSpacing(6)
    box.addWidget(label(title,'head'))
    return w,box


class Ring(QWidget):
    def __init__(self):
        super().__init__()
        self.setFixedSize(116,116)
        self.value=0
        self.dark=False
        self.anim=QVariantAnimation(self)
        self.anim.setDuration(190)
        self.anim.setEasingCurve(QEasingCurve.OutCubic)
        self.anim.valueChanged.connect(self.draw_value)

    def set(self,value):
        self.anim.stop()
        self.anim.setStartValue(float(self.value))
        self.anim.setEndValue(float(max(0,min(100,value))))
        self.anim.start()

    def draw_value(self,n):
        self.value=n
        self.update()

    def paintEvent(self,event):
        with QPainter(self) as p:
            p.setRenderHint(QPainter.Antialiasing)
            r=QRectF(8,8,100,100)
            p.setPen(QPen(QColor('#111111' if self.dark else '#66574c'),9))
            p.drawEllipse(r)
            p.setPen(QPen(QColor('#f04439'),9,Qt.SolidLine,Qt.RoundCap))
            p.drawArc(r,90*16,-round(360*16*self.value/100))
            p.setPen(QColor('#fafafa' if self.dark else '#202529'))
            f=QFont(self.font())
            f.setPixelSize(25)
            f.setWeight(QFont.DemiBold)
            p.setFont(f)
            p.drawText(r,Qt.AlignCenter,f'{round(self.value)}%')


def schedule(cfg,changed):
    panel,box=card('Расписание','schedule')
    panel.setFixedWidth(318)
    box.setSpacing(7)
    kind=QComboBox()
    kind.addItems(list(KINDS.values()))
    kind.setCurrentText(KINDS.get(cfg.get('kind'),'Полное'))
    clock=QTimeEdit(QTime.fromString(cfg.get('time','23:00'),'HH:mm'))
    clock.setDisplayFormat('HH:mm')
    clock.setMinimumWidth(94)
    box.addLayout(row(kind,clock))
    days=QWidget()
    dl=QHBoxLayout(days)
    dl.setContentsMargins(0,0,0,0)
    dl.setSpacing(3)
    class DateGrid(QCalendarWidget):
        def paintCell(self,painter,rect,date):
            super().paintCell(painter,rect,date)
            if date.toString('yyyy-MM-dd') in cfg.get('dates',[]):
                painter.save()
                painter.setRenderHint(QPainter.Antialiasing)
                painter.setPen(Qt.NoPen)
                painter.setBrush(QColor('#d64236'))
                painter.drawRoundedRect(rect.adjusted(1,1,-1,-1),10,10)
                painter.setPen(QColor('white'))
                painter.drawText(rect,Qt.AlignCenter,str(date.day()))
                painter.restore()
    cal=DateGrid()
    cal.setFirstDayOfWeek(Qt.Monday)
    cal.setVerticalHeaderFormat(QCalendarWidget.NoVerticalHeader)
    cal.setHorizontalHeaderFormat(QCalendarWidget.ShortDayNames)
    cal.setGridVisible(False)
    cal.setMinimumHeight(190)
    cal.setSizePolicy(QSizePolicy.Ignored,QSizePolicy.Expanding)
    for d in (Qt.Saturday,Qt.Sunday):cal.setWeekdayTextFormat(d,QTextCharFormat())
    def toggle(date):
        key=date.toString('yyyy-MM-dd')
        dates=set(cfg.get('dates',[]))
        dates.symmetric_difference_update({key})
        cfg['dates']=sorted(dates)
        cal.updateCells()
        changed()
    cal.setSelectionMode(QCalendarWidget.SingleSelection)
    cal.clicked.connect(toggle)
    for num,name in enumerate(('Пн','Вт','Ср','Чт','Пт','Сб','Вс')):
        def switch(n=num):
            active=set(cfg.get('days',list(range(7))))
            active.symmetric_difference_update({n})
            cfg['days']=sorted(active)
            changed()
        b=button(name,switch,'chip')
        b.setCheckable(True)
        b.setChecked(num in cfg.get('days',list(range(7))))
        dl.addWidget(b)
    def display(active):
        for i,b in enumerate(tabs):b.setChecked(i==int(active))
        cal.setVisible(active)
        days.setVisible(not active)
    def show(active):
        cfg['bydate']=active
        display(active)
        changed()
    tabs=[button('Дни недели',lambda:show(False)),button('Даты',lambda:show(True))]
    for b in tabs:b.setCheckable(True)
    box.addLayout(row(*tabs))
    box.addWidget(cal)
    box.addWidget(days)
    box.addStretch()
    display(bool(cfg.get('bydate')))
    def edit(key,val):
        cfg[key]=val
        changed()
    kind.currentTextChanged.connect(lambda name:edit('kind',next(k for k,v in KINDS.items() if v==name)))
    clock.timeChanged.connect(lambda t:edit('time',t.toString('HH:mm')))
    for key,name in [('zip','Сжимать копии'),('changed','Только изменившиеся чаты'),('close','Закрывать Codex для копирования')]:
        cb=QCheckBox(name)
        cb.setChecked(cfg.get(key,key=='zip'))
        cb.toggled.connect(lambda value,k=key:edit(k,value))
        box.addWidget(cb)
    return panel


class ChatGptGuide(QDialog):
    def __init__(self,parent,copy_text,choose_zip):
        super().__init__(parent)
        base=Path(__file__).parent
        assets=base if getattr(sys,'frozen',False) else base.parent/'client'
        words=json.loads((assets/'TransferGuide.json').read_bytes())
        self.path=None
        self.setWindowTitle('Перенос из ChatGPT')
        self.setFixedSize(700,470)
        box=QVBoxLayout(self)
        box.setContentsMargins(24,18,24,18)
        box.setSpacing(9)
        def line(key,name=''):
            item=label(words[key],name)
            item.setWordWrap(True)
            return item
        def separator():
            bar=QFrame()
            bar.setFrameShape(QFrame.HLine)
            bar.setFixedHeight(1)
            box.addWidget(bar)
        box.addWidget(line('title','brand'))
        box.addWidget(line('intro','caption'))
        separator()
        box.addWidget(line('direct','head'))
        box.addWidget(line('directHelp'))
        box.addWidget(line('file','head'))
        def copy(request):
            self.first.setText(words['copyFirst'])
            self.second.setText(words['copySecond'])
            try:
                copy_text(words['prompt' if request else 'command'])
            except RuntimeError:
                note.setText(words['copyFailed'])
                return
            note.setText(words['note'])
            target=self.first if request else self.second
            target.setText(words['firstDone' if request else 'secondDone'])
        self.first=button(words['copyFirst'],lambda:copy(True))
        self.second=button(words['copySecond'],lambda:copy(False))
        for key,b in [('first',self.first),('second',self.second)]:
            b.setFixedWidth(191)
            box.addLayout(row(line(key),b))
        note=line('note','caption')
        box.addWidget(note)
        separator()
        def pick():
            path=choose_zip(self)
            if path:
                self.path=path
                self.accept()
        self.open_zip=button(words['open'],pick,'primary')
        self.open_zip.setFixedWidth(191)
        footer=QVBoxLayout()
        footer.addWidget(line('zip','head'))
        footer.addWidget(line('zipHelp','caption'))
        actions=QHBoxLayout()
        actions.addLayout(footer,1)
        actions.addWidget(self.open_zip)
        box.addLayout(actions)


class Picker(QDialog):
    def __init__(self,owner,lib,choice,mode):
        super().__init__(owner)
        self.setWindowTitle({'save':'Что копировать','restore':'Восстановление в Codex',
                             'backup':'Создание копии','gpt':'Перенос из ChatGPT'}[mode])
        self.setFixedSize(700,510)
        self.items=[]
        self.full=bool(choice.get('all'))
        self.mode=mode
        self.lib=lib
        box=QVBoxLayout(self)
        box.setContentsMargins(20,18,20,18)
        self.find=QLineEdit()
        self.find.setPlaceholderText('Найти чат, проект или пространство')
        box.addWidget(self.find)
        self.info=label('')
        box.addLayout(row(self.info,None,button('Выбрать всё',lambda:self.all(True)),button('Снять всё',lambda:self.all(False))))
        self.tree=QTreeWidget()
        self.tree.setHeaderHidden(True)
        self.tree.setUniformRowHeights(True)
        box.addWidget(self.tree)
        self.spaces={}
        self.groups={}
        for p in lib.get('Projects',[]):
            self.groups[p['Id']]=self.add(self.space(p),'projects',p['Id'],p['Name'])
        for c in lib.get('Chats',[]):
            if mode=='gpt':
                self.add(self.tree,'chats',c['Key'],f"{c['Title']}    ·    сообщений {c['Messages']}    ·    файлов {c['Files']}")
            else:
                container=self.groups.get(c.get('Project')) or self.space(c)
                prefix='★  ' if c.get('Pinned') else ''
                suffix='    ·    архив' if c.get('Archived') else ''
                self.add(container,'chats',c['Id'],prefix+c['Title']+suffix)
        for val in choice.get('extras',[]):self.add(self.tree,'extras',val,Path(val).name)
        for node,field,val in self.items:
            if val in choice.get(field,[]) or self.full and field!='extras':
                node.setCheckState(0,Qt.Checked)
        self.tree.expandToDepth(1)
        self.tree.itemChanged.connect(self.changed)
        self.find.textChanged.connect(self.filter)
        accept=dict(save='Сохранить выбор',backup='Начать копирование',restore='Восстановить в Codex',gpt='Перенести в Codex')
        self.ok=button(accept[mode],self.accept,'primary')
        extras=[]
        if mode in ('save','backup'):
            extras=[button('Добавить папку',lambda:self.extra(False)),button('Добавить ZIP',lambda:self.extra(True))]
        box.addLayout(row(*extras,None,button('Отмена',self.reject),self.ok))
        self.refresh()

    def space(self,obj):
        spaces=obj.get('Spaces',[])
        if not spaces:return self.tree
        key=spaces[0]['Id']
        if key not in self.spaces:self.spaces[key]=self.add(self.tree,'spaces',key,spaces[0]['Name'])
        return self.spaces[key]

    def add(self,parent,field,val,title):
        item=QTreeWidgetItem(parent,[title])
        flags=item.flags()|Qt.ItemIsUserCheckable
        if field in ('projects','spaces'):flags|=Qt.ItemIsAutoTristate
        item.setFlags(flags)
        item.setCheckState(0,Qt.Unchecked)
        self.items.append((item,field,val))
        return item

    def extra(self,zipped):
        path=QFileDialog.getOpenFileName(self,'Добавить архив','','ZIP (*.zip)')[0] if zipped else QFileDialog.getExistingDirectory(self,'Добавить папку')
        if path:
            node=self.add(self.tree,'extras',path,Path(path).name)
            node.setCheckState(0,Qt.Checked)

    def filter(self,text):
        for item,field,val in reversed(self.items):
            parent=item
            hit=False
            while parent:
                hit=hit or text.casefold() in parent.text(0).casefold()
                parent=parent.parent()
            item.setHidden(not hit and not any(not item.child(j).isHidden() for j in range(item.childCount())))
            if text and not item.isHidden():item.setExpanded(True)

    def changed(self,*_):
        self.full=False
        self.refresh()

    def all(self,value):
        self.tree.blockSignals(True)
        for node,_,_ in self.items:
            node.setCheckState(0,Qt.Checked if value else Qt.Unchecked)
        self.tree.blockSignals(False)
        self.full=value
        self.refresh()

    def choice(self):
        result=dict(chats=[],projects=[],spaces=[],extras=[])
        for node,field,val in self.items:
            if node.checkState(0)==Qt.Checked:result[field].append(val)
        if self.full and self.mode in ('save','backup'):
            return dict(all=True,extras=result['extras'])
        return result

    def refresh(self):
        count=sum(node.checkState(0)==Qt.Checked and not node.childCount() for node,_,_ in self.items)
        self.info.setText(f'Выбрано элементов: {count}')
        self.ok.setEnabled(count>0)
