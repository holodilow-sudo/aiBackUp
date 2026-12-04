"""Collapse redundant source roots by path, independently of access permissions."""
import copy,os,pathlib
from discover import canonical,inside
from backup_report import issue
P=pathlib.Path
def scope_reason(path,home=None,role='Project'):
 path=canonical(path);home=canonical(home or P.home());p=P(path)
 if p==P(p.anchor) or inside(home,path):return 'Весь диск, профиль Windows или родитель профиля'
 for key,fallback in [('WINDIR','C:/Windows'),('ProgramFiles','C:/Program Files'),('ProgramFiles(x86)','C:/Program Files (x86)'),('ProgramData','C:/ProgramData')]:
  protected=canonical(os.environ.get(key,fallback))
  if os.path.normcase(path)==os.path.normcase(protected):return 'Общий системный каталог Windows'
 if role in {'Dependency','Project','Resource'} and inside(path,canonical(os.environ.get('WINDIR','C:/Windows'))):return 'Системная зависимость Windows; устанавливается штатно'
 return None
def normalize_report(report):
 result=copy.deepcopy(report);original=dict(result['sources']);roles=result.get('roles',{})
 normalized={label:canonical(path) for label,path in original.items()}
 home=result.get('user_home') or str(P.home())
 manual=list(dict.fromkeys(canonical(p) for p in result.get('manual_exclusions',[])));result['manual_exclusions']=manual
 issues=result.setdefault('issues',[]);scope_exclusions=result.setdefault('scope_exclusions',[])
 issues[:]=[r for r in issues if r.get('code')!='USER_EXCLUSION' or any(os.path.normcase(r['path'])==os.path.normcase(p) for p in manual)]
 def record_scope(path,reason):
  if not any(os.path.normcase(r['path'])==os.path.normcase(path) for r in scope_exclusions):
   scope_exclusions.append({'path':path,'reason':reason})
   row=issue(path,'Автоматически исключён слишком широкий или системный источник: '+reason,'Discovery',True)
   row['code']='SKIPPED_UNSAFE_SOURCE';issues.append(row)
 def allowed(path,role):
  reason=scope_reason(path,home,role)
  if reason:record_scope(path,reason);return False
  return not any(inside(path,p) for p in manual)
 eligible={label:path for label,path in normalized.items() if allowed(path,roles.get(label,'Project'))}
 for c in result.get('candidates',[]):
  path=canonical(c.get('canonical') or c['path']);c['canonical']=path
  reason=scope_reason(path,home,c.get('role','Project'))
  if reason:c.update(blocked=True,block_reason=reason);record_scope(path,reason)
  c['manual_excluded']=any(inside(path,p) for p in manual)
 # Restore safe children if an aliased broad root swallowed them earlier.
 for c in sorted(result.get('candidates',[]),key=lambda c:len(c['canonical'])):
  path=c['canonical']
  if c.get('blocked') or c['manual_excluded']:continue
  if any(inside(path,parent) for parent in eligible.values()):continue
  role=c.get('role','Project');label=role;n=1
  while label in eligible:n+=1;label=role+str(n)
  eligible[label]=path;roles[label]=role
 for path in manual:
  if not any(r.get('code')=='USER_EXCLUSION' and os.path.normcase(r['path'])==os.path.normcase(path) for r in issues):
   row=issue(path,'Исключено пользователем из состава копии','Project',True);row['code']='USER_EXCLUSION';issues.append(row)
 chosen={};covered={}
 for label,path in sorted(eligible.items(),key=lambda item:len(item[1])):
  # A directory may be missing, inaccessible or replaced during discovery.
  # Containment must not depend on is_dir(): the archive reader handles access.
  parent=next((other for other,root in chosen.items() if inside(path,root)),None)
  if parent is None:chosen[label]=path;covered[label]=label
  else:covered[label]=parent
 result['sources']=chosen;result['roles']={label:roles.get(label,'Project') for label in chosen}
 merges=list(result.get('merged_sources',[]))
 for label,parent in covered.items():
  if label!=parent:
   row={'label':label,'path':original.get(label,path),'covered_by':parent,'parent_path':chosen[parent],'reason':'Already included through its parent or identical canonical path'}
   if row not in merges:merges.append(row)
 result['merged_sources']=merges
 for candidate in result.get('candidates',[]):
  path=canonical(candidate.get('canonical') or candidate['path']);candidate['canonical']=path
  parent=next((label for label,root in chosen.items() if inside(path,root)),None)
  if parent is not None and not candidate.get('blocked') and not candidate.get('manual_excluded'):candidate['covered_by']=parent
  else:candidate.pop('covered_by',None)
 # Preserve original roles for classification when a parent absorbs a source.
 identities={(c.get('canonical'),c.get('role')) for c in result.get('candidates',[])}
 for label,path in normalized.items():
  role=roles.get(label,'Project')
  if (path,role) not in identities:
   reason=scope_reason(path,home,role)
   c={'path':original[label],'canonical':path,'role':role,'evidence':'Исходный состав перед объединением','blocked':bool(reason),'manual_excluded':any(inside(path,p) for p in manual)}
   if reason:c['block_reason']=reason
   if label in covered:c['covered_by']=covered[label]
   result.setdefault('candidates',[]).append(c)
 return result
