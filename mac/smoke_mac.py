"""Exercise the actual bundled application with synthetic fixtures only."""
import os
from pathlib import Path
import tempfile
import time

from PySide6.QtWidgets import QCalendarWidget
from PySide6.QtCore import QDate
from widgets_mac import Picker
import engine_mac as e


def run(app,w):
    def wait(ms):
        end=time.perf_counter()+ms/1000
        while time.perf_counter()<end:
            app.processEvents()
            time.sleep(.005)
    def grab(obj,name):
        wait(250)
        assert obj.isVisible()
        shot=obj.grab()
        assert not shot.isNull()
        if 'AIB_TEST_SHOTS' in os.environ:assert shot.save(str(Path(os.environ['AIB_TEST_SHOTS'])/(name+'.png')))
    try:
        import restore_records
        assert Path(restore_records.__file__).with_name('history-template.sql').is_file()
        grab(w,'main')
        w.calendar.click()
        wait(390)
        assert w.panel.isVisible() and w.width()==1192
        w.panel.findChild(QCalendarWidget).clicked.emit(QDate.currentDate())
        w.cfg['bydate']=True
        for b in w.panel.findChildren(type(w.calendar)):
            if b.text()=='Даты':b.click()
        w.theme_button.click()
        assert w.dark
        grab(w,'schedule')
        w.calendar.click()
        wait(350)
        w.theme_button.click()
        assert not w.panel.isVisible() and w.width()==860
        assert any('ChatGPT' in a.text() for a in w.menu.actions())
        example=dict(Projects=[dict(Id='project',Name='Пример проекта')],
                     Chats=[dict(Id='one',Title='Первый чат',Project='project'),
                            dict(Id='two',Title='Второй чат',Project='project')])
        d=Picker(w,example,dict(chats=['one']),'backup')
        d.show()
        assert d.choice()['chats']==['one'] and not d.choice()['projects']
        grab(d,'picker')
        d.all(False)
        assert not d.ok.isEnabled()
        d.close()
        with tempfile.TemporaryDirectory() as tmp:
            root=Path(tmp).resolve()
            home=root/'profile'
            home.mkdir()
            store=root/'storage'
            store.mkdir()
            doc=root/'проверка.txt'
            doc.write_bytes(b'validated'*1024)
            w.run('Проверка',lambda:e.backup(home,store,dict(extras=[str(doc)]),{},w.progress),
                  lambda result:w.record('Копирование',result))
            for n in range(120):
                wait(100)
                if not w.busy:break
            assert not w.busy and w.status.text()=='Скопировано без ошибок',w.status.text()
            point=e.points(store)[0]
            unpacked=e.extract(point,root,False,lambda *_:None)
            assert next(Path(unpacked['folder']).rglob('*.txt')).read_bytes()==doc.read_bytes()
        print('GUI and compressed roundtrip OK',flush=True)
        return 0
    finally:
        w.quit()
