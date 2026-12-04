"""Metadata-only local discovery. Never opens auth files or project documents."""
import json,os,pathlib,shutil,sqlite3,sys,subprocess,tomllib
P=pathlib.Path
def clean(p):
 s=str(p)
 return '\\\\'+s[8:] if s.startswith('\\\\?\\UNC\\') else s.removeprefix('\\\\?\\')
def canonical(p):return clean(os.path.realpath(p))
def store_installation(path):
 p=pathlib.PureWindowsPath(os.path.normpath(clean(path)))
 if not p.is_absolute() or len(p.drive)!=2 or p.drive[1]!=':':return False
 parts=tuple(part.casefold() for part in p.parts[1:3])
 return parts[:1]==('windowsapps',) or parts in (('program files','windowsapps'),('program files (x86)','windowsapps'))
def inside(p,root):
 try:return os.path.commonpath([os.path.abspath(p),os.path.abspath(root)]).casefold()==os.path.abspath(root).casefold()
 except ValueError:return False
def minimal_roots(paths):
 result=[]
 for p in sorted({canonical(p) for p in paths if p},key=len):
  if not any(inside(p,r) for r in result):result.append(p)
 return result
def inspect(home=None,platform_metadata=True):
 user=P.home();home=P(os.path.expandvars(os.path.expanduser(str(home or os.environ.get('CODEX_HOME') or user/'.codex'))))
 report={'platform':sys.platform,'home':str(home),'projects':[],'workdirs':[],'warnings':[], 'components':[],'installed_apps':[]}
 report['scope']='Текущий пользователь Windows; локальные метаданные. Без запуска Codex, без загрузки облачных данных.'
 report['profile_candidates']=[str(p) for p in dict.fromkeys([home,user/'.codex']) if p.is_dir()]
 report['missing_paths']=[]
 if not home.is_absolute() or not home.is_dir():
  report['warnings'].append('Профиль не найден. Укажите папку .codex кнопкой «Другой профиль».')
  report.update(executables={},data_roots=[])
  return report
 if sys.platform!='win32':report['warnings'].append('Приложение и перенос проверены только на Windows.')
 state=home/'.codex-global-state.json'
 if state.is_file():
  try:
   data=json.loads(state.read_bytes());projects=data.get('local-projects',{})
   if 'local-projects' not in data:report['warnings'].append('Реестр local-projects отсутствует. Использованы доступные рабочие корни и база задач; проверьте состав.')
   if not isinstance(projects,dict):raise ValueError()
   for pid,item in projects.items():
    if not isinstance(item,dict):continue
    for path in item.get('rootPaths',[]):
     if isinstance(path,str) and P(path).is_absolute():report['projects'].append({'project_id':pid,'name':str(item.get('name','Проект')),'path':path,'canonical':canonical(path),'exists':P(path).is_dir()})
   for key in ('electron-saved-workspace-roots','active-workspace-roots'):
    paths=data.get(key,[])
    if isinstance(paths,list):
     for path in paths:
      if isinstance(path,str) and P(path).is_absolute():report['projects'].append({'project_id':key,'name':'Рабочая папка','path':path,'canonical':canonical(path),'exists':P(path).is_dir()})
   del data
  except (OSError,ValueError,TypeError):report['warnings'].append('Не удалось прочитать реестр проектов этой версии. Добавьте папки вручную.')
 else:report['warnings'].append('Реестр проектов не найден: используются config.toml и база задач. Проверьте состав.')
 config=home/'config.toml'
 if config.is_file():
  try:
   with config.open('rb') as f:settings=tomllib.load(f)
   trusted=settings.get('projects',{})
   if isinstance(trusted,dict):
    for path in trusted:
     if isinstance(path,str) and P(path).is_absolute():report['projects'].append({'project_id':'config','name':'Папка из config.toml','path':path,'canonical':canonical(path),'exists':P(path).is_dir()})
   del settings
  except (OSError,ValueError):report['warnings'].append('config.toml недоступен или имеет неизвестный формат.')
 db_home=P(os.path.expandvars(os.path.expanduser(str(os.environ.get('CODEX_SQLITE_HOME') or home))))
 if not db_home.is_absolute():
  report['warnings'].append('CODEX_SQLITE_HOME задан относительным путём: используйте абсолютный путь.');db_home=home
 try:dbs=sorted(db_home.glob('state_*.sqlite'),key=lambda p:p.stat().st_mtime,reverse=True)
 except OSError:dbs=[];report['warnings'].append('Каталог базы задач недоступен.')
 if dbs:
  try:
   con=sqlite3.connect(dbs[0].resolve().as_uri()+'?mode=ro',uri=True,timeout=2)
   cols={r[1] for r in con.execute('pragma table_info(threads)')}
   if {'id','cwd'}<=cols:
    for tid,cwd in con.execute('select id,cwd from threads'):
     if isinstance(cwd,str) and P(clean(cwd)).is_absolute():report['workdirs'].append({'thread_id':tid,'path':clean(cwd),'canonical':canonical(clean(cwd)),'exists':P(clean(cwd)).is_dir()})
   else:report['warnings'].append('Неизвестная схема базы: пути задач проверьте средствами установленного Codex.')
   con.close()
  except (sqlite3.Error,OSError):report['warnings'].append('База задач недоступна. История не изменялась.')
  finally:
   if 'con' in locals():con.close()
 else:report['warnings'].append('База задач не найдена. Неизвестные рабочие папки добавьте вручную.')
 report['components'].append({'label':'Profile','path':str(home),'required':True,'movable':False})
 if db_home.resolve()!=home.resolve() and db_home.is_dir():report['components'].append({'label':'StateDB','path':str(db_home),'required':True,'movable':False})
 for label,path in [('Interface',P(os.environ.get('APPDATA') or user/'AppData/Roaming')/'Codex'),('Tools',user/'.cache/codex-runtimes/codex-primary-runtime'),('Components',P(os.environ.get('LOCALAPPDATA') or user/'AppData/Local')/'OpenAI/Codex')]:
  if path.is_dir():report['components'].append({'label':label,'path':str(path),'required':False,'movable':False})
 report['executables']={'codex':shutil.which('codex'),'seven_zip':shutil.which('7z')}
 if not report['executables']['codex']:
  bins=list((user/'AppData/Local/OpenAI/Codex/bin').glob('*/codex.exe'))
  if bins:report['executables']['codex']=str(max(bins,key=lambda p:p.stat().st_mtime))
 if platform_metadata and sys.platform=='win32':
  command="[Console]::OutputEncoding=[Text.UTF8Encoding]::new();Get-AppxPackage | Where-Object {$_.Name -match '^OpenAI.*(Codex|ChatGPT)'} | Select-Object Name,InstallLocation,Version,PackageFamilyName | ConvertTo-Json -Compress"
  try:
   result=subprocess.run(['powershell.exe','-NoProfile','-Command',command],capture_output=True,text=True,encoding='utf-8',errors='replace',timeout=15,creationflags=subprocess.CREATE_NO_WINDOW)
   if result.returncode==0 and result.stdout.strip():
    found=json.loads(result.stdout);report['installed_apps']=found if isinstance(found,list) else [found]
  except (OSError,ValueError,subprocess.TimeoutExpired):report['warnings'].append('Расположение установленного пакета проверьте средствами Codex; файлы программы не изменялись.')
  if not any(c['label']=='Interface' for c in report['components']):
   for app in report['installed_apps']:
    family=app.get('PackageFamilyName','')
    if not isinstance(family,str) or '/' in family or '\\' in family:continue
    folder=P(os.environ.get('LOCALAPPDATA') or user/'AppData/Local')/'Packages'/family/'LocalCache/Roaming/Codex'
    if folder.is_dir():
     report['components'].append({'label':'Interface','path':str(folder),'required':False,'movable':False});break
   else:
    if report['installed_apps']:report['warnings'].append('Профиль интерфейса не найден в штатных местах. Нестандартную папку можно добавить вручную.')
 candidates=[p['canonical'] for p in report['projects'] if p['exists']]
 report['missing_paths']=sorted({p['path'] for p in report['projects']+report['workdirs'] if not p['exists']})
 if report['missing_paths']:report['warnings'].append('Не найдены ранее использованные папки: '+str(len(report['missing_paths']))+'. Подключите диски или проверьте карту.')
 excluded=[str(user),str(home),str(user/'AppData'),os.environ.get('WINDIR','C:/Windows'),os.environ.get('ProgramFiles','C:/Program Files')]
 for item in report['workdirs']:
  path=P(item['canonical'])
  if item['exists'] and str(path)!=path.anchor and not any(inside(str(path),x) for x in excluded if x!=str(user)) and str(path).casefold()!=str(user).casefold():candidates.append(str(path))
 safe=[]
 for candidate in candidates:
  path=P(candidate)
  if str(path)==path.anchor or str(path).casefold()==str(user).casefold() or any(inside(str(path),canonical(x)) for x in excluded if x!=str(user)):
   report['warnings'].append('Системный или слишком широкий корень не включён автоматически. Уточните его назначение.');continue
  safe.append(str(path))
 report['data_roots']=minimal_roots(safe)
 for root in report['data_roots']:
  if root.casefold() in {str(user).casefold(),str(user/'Documents').casefold()}:
   report['warnings'].append('Обнаружен слишком широкий рабочий корень. Уточните состав вручную.')
 report['note']='Это карта ссылок и расположений. Размеры и содержимое документов не исследовались. Реестр не заменяет проверку облачных и внешних зависимостей.'
 return report
if __name__=='__main__':
 report=inspect()
 if len(sys.argv)>1:P(sys.argv[1]).write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8');print('Локальная карта сохранена.')
 else:print(json.dumps({'projects':len(report['projects']),'workdirs':len(report['workdirs']),'data_roots':len(report['data_roots']),'warnings':report['warnings']},ensure_ascii=False))
