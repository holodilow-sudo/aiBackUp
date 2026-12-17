"""Ai BackUp for macOS. A single worker owns all copy and restore jobs."""
import datetime as dt
import json
import os
from pathlib import Path
import queue
import sys
import tempfile
import threading
import time
from concurrent.futures import ThreadPoolExecutor

from PySide6.QtCore import Qt, QTimer, QUrl, QLocale, QLockFile, QVariantAnimation, QEasingCurve
from PySide6.QtGui import QIcon, QPainter, QPixmap, QColor, QPen, QDesktopServices
from PySide6.QtWidgets import (QApplication,QWidget,QLabel,QMenu,QDialog,QVBoxLayout,QHBoxLayout,QFileDialog,
    QMessageBox,QSystemTrayIcon,QListWidget,QPlainTextEdit,QInputDialog,QCheckBox,QLineEdit)

import engine_mac as e
import system_mac as system
from widgets_mac import Ring,style,label,button,row,card,Picker,ChatGptGuide,schedule

BACK='Копирование'
REST='Восстановление'
STORES=['Локальная папка','Облако','Сетевая папка']


def icon(dark=False,angle=0):
    pix=QPixmap(64,64)
    pix.fill(Qt.transparent)
    with QPainter(pix) as p:
        p.setRenderHint(QPainter.Antialiasing)
        p.setBrush(QColor('#222326' if dark else '#fbfaf5'))
        p.setPen(QPen(QColor('#e6493c'),5))
        p.drawEllipse(4,4,56,56)
        p.setPen(QPen(QColor('#ffffff' if dark else '#242529'),4,Qt.SolidLine,Qt.RoundCap))
        p.drawLine(32,16,32,40)
        p.drawLine(21,27,32,16)
        p.drawLine(43,27,32,16)
        p.drawLine(21,46,43,46)
        if angle:
            p.setPen(QPen(QColor('#f4b7aa'),5))
            p.drawArc(4,4,56,56,angle*16,110*16)
    return QIcon(pix)


def text(value):
    return json.dumps(value,ensure_ascii=False,indent=2).encode('utf-8')


def modal(parent,title):
    d=QDialog(parent)
    d.setWindowTitle(title)
    d.setFixedSize(640,450)
    layout=QVBoxLayout(d)
    layout.setContentsMargins(18,18,18,18)
    return d,layout


def journal_text(r):
    lines=[r['status'],r.get('date',''),*r.get('titles',[])]
    if r.get('kind'):lines.append('Тип копии · '+e.KINDS[r['kind']])
    if r.get('size') is not None:lines.append(f"Исходные файлы · {r['size']/e.BLOCK:.2f} МБ")
    if r.get('archive') is not None:lines.append(f"Архив · {r['archive']/e.BLOCK:.2f} МБ")
    for k,name in [('Chats','Чаты'),('Projects','Проекты'),('VerifiedFiles','Проверено файлов'),
                   ('Duplicates','Дубликаты'),('Skipped','Пропущено')]:
        if k in r.get('result',{}):lines.append(f"{name} · {r['result'][k]}")
    if r.get('folder'):lines.extend(['',r['folder']])
    if r.get('warnings'):lines.extend(['','Замечания',*map(str,r['warnings'])])
    return '\n'.join(lines)


class Window(QWidget):
    def __init__(self,test=False):
        super().__init__()
        self.test=test
        self.setObjectName('main')
        self.setWindowTitle('Ai BackUp')
        self.setFixedSize(860,510)
        self.pool=ThreadPoolExecutor(max_workers=1)
        self.background=ThreadPoolExecutor(max_workers=2)
        self.messages=queue.Queue()
        self.mutex=threading.Lock()
        self.busy=False
        self.exiting=False
        self.counter=0
        self.result=None
        self.note=None
        self.last_check=0
        self.connected={}
        self.log={BACK:[],REST:[]}
        self.base=e.BASE
        self.path=self.base/'settings.json'
        self.cfg={'days':list(range(7)),'zip':True,'choice':{'all':True}}
        warning=''
        if not test:
            try:
                if self.path.is_file():self.cfg.update(json.loads(self.path.read_bytes()))
                for title in self.log:
                    f=self.base/(title+'.json')
                    if f.is_file():self.log[title]=json.loads(f.read_bytes())
            except (OSError,ValueError,TypeError):
                warning='Не удалось прочитать настройки или журнал.'
        self.tray=QSystemTrayIcon(self)
        self.menu=QMenu(self)
        self.tray.setContextMenu(self.menu)
        self.tray.activated.connect(lambda why:self.front() if why==QSystemTrayIcon.DoubleClick else None)
        self.tray.messageClicked.connect(self.check)
        self.build()
        self.make_menu()
        self.theme(self.cfg.get('dark',False))
        self.details(warning or 'Готово к копированию','error' if warning else '')
        self.render_storage()
        self.render_last()
        self.timer=QTimer(self)
        self.timer.timeout.connect(self.tick)
        self.timer.start(65)
        if not test:
            self.tray.show()
            self.probe()
            QTimer.singleShot(5000,lambda:self.check(False))
        if self.cfg.get('enabled'):self.expand(True,False)

    def build(self):
        outer=QVBoxLayout(self)
        outer.setContentsMargins(20,12,20,20)
        outer.setSpacing(13)
        self.calendar=button('○  ▦',self.switch)
        self.theme_button=button('☀',lambda:self.theme(not self.dark))
        for b in (self.calendar,self.theme_button):
            b.setCheckable(True)
            b.setFixedSize(58,32)
        self.calendar.setAccessibleName('Расписание')
        self.theme_button.setAccessibleName('Сменить тему')
        outer.addLayout(row(label('Ai BackUp','brand'),None,self.calendar,self.theme_button))
        body=QHBoxLayout()
        body.setSpacing(14)
        outer.addLayout(body)
        front=QWidget()
        self.front_area=front
        front.setFixedWidth(820)
        body.addWidget(front)
        side=QVBoxLayout(front)
        side.setContentsMargins(0,0,0,0)
        side.setSpacing(20)
        top=QHBoxLayout()
        top.setSpacing(18)
        side.addLayout(top)
        storage,box=card('Хранилище')
        top.addWidget(storage,1)
        self.stores=[]
        for i in range(3):
            b=button('',lambda n=i:self.location(n),'store')
            b.setCheckable(True)
            b.setFixedHeight(54)
            b.setSizePolicy(b.sizePolicy().Policy.Ignored,b.sizePolicy().Policy.Fixed)
            self.stores.append(b)
            box.addWidget(b)
        self.speed=button('Проверить скорость',self.measure)
        self.speed.setFixedHeight(44)
        box.addStretch()
        box.addWidget(self.speed)
        copy,box=card('Копирование')
        top.addWidget(copy,1)
        self.ring=Ring()
        self.status=label('')
        self.status.setWordWrap(True)
        self.status.setFixedWidth(218)
        box.addStretch()
        box.addLayout(row(self.ring,None,self.status))
        box.addStretch()
        self.last=label('','caption')
        self.journal_button=button('Журнал',lambda:self.journal(self.last_kind))
        self.last_kind=BACK
        box.addLayout(row(self.last,None,self.journal_button))
        self.create=button('↑    Создать копию',lambda:self.choose(False),'mainButton')
        self.recover=button('↶    Восстановить',self.restore,'secondary')
        for b in (self.create,self.recover):b.setFixedHeight(100)
        actions=row(self.create,self.recover)
        actions.setSpacing(20)
        side.addLayout(actions)
        self.panel=schedule(self.cfg,self.revise)
        body.addWidget(self.panel)
        self.panel.hide()
        self.slide=QVariantAnimation(self)
        self.slide.setDuration(230)
        self.slide.setEasingCurve(QEasingCurve.InOutCubic)
        self.slide.valueChanged.connect(lambda n:self.setFixedWidth(int(n)))
        self.target_width=860
        self.slide.finished.connect(self.finish_slide)

    def finish_slide(self):
        self.panel.setVisible(self.calendar.isChecked())
        self.setFixedWidth(self.target_width)
        if not self.calendar.isChecked():
            self.front_area.setFixedWidth(820)
            self.status.setFixedWidth(218)
            self.render_last()

    def make_menu(self):
        menu=self.menu
        self.locked=[]
        def action(name,fn,lock=True):
            a=menu.addAction(name)
            a.triggered.connect(lambda _:fn())
            if lock:self.locked.append(a)
            return a
        action('Открыть',self.front,False)
        action('Что копировать…',lambda:self.choose(True))
        action('Создать резервную копию',lambda:self.choose(False))
        action('Восстановить в Codex…',self.restore)
        action('Перенести чаты из ChatGPT…',self.import_zip)
        menu.addSeparator()
        action('Журнал копирования…',lambda:self.journal(BACK),False)
        action('Журнал восстановления…',lambda:self.journal(REST),False)
        self.login=action('Запускать при входе',self.startup)
        self.login.setCheckable(True)
        self.login.setChecked(not self.test and system.LOGIN.exists())
        action('Сменить тему',lambda:self.theme(not self.dark),False)
        self.update_action=action('Проверить обновления…',self.check)
        action('Сообщить о проблеме…',self.report,False)
        menu.addSeparator()
        action('Завершить Ai BackUp',self.quit)

    def startup(self):
        try:system.login(self.login.isChecked())
        except Exception as exc:
            self.login.setChecked(system.LOGIN.exists())
            self.details(str(exc),'error')
            self.front()

    def save(self):
        if self.test:return
        try:system.save(self.path,text(self.cfg))
        except OSError:self.details('Не удалось записать настройки. Проверьте доступ к библиотеке пользователя.','error')

    def revise(self):
        self.cfg['since']=dt.datetime.now().strftime('%Y-%m-%d %H:%M')
        self.save()

    def switch(self):
        self.cfg['enabled']=self.calendar.isChecked()
        self.expand(self.cfg['enabled'],True)
        self.revise()

    def expand(self,on,animate):
        self.calendar.setChecked(on)
        self.calendar.setText('▦  ●' if on else '○  ▦')
        self.slide.stop()
        w=1192 if on else 860
        if on:
            bounds=self.screen().availableGeometry()
            w=max(1000,min(w,bounds.width()-4))
            self.front_area.setFixedWidth(w-372)
            self.status.setFixedWidth(218-(1192-w)//2)
            if w<1130:self.last.setText(self.cfg.get('last','Копий пока нет'))
            if self.x()+w>bounds.right():self.move(max(bounds.left(),bounds.right()-w),self.y())
            self.panel.show()
        self.target_width=w
        if animate:
            self.slide.setStartValue(self.width())
            self.slide.setEndValue(w)
            self.slide.start()
        else:
            self.finish_slide()

    def theme(self,dark):
        self.dark=dark
        self.cfg['dark']=dark
        self.theme_button.setChecked(not dark)
        self.theme_button.setText('●  ☾' if dark else '☀  ●')
        self.ring.dark=dark
        self.setStyleSheet(style(dark))
        self.menu.setStyleSheet(style(dark))
        self.tray.setIcon(icon(dark))
        self.setWindowIcon(icon(dark))
        self.ring.update()
        self.save()

    def details(self,msg,state=''):
        self.status.setObjectName(state)
        self.status.setText(msg[:134]+('…' if len(msg)>134 else ''))
        self.status.style().unpolish(self.status)
        self.status.style().polish(self.status)
        self.tray.setToolTip('Ai BackUp '+e.VERSION+' · '+msg[:70])

    def front(self):
        self.showNormal()
        self.raise_()
        self.activateWindow()

    def closeEvent(self,event):
        if self.exiting or self.test:event.accept()
        else:
            event.ignore()
            self.hide()

    def quit(self):
        if self.busy:return
        self.exiting=True
        self.timer.stop()
        self.tray.hide()
        self.pool.shutdown(wait=False,cancel_futures=True)
        self.background.shutdown(wait=False,cancel_futures=True)
        QApplication.quit()

    def render_last(self):
        self.last.setText('Последняя копия · '+self.cfg.get('last','ещё не создана'))

    def storage(self):
        return self.cfg.get('paths',{}).get(str(self.cfg.get('active',0)),'')

    def render_storage(self):
        for i,b in enumerate(self.stores):
            path=self.cfg.get('paths',{}).get(str(i),'')
            ok=self.connected.get(path)
            b.setChecked(bool(path) and self.cfg.get('active')==i)
            b.setText(STORES[i]+('     ✓' if b.isChecked() else '')+'\n'+
                      b.fontMetrics().elidedText(path or 'Папка не выбрана',Qt.ElideMiddle,295).replace('&','&&'))
            b.setToolTip(path)
            b.setIcon(self.dot(ok))

    @staticmethod
    def dot(ok):
        pix=QPixmap(16,16)
        pix.fill(Qt.transparent)
        with QPainter(pix) as p:
            p.setRenderHint(QPainter.Antialiasing)
            p.setPen(Qt.NoPen)
            p.setBrush(QColor('#16875d' if ok else '#ef5245' if ok is False else '#999999'))
            p.drawEllipse(4,4,8,8)
        return QIcon(pix)

    def probe(self):
        if getattr(self,'probing',False):return
        paths=set(self.cfg.get('paths',{}).values())
        self.probing=True
        def probe():
            return {p:os.path.isdir(p) and os.access(p,os.R_OK|os.W_OK|os.X_OK) for p in paths}
        self.background.submit(probe).add_done_callback(lambda f:self.messages.put(('probe',f)))

    def location(self,i):
        self.render_storage()
        if i==2:
            q=QMessageBox(self)
            q.setWindowTitle('Сетевая папка')
            q.setText('Если сервер уже подключён, выберите папку на нём.')
            connect=q.addButton('Подключить сервер…',QMessageBox.ActionRole)
            mounted=q.addButton('Выбрать папку…',QMessageBox.AcceptRole)
            q.addButton('Отмена',QMessageBox.RejectRole)
            q.exec()
            if q.clickedButton()==connect:
                address,ok=QInputDialog.getText(self,'Сервер SMB','Введите адрес сервера и общей папки',text='smb://')
                if not ok:return
                url=QUrl(address)
                if url.scheme()!='smb' or not url.host() or url.userInfo():
                    return self.details('Укажите адрес SMB без пароля. Учётные данные запросит Finder.','error')
                if not QDesktopServices.openUrl(url):return self.details('Не удалось открыть сервер в Finder.','error')
                QMessageBox.information(self,'Сетевая папка','Завершите подключение в Finder, затем выберите папку на сервере.')
            elif q.clickedButton()!=mounted:return
        initial=['~','~/Library/CloudStorage','/Volumes'][i]
        selected=QFileDialog.getExistingDirectory(self,STORES[i],self.cfg.get('paths',{}).get(str(i),os.path.expanduser(initial)))
        if not selected:return
        self.cfg.setdefault('paths',{})[str(i)]=selected
        self.cfg['active']=i
        self.save()
        self.speed.setText('Проверить скорость')
        self.render_storage()
        self.probe()

    def progress(self,stage,value):
        with self.mutex:self.note=(stage,value)

    def decide(self,conflict):
        event=threading.Event()
        box=[]
        self.messages.put(('conflict',(conflict,event,box)))
        event.wait()
        return box[0]

    def ask(self,obj):
        c,event,box=obj
        self.front()
        q=QMessageBox(self)
        q.setWindowTitle('Чат уже есть в Codex')
        q.setTextFormat(Qt.PlainText)
        q.setText(c['Title']+'\n\n'+('История совпадает.' if c['Match'] else 'Не удалось подтвердить совпадение истории.'))
        duplicate=q.addButton('Создать дубликат',QMessageBox.ActionRole)
        skip=q.addButton('Пропустить',QMessageBox.AcceptRole)
        q.addButton('Отмена',QMessageBox.RejectRole)
        q.exec()
        box.append(True if q.clickedButton()==duplicate else False if q.clickedButton()==skip else None)
        event.set()

    def run(self,title,job,done,kind=None):
        if self.busy:return
        self.busy=True
        self.ring.set(0)
        self.details(title)
        for obj in [self.create,self.recover,self.speed,self.panel,self.calendar,*self.stores,*self.locked]:obj.setEnabled(False)
        def finish(f):
            self.messages.put(('done',(f,done,kind)))
        self.pool.submit(job).add_done_callback(finish)

    def complete(self,obj):
        f,done,kind=obj
        with self.mutex:self.note=None
        self.busy=False
        for w in [self.create,self.recover,self.speed,self.panel,self.calendar,*self.stores,*self.locked]:w.setEnabled(True)
        self.tray.setIcon(icon(self.dark))
        try:
            self.ring.set(0)
            self.details('Готово к копированию')
            done(f.result())
        except InterruptedError:self.details('Операция отменена')
        except Exception as exc:
            if kind==BACK:self.last_check=time.monotonic()+285
            msg=str(exc) or type(exc).__name__
            if isinstance(exc,PermissionError):msg='Нет доступа. Проверьте разрешения macOS для выбранной папки.'
            if kind:self.record(kind,dict(status='Ошибка · '+msg,warnings=[str(exc)]),True)
            else:self.details(msg,'error')

    def tick(self):
        if self.busy:
            with self.mutex:note,self.note=self.note,None
            if note:
                self.details(note[0])
                self.ring.set(note[1])
            self.counter+=1
            if self.counter%3==0:self.tray.setIcon(icon(self.dark,1+self.counter*8%360))
        while not self.messages.empty():
            key,obj=self.messages.get()
            if key=='done':self.complete(obj)
            if key=='conflict':self.ask(obj)
            if key=='probe':
                self.probing=False
                if not obj.exception():
                    self.connected=obj.result()
                    self.render_storage()
            if key=='update':self.update_ready(*obj)
        if self.test or self.busy or QApplication.activeModalWidget():return
        if time.monotonic()-self.last_check<15:return
        self.last_check=time.monotonic()
        self.probe()
        slot=e.due(self.cfg,dt.datetime.now())
        if slot:
            if self.storage():self.backup(self.cfg['choice'],slot)
            else:self.details('Для запуска по расписанию выберите папку хранения.')

    def record(self,kind,value,error=False):
        value['date']=dt.datetime.now().strftime('%d.%m.%Y %H:%M:%S')
        if value.get('folder') and kind==BACK:
            self.cfg['last']=value['date'][:16]
            self.render_last()
            self.save()
        self.last_kind=kind
        entries=self.log[kind]
        entries.insert(0,dict(date=value['date'],title=value['status'],detail=journal_text(value)))
        del entries[150:]
        self.ring.set(0 if error else 100)
        self.details(value['status'],'error' if error else '' if value.get('warnings') else 'ok')
        if not self.test:
            try:system.save(self.base/(kind+'.json'),text(entries))
            except OSError:self.details('Не удалось записать журнал. Результат доступен до выхода.','error')
            if not self.isVisible():self.tray.showMessage('Ai BackUp',value['status'])

    def journal(self,kind):
        self.front()
        d,l=modal(self,'Журнал копирования' if kind==BACK else 'Журнал восстановления')
        rows=QListWidget()
        viewer=QPlainTextEdit()
        viewer.setReadOnly(True)
        data=self.log[kind]
        for x in data:rows.addItem(x['date']+'    '+x['title'])
        rows.currentRowChanged.connect(lambda n:viewer.setPlainText(data[n]['detail']) if n>=0 else None)
        if data:rows.setCurrentRow(0)
        else:viewer.setPlainText('Пока нет записей.')
        l.addWidget(rows)
        l.addWidget(viewer)
        l.addLayout(row(None,button('Закрыть',d.accept)))
        d.exec()

    def measure(self):
        root=self.storage()
        def measured(s):
            self.speed.setText(f'Запись {s[0]:.1f}   ·   Чтение {s[1]:.1f} МБ/с')
        self.run('Проверяем скорость записи и чтения',lambda:e.speed(root),measured)

    def choose(self,save):
        self.front()
        if not save and not self.storage():return self.details('Сначала выберите папку в разделе «Хранилище».')
        def choose(lib):
            d=Picker(self,lib,self.cfg['choice'],'save' if save else 'backup')
            if d.exec():
                self.cfg['choice']=d.choice()
                self.save()
                if not save:self.backup(d.choice())
                else:self.details('Выбор для расписания сохранён')
        self.run('Ищем чаты, проекты и пространства',lambda:e.catalog(e.HOME),choose)

    def backup(self,choice,slot=None):
        store=self.storage()
        config=self.cfg.copy()
        def task():
            if not system.closed(bool(slot and config.get('close'))):return None
            return e.backup(e.HOME,store,choice,config,self.progress,bool(slot))
        def done(out):
            if out is None:
                self.details('Закройте Codex и ChatGPT через ⌘Q. '+('Повтор через 15 секунд.' if slot else 'Повторите копирование.'))
                return
            if slot:
                self.cfg['slot']=slot
                self.save()
            self.record(BACK,out)
        self.run('Подготовка копии',task,done,BACK)

    def restore(self):
        self.front()
        folder=QFileDialog.getExistingDirectory(self,'Выберите папку с копиями',self.storage())
        if not folder:return
        errors=[]
        def choose(points):
            if not points:return self.details('Нет завершённых копий. '+(errors[0] if errors else 'Проверьте выбранную папку.'),'error')
            d,l=modal(self,'Восстановление из копии')
            rows=QListWidget()
            for item in points:
                name=', '.join(item.get('Titles') or []) or item['Computer']
                rows.addItem(item['stamp']+'    '+name+'    ·    '+item['User'])
            rows.setCurrentRow(0)
            l.addWidget(rows)
            ext=QCheckBox('Включить ссылки на исходные пути при извлечении файлов')
            l.addWidget(ext)
            if errors:l.addWidget(label('Копий с ошибками при поиске: '+str(len(errors)),'error'))
            l.addLayout(row(button('Отмена',d.reject),None,button('Извлечь файлы…',lambda:d.done(2)),button('Выбрать чаты…',d.accept,'primary')))
            action=d.exec()
            if not action:return
            point=points[rows.currentRow()]
            if action==2:
                parent=QFileDialog.getExistingDirectory(self,'Извлечь в новую папку внутри…')
                allow=ext.isChecked()
                if parent:self.run('Извлечение файлов',lambda:e.extract(point,parent,allow,self.progress),lambda r:self.record(REST,r),REST)
            else:self.pick_restore(point)
        self.run('Ищем копии в папке и подпапках',lambda:e.points(folder,errors),choose,REST)

    def pick_restore(self,point):
        def read():
            with e.stage(point,self.progress) as (root,manifest):
                return e.import_codex.run(dict(Mode='list',Home=str(e.HOME),Root=str(root),Hash=point['sha']))
        def choose(lib):
            if not lib['Chats'] and not lib['Projects']:
                return self.details('В этой копии доступны только файлы. Нажмите «Извлечь файлы».')
            d=Picker(self,lib,dict(all=True),'restore')
            if d.exec():
                selected=d.choice()
                key=dict(Chats=selected['chats'],Projects=selected['projects'])
                def task():
                    with e.stage(point,self.progress) as (root,m):
                        parent=self.prepare()
                        return e.apply(root,e.HOME,parent,point['path'],key,self.decide,self.progress)
                self.run('Возвращаем чаты в Codex',task,lambda r:self.record(REST,r),REST)
        self.run('Читаем состав копии',read,choose,REST)

    def prepare(self):
        if not system.closed():raise ValueError('Закройте Codex и ChatGPT через ⌘Q и повторите операцию.')
        e.DEFAULT_DEST.mkdir(parents=True,exist_ok=True)
        return e.DEFAULT_DEST.resolve()

    def import_zip(self):
        self.front()
        guide=ChatGptGuide(self,QApplication.clipboard().setText,
                           lambda owner:QFileDialog.getOpenFileName(owner,'Выберите экспорт ChatGPT','','ZIP (*.zip)')[0])
        if not guide.exec():return
        path=guide.path
        def select(lib):
            d=Picker(self,lib,{},'gpt')
            if d.exec():
                keys=d.choice()['chats']
                self.run('Переносим чаты',lambda:e.transfer(path,lib['Digest'],keys,e.HOME,self.prepare(),self.decide,self.progress),
                         lambda r:self.record(REST,r),REST)
        self.run('Читаем экспорт ChatGPT',lambda:e.chatgpt_import.run(dict(Zip=path,Mode='list')),select,REST)

    def report(self):
        self.front()
        d,l=modal(self,'Сообщить о проблеме')
        l.addWidget(label('Опишите, что произошло. Не добавляйте личные данные и содержимое чатов.'))
        field=QPlainTextEdit()
        l.addWidget(field)
        l.addWidget(label('GitHub откроет черновик. После отправки текст будет доступен публично.'))
        l.addLayout(row(None,button('Отмена',d.reject),button('Открыть черновик',d.accept,'primary')))
        if d.exec():
            from urllib.parse import urlencode
            query=urlencode(dict(title='Ai BackUp · macOS '+system.TAG,body=field.toPlainText()))
            QDesktopServices.openUrl(QUrl(system.SITE+'/issues/new?'+query))

    def check(self,manual=True):
        if self.test:return
        self.background.submit(system.latest).add_done_callback(lambda f:self.messages.put(('update',(manual,f))))

    def update_ready(self,manual,f):
        if f.exception():
            if manual:
                self.front()
                self.details('Не удалось проверить обновления. Проверьте соединение с GitHub.','error')
            return
        release=f.result()
        if not manual:
            if release:self.tray.showMessage('Ai BackUp','Доступна версия '+release[0])
            return
        self.front()
        if not release:return self.details('Установлена последняя версия для Mac')
        if QMessageBox.question(self,'Обновление Ai BackUp','Скачать и проверить обновление '+release[0]+'?')!=QMessageBox.Yes:return
        def show(path):
            self.details('Архив проверен. Завершите Ai BackUp и замените приложение в «Программах».')
            QDesktopServices.openUrl(QUrl.fromLocalFile(str(path.parent)))
        self.run('Обновление',lambda:system.update(release,self.progress),show)


def main():
    test='--self-test' in sys.argv
    QLocale.setDefault(QLocale(QLocale.Russian,QLocale.Russia))
    app=QApplication(sys.argv[:1])
    app.setApplicationName('Ai BackUp')
    app.setQuitOnLastWindowClosed(False)
    app.setStyle('Fusion')
    if not test:
        e.BASE.mkdir(parents=True,exist_ok=True)
        lock=QLockFile(str(e.BASE/'app.lock'))
        if not lock.tryLock(0):return 0
    w=Window(test)
    if '--tray' not in sys.argv or not QSystemTrayIcon.isSystemTrayAvailable():w.show()
    if test:
        from smoke_mac import run
        return run(app,w)
    return app.exec()


if __name__=='__main__':sys.exit(main())
