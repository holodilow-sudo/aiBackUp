"""Local-only issue classification; never infers the contents of unreadable files."""
import csv,html,json,pathlib
P=pathlib.Path
def purpose(path,role='Project',directory=False):
 p=P(str(path));name=p.name.casefold();parts={x.casefold() for x in p.parts};role=role.rstrip('0123456789')
 if str(path)=='Codex / ChatGPT':return ('Согласованность данных работающего Codex','Взаимосвязанные файлы могут относиться к разным моментам; восстановление нужно проверять.','high')
 if role=='Discovery':return ('Поиск расположений Codex','Часть путей могла остаться необнаруженной.','high')
 if name in {'auth.json','.env','credentials.json'} or name.startswith('.env.'):
  return ('Данные входа или секретные параметры подключения','Может понадобиться повторный вход или настройка подключений.','high')
 if name in {'config.toml','.codex-global-state.json'} or name.endswith('.config.toml'):
  return ('Настройки Codex и расположения проектов','Может потребоваться восстановить настройки и пути вручную.','high')
 if name.startswith('state_') and any(x in name for x in ('.sqlite','.db')) or 'sessions' in parts or name in {'history.jsonl','session_index.jsonl'}:
  return ('Локальная история задач и состояние Codex','Часть истории, связей задач или состояния может отсутствовать.','high')
 if name in {'agents.md','skill.md'} or 'skills' in parts:
  return ('Инструкции пользователя или навыки','Могут отсутствовать правила работы или пользовательские навыки.','high')
 if name in {'cookies','login data','local state','preferences'}:
  return ('Состояние интерфейса или авторизации','Может потребоваться повторный вход и настройка интерфейса.','normal')
 if role in {'Tools','Components','Application','Installer'}:
  return ('Программа, библиотека или инструмент','Соответствующий компонент можно установить заново; файлы приложения не заменяют установку.','normal')
 if p.suffix.casefold() in {'.py','.ps1','.cmd','.bat','.js','.ts','.sh','.exe'}:
  return ('Программа или служебный сценарий проекта','Может не работать связанный рабочий процесс; точное назначение без чтения неизвестно.','high')
 if role in {'Profile','StateDB','Interface'}:
  return ('Данные профиля Codex' if role!='Interface' else 'Данные интерфейса Codex','Может потребоваться восстановление части состояния; точное содержимое не определено.','normal')
 if directory:return ('Папка проекта или внешняя зависимость','Вложенные файлы могли не сохраниться; их перечень и назначение неизвестны.','high')
 return ('Файл проекта или внешняя зависимость','Соответствующий материал может отсутствовать; точное содержимое без чтения неизвестно.','normal')
def issue(path,reason,role='Project',directory=False,action='Пропущено',detail=None):
 what,impact,importance=purpose(path,role,directory)
 row={'path':str(path),'reason':reason,'action':action,'purpose':what,'impact':impact,'importance':importance,'purpose_basis':'Категория по расположению и имени; это не прочитанное содержимое','directory':directory}
 if detail is not None:row['detail']=detail
 return row
def save(directory,issues,summary,discovery=None):
 directory=P(directory);directory.mkdir(parents=True,exist_ok=True)
 for name,value in [('issues.json',issues),('RESULT.json',summary)]:
  (directory/name).write_text(json.dumps(value,ensure_ascii=False,indent=2),encoding='utf-8')
 if discovery is not None:(directory/'discovery.json').write_text(json.dumps(discovery,ensure_ascii=False,indent=2),encoding='utf-8')
 with (directory/'issues.csv').open('w',encoding='utf-8-sig',newline='') as f:
  w=csv.writer(f,delimiter=';');w.writerow(['Путь','Причина','Действие','Назначение (по метаданным)','Последствия','Важность'])
  for r in issues:w.writerow([r[k] for k in ('path','reason','action','purpose','impact','importance')])
 esc=lambda v:html.escape(str(v),quote=True)
 heading={'COMPLETE':'Доступные локальные данные сохранены','PARTIAL':'Архив создан с замечаниями','EMPTY':'Данные не скопированы; сохранён только отчёт','FAILED':'Архив не завершён'}.get(summary['status'],summary['status'])
 body=''.join('<tr>'+''.join('<td>'+esc(r[k])+'</td>' for k in ('path','reason','action','purpose','impact'))+'</tr>' for r in sorted(issues,key=lambda x:0 if x['importance']=='high' else 1))
 document='''<!doctype html><html lang="ru"><meta charset="utf-8"><title>Отчёт архивации Codex</title><style>body{font:16px Segoe UI,Arial;margin:30px;color:#202a35}table{border-collapse:collapse;width:100%}td,th{border:1px solid #ccd5df;padding:9px;text-align:left;vertical-align:top;overflow-wrap:anywhere}th{background:#edf3f9}p{max-width:1100px}.note{padding:14px;background:#fff4d3}</style><h1>'''+esc(heading)+'</h1><p>Скопировано файлов: '+esc(summary.get('files',0))+'. Объём: '+esc(round(summary.get('source_bytes',0)/1e9,3))+' ГБ. Замечаний: '+str(len(issues))+'.</p><p class="note">Назначение указано по имени и расположению. Содержимое недоступных файлов не читалось. «Полный» означает полноту обнаруженного состава, а не всех возможных данных ПК. Файлы записывались прямо в архив в разное время; при работающем Codex согласованность всего профиля не гарантируется.</p><p>При переносе на другой ПК установите Codex, проверьте пути и выполните вход. Копия файлов не переносит регистрацию Windows-приложения, системное хранилище паролей и облачные данные. Перед удалением оригиналов выполните пробное восстановление.</p><table><thead><tr><th>Путь</th><th>Причина</th><th>Действие</th><th>Для чего нужен файл</th><th>Влияние на восстановление</th></tr></thead><tbody>'+body+'</tbody></table><p>Подробная карта: discovery.json. Проверка файлов: Meta/verify_extracted.py. Данные и пути в этом отчёте приватны.</p></html>'
 (directory/'ОТЧЁТ.html').write_text(document,encoding='utf-8')
