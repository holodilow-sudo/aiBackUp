"""Offline metadata discovery for the current Windows account; no Codex process launched."""
import os,pathlib,re,shutil,sqlite3,subprocess,json,tomllib
from discover import canonical,inside,store_installation
from backup_report import issue
from source_map import normalize_report,scope_reason
P=pathlib.Path
ENV_KEYS=('CODEX_HOME','CODEX_SQLITE_HOME','CODEX_INSTALL_DIR','APPDATA','LOCALAPPDATA')
def registry_metadata():
 result={'environment':{},'installs':[]}
 if os.name!='nt':return result
 import winreg as w
 for scope,hive,key in [('machine',w.HKEY_LOCAL_MACHINE,r'SYSTEM\CurrentControlSet\Control\Session Manager\Environment'),('user',w.HKEY_CURRENT_USER,'Environment')]:
  try:
   with w.OpenKey(hive,key) as h:
    for name in ENV_KEYS:
     try:value,kind=w.QueryValueEx(h,name)
     except OSError:continue
     if isinstance(value,str):result['environment'].setdefault(name,[]).append({'scope':scope,'value':value})
  except OSError:pass
 for hive in (w.HKEY_CURRENT_USER,w.HKEY_LOCAL_MACHINE):
  for flags in (w.KEY_WOW64_64KEY,w.KEY_WOW64_32KEY):
   try:
    with w.OpenKey(hive,r'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall',0,w.KEY_READ|flags) as h:
     for i in range(w.QueryInfoKey(h)[0]):
      try:
       with w.OpenKey(h,w.EnumKey(h,i)) as app:
        name=w.QueryValueEx(app,'DisplayName')[0]
        if not isinstance(name,str) or 'codex' not in name.casefold():continue
        record={'Name':name}
        for key in ('InstallLocation','DisplayVersion','Publisher'):
         try:record[key]=w.QueryValueEx(app,key)[0]
         except OSError:pass
        if 'openai' not in str(record.get('Publisher','')).casefold() and name.casefold() not in {'codex','openai codex'}:continue
        if record not in result['installs']:result['installs'].append(record)
      except OSError:continue
   except OSError:continue
 return result
def discover_all(user=None,environment=None,registry=None,platform_metadata=True,progress=lambda value:None):
 ancestor_boundary=P(user).parent if user is not None else None
 user=P(user or P.home());env=dict(os.environ if environment is None else environment);env.setdefault('USERPROFILE',str(user))
 reg=registry_metadata() if registry is None else registry
 report={'version':3,'application_version':'3.2','user_home':str(user),'scope':'Текущий пользователь Windows; локальные настройки, базы и ссылки. Облачные данные не скачиваются.','candidates':[],'sources':{},'roles':{},'issues':[],'installed_apps':[],'environment_sources':[]}
 seen=set()
 unreadable=set()
 def probe(path,test):
  try:return test(path)
  except OSError as exc:
   if path not in unreadable:
    report['issues'].append(issue(str(path),str(exc),'Discovery'))
    unreadable.add(path)
   return False
 report['backup_edges']=[]
 def edge(owner,target):
  if store_installation(target):return
  report['backup_edges'].append({'From':str(owner),'To':canonical(target)})
 def expand(value):
  value=str(value)
  if value.startswith('~'):value=str(user)+value[1:]
  for _ in range(5):
   updated=re.sub(r'%([^%]+)%',lambda m:next((str(v) for k,v in env.items() if k.casefold()==m[1].casefold()),m[0]),value)
   if updated==value:break
   value=updated
  return P(value)
 def env_values(name):
  rows=[]
  if env.get(name):rows.append(('process',env[name]))
  for item in reversed(reg.get('environment',{}).get(name,[])):rows.append((item['scope'],item['value']))
  return rows
 def add(path,role,evidence):
  if not isinstance(path,(str,P)):return
  path=expand(path)
  if store_installation(path):return
  if not path.is_absolute():
   report['issues'].append(issue(str(path),'Относительный путь нельзя однозначно разрешить без исходного рабочего каталога','Discovery'));return
  key=(os.path.normcase(str(path)),role)
  if key in seen:return
  seen.add(key)
  blocked=bool(scope_reason(str(path),str(user),role))
  system=P(env.get('WINDIR','C:/Windows'))
  if role in {'Dependency','Project','Resource'} and inside(str(path),str(system)):blocked=True
  report['candidates'].append({'path':str(path),'canonical':canonical(path),'role':role,'evidence':evidence,'blocked':blocked,'available':probe(path,P.exists)})
  # normalize_report records one canonical exclusion for each unsafe path.
 homes=[(user/'.codex','Штатный профиль')]
 for scope,value in env_values('CODEX_HOME'):
  report['environment_sources'].append({'name':'CODEX_HOME','scope':scope,'path':str(expand(value))});homes.insert(0,(expand(value),'CODEX_HOME: '+scope))
 homes=list({str(path):(path,evidence) for path,evidence in homes}.values())
 if not any(probe(p,P.is_dir) for p,_ in homes):report['issues'].append(issue(user/'.codex','Профиль Codex не найден','Discovery',True))
 configs=[];db_roots=set();project_paths=[]
 def examine_settings(settings,origin,home,owner=None):
  def resource(path,reason):
   add(path,'Resource',reason)
   if owner is not None:edge(owner,expand(path))
  projects=settings.get('projects',{})
  if isinstance(projects,dict):
   for path in projects:
    if isinstance(path,str) and expand(path).is_absolute():project_paths.append((path,'config.toml: projects'))
  value=settings.get('sqlite_home')
  if isinstance(value,str):db_roots.add(str(expand(value)));add(value,'StateDB','sqlite_home: '+origin)
  def walk(value,key=''):
   if isinstance(value,dict):
    for k,v in value.items():
     if k=='projects':continue
     walk(v,k)
   elif isinstance(value,list):
    for v in value:walk(v,key)
   elif isinstance(value,str) and key=='sqlite_home':
    db_roots.add(str(expand(value)));add(value,'StateDB','sqlite_home: '+origin)
   elif isinstance(value,str) and key in {'path','cwd','command','args','instructions_file','model_instructions_file','log_dir','certificate','ca_file','cert_file'}:
    if key=='args' and value.startswith('--') and '=' in value:value=value.split('=',1)[1]
    if expand(value).is_absolute():resource(value,'Путь из настроек: '+key)
    elif key=='command':
     executable=shutil.which(value,path=env.get('PATH',''))
     if executable:resource(executable,'Инструмент подключения из PATH')
  walk(settings)
 progress(5)
 for home,evidence in homes:
  if not probe(home,P.is_dir):
   if evidence!='Штатный профиль':report['issues'].append(issue(home,'Указанный профиль недоступен','Discovery',True))
   continue
  add(home,'Profile',evidence);db_roots.add(str(home))
  try:config_paths=[home/'config.toml']+list(home.glob('*.config.toml'))
  except OSError:config_paths=[home/'config.toml']
  for config in config_paths:
   if not probe(config,P.exists):continue
   try:
    with config.open('rb') as f:data=tomllib.load(f)
    examine_settings(data,config.name,home);configs.append(config.name)
   except (OSError,ValueError):report['issues'].append(issue(config,'Настройки не прочитаны; часть зависимостей могла остаться неизвестной','Discovery'))
  state=home/'.codex-global-state.json'
  if probe(state,P.exists):
   try:
    data=json.loads(state.read_bytes());known=False
    projects=data.get('local-projects')
    if isinstance(projects,dict):
     known=True
     for item in projects.values():
      if isinstance(item,dict) and isinstance(item.get('rootPaths'),list):
       for path in item['rootPaths']:
        if isinstance(path,str):project_paths.append((path,'Реестр проектов интерфейса'))
    for key in ('electron-saved-workspace-roots','active-workspace-roots'):
     if isinstance(data.get(key),list):
      known=True
      for path in data[key]:
       if isinstance(path,str):project_paths.append((path,key))
    if not known:report['issues'].append(issue(state,'Неизвестная схема реестра проектов; использованы другие доступные источники','Discovery'))
   except (OSError,ValueError,TypeError):report['issues'].append(issue(state,'Реестр проектов не прочитан','Discovery'))
 for scope,value in env_values('CODEX_SQLITE_HOME'):db_roots.add(str(expand(value)));add(value,'StateDB','CODEX_SQLITE_HOME: '+scope)
 progress(15)
 for root in sorted(db_roots):
  folder=P(root)
  if not folder.is_absolute():continue
  try:databases=list(folder.glob('state_*.sqlite'))
  except OSError:report['issues'].append(issue(folder,'Не удалось найти базы задач','Discovery',True));continue
  for db in databases:
   con=None
   try:
    con=sqlite3.connect(db.resolve().as_uri()+'?mode=ro',uri=True,timeout=2)
    columns={r[1] for r in con.execute('pragma table_info(threads)')}
    if 'cwd' not in columns:report['issues'].append(issue(db,'Неизвестная схема базы задач','Discovery'));continue
    for (cwd,) in con.execute('select distinct cwd from threads'):
     if isinstance(cwd,str):project_paths.append((cwd,'Рабочие каталоги из '+db.name))
   except (OSError,sqlite3.Error):report['issues'].append(issue(db,'Пути задач не прочитаны из базы','Discovery'))
   finally:
    if con is not None:con.close()
 progress(25)
 processed_projects=set()
 for path,evidence in project_paths:
  if (path,evidence) in processed_projects:continue
  processed_projects.add((path,evidence))
  add(path,'Project',evidence)
  folder=expand(path)
  if not folder.is_absolute():continue
  if probe(folder,P.is_file):folder=folder.parent
  # Codex instruction inheritance can refer to ancestors of a saved cwd.
  # Inspect only known marker names; never include an arbitrary parent tree.
  for ancestor in [folder]+list(folder.parents):
   if ancestor_boundary is not None and not inside(str(ancestor),str(ancestor_boundary)):break
   for name in ('AGENTS.md','AGENTS.override.md'):
    instruction=ancestor/name
    if probe(instruction,P.is_file):
     add(instruction,'Resource','Инструкция в родителе рабочего каталога');edge(folder,instruction)
   if probe(ancestor/'.codex/config.toml',P.is_file):
    project_config=ancestor/'.codex/config.toml';add(project_config,'Resource','Локальные настройки проекта');edge(folder,project_config)
    try:
     with project_config.open('rb') as f:settings=tomllib.load(f)
     examine_settings(settings,str(project_config),ancestor,folder)
    except (OSError,ValueError):report['issues'].append(issue(project_config,'Локальные настройки проекта не прочитаны','Discovery'))
   git=ancestor/'.git'
   if probe(git,P.exists):
    add(ancestor,'Project','Корень Git для рабочего каталога')
    edge(folder,ancestor)
    if probe(git,P.is_file):
     try:
      text=git.read_text(encoding='utf-8').strip()
      if text.startswith('gitdir:'):
       target=P(text.split(':',1)[1].strip())
       if not target.is_absolute():target=ancestor/target
       add(str(target.resolve()),'Dependency','Метаданные Git worktree')
       edge(ancestor,target)
       common=target/'commondir'
       if common.is_file():
        common_target=P(common.read_text(encoding='utf-8').strip())
        if not common_target.is_absolute():common_target=target/common_target
        add(str(common_target.resolve()),'Dependency','Общие данные Git worktree')
        edge(ancestor,common_target)
     except (OSError,UnicodeError):report['issues'].append(issue(git,'Внешние метаданные Git не определены','Discovery'))
    break
 roaming=expand(env.get('APPDATA') or user/'AppData/Roaming');local=expand(env.get('LOCALAPPDATA') or user/'AppData/Local')
 standard=[('Interface',roaming/'Codex'),('Tools',user/'.cache/codex-runtimes/codex-primary-runtime'),('Components',local/'OpenAI/Codex')]
 for scope,value in env_values('APPDATA'):standard.append(('Interface',expand(value)/'Codex'))
 for scope,value in env_values('LOCALAPPDATA'):standard.append(('Components',expand(value)/'OpenAI/Codex'))
 for role,path in standard:
  if probe(path,P.exists):add(path,role,'Штатное расположение '+role)
 for scope,value in env_values('CODEX_INSTALL_DIR'):add(value,'Installer','CODEX_INSTALL_DIR: '+scope)
 for app in reg.get('installs',[]):
  report['installed_apps'].append(app)
  if app.get('InstallLocation'):add(app['InstallLocation'],'Application','Регистрация установки Windows')
 progress(40)
 if platform_metadata and os.name=='nt':
  command="[Console]::OutputEncoding=[Text.UTF8Encoding]::new();Get-AppxPackage | Where-Object {$_.Name -match '^OpenAI.*(Codex|ChatGPT)'} | Select-Object Name,InstallLocation,Version,PackageFamilyName | ConvertTo-Json -Compress"
  try:
   process=subprocess.run(['powershell.exe','-NoProfile','-Command',command],capture_output=True,text=True,encoding='utf-8',errors='replace',timeout=20,creationflags=subprocess.CREATE_NO_WINDOW)
   if process.returncode:raise OSError()
   apps=json.loads(process.stdout) if process.stdout.strip() else []
   for app in apps if isinstance(apps,list) else [apps]:
    report['installed_apps'].append(app)
    if app.get('InstallLocation'):add(app['InstallLocation'],'Application','Пакет приложения Windows')
    family=app.get('PackageFamilyName','')
    if isinstance(family,str) and family and '/' not in family and '\\' not in family:
     interface=local/'Packages'/family/'LocalCache/Roaming/Codex'
     if probe(interface,P.exists):add(interface,'Interface','Данные пакета Windows')
  except (OSError,ValueError,subprocess.TimeoutExpired):report['issues'].append(issue('Windows: установленные пакеты','Не удалось получить сведения об установленном приложении','Discovery'))
  executable=shutil.which('codex')
  if executable:add(executable,'Application','Исполняемый файл из PATH')
 # Automatic link closure reads names/attributes, never document contents.
 sources={};roles={};canonical_roots={};queue=[];counts={}
 priority={'Profile':0,'StateDB':1,'Interface':2,'Project':3,'Resource':4,'Tools':5,'Components':6,'Application':7,'Installer':8,'Dependency':9}
 def enqueue(candidate):
  if candidate['blocked'] or not candidate['available']:return
  path=candidate['canonical'];p=P(path)
  for key,root in canonical_roots.items():
   if inside(path,root):
    candidate['covered_by']=key;return
  role=candidate['role'];counts[role]=counts.get(role,0)+1;label=role+('%02d'%counts[role] if counts[role]>1 else '')
  # Parent roots were ordered first. Dependency parents can absorb earlier roots;
  # keep them as separate sources and prune overlap after the closure.
  sources[label]=path;roles[label]=role;canonical_roots[label]=path;candidate['covered_by']=label;queue.append((label,p))
 for c in sorted(report['candidates'],key=lambda c:(len(c['canonical']),priority.get(c['role'],10))):enqueue(c)
 progress(55)
 visited=set();links=[]
 def scan(path,label):
  try:
   with os.scandir(path) as entries:
    for entry in entries:
     if roles[label]=='Profile' and P(path)==P(sources[label]) and (entry.name in {'.sandbox','.sandbox-bin','.sandbox-secrets'} or entry.name.startswith('.codex-provisioning-')):continue
     if roles[label]=='Interface' and entry.name in {'Cache','Code Cache','GPUCache','DawnGraphiteCache','DawnWebGPUCache','GrShaderCache','ShaderCache','component_crx_cache'}:continue
     if roles[label]=='Interface' and entry.name.casefold()=='zxcvbndata' and P(entry.path)==P(sources[label])/'web'/'Codex'/'ZxcvbnData':continue
     try:
      st=entry.stat(follow_symlinks=False)
      if getattr(st,'st_reparse_tag',0) in (0xA0000003,0xA000000C):links.append(entry.path)
      elif entry.is_dir(follow_symlinks=False):scan(entry.path,label)
     except OSError:pass # Archive stage records precise access issues.
  except OSError:pass
 last_percent=55
 while queue:
  percent=55+int(30*len(visited)/max(1,len(visited)+len(queue)))
  if percent>last_percent:progress(percent);last_percent=percent
  label,path=queue.pop(0);key=os.path.normcase(str(path))
  if key in visited:continue
  visited.add(key)
  if probe(path,P.is_dir):scan(path,label)
  while links:
   link=links.pop();target=canonical(link)
   edge(link,target)
   if any(inside(target,r) for r in sources.values()):continue
   if len(sources)>=512:
    report['issues'].append(issue(link,'Лимит 512 внешних корней: дальнейшее раскрытие ссылок прекращено','Discovery'));continue
   before=len(report['candidates']);add(target,'Dependency','Цель ссылки '+link)
   if len(report['candidates'])>before:enqueue(report['candidates'][-1])
 # Remove duplicate/nested roots, keeping provenance in candidates.
 chosen=[]
 for label,path in sorted(sources.items(),key=lambda kv:len(kv[1])):
  covered=next((l for l,r in chosen if inside(path,r)),None)
  if covered:
   for c in report['candidates']:
    if c.get('covered_by')==label:c['covered_by']=covered
  else:chosen.append((label,path))
 report['sources']=dict(chosen);report['roles']={l:roles[l] for l,_ in chosen}
 if not report['sources']:report['issues'].append(issue('Codex','Не обнаружено ни одного источника локальных данных','Discovery'))
 progress(85)
 return normalize_report(report)
