"""Build the local chat picker from Codex metadata and on-disk transcripts."""
import datetime
import json
import os
import re
from pathlib import Path
import sqlite3
import uuid
import io
from functools import lru_cache
from rollouts import open_rollout
from sqlite_paths import readonly_uri
from links import io_path
import sidebar_spaces

from discover import clean as local_path, store_installation
from links import clean as archive_path

ATTACHMENT_PATH_FIELDS = ("path", "file_path", "filePath", "localPath", "local_path", "imagePath", "image_path")

def document_references(text):
    """The desktop client lists user-supplied documents before the request body."""
    header="# Files mentioned by the user:"
    if not isinstance(text,str) or not text.lstrip().startswith(header):return
    offset=text.index(header)+len(header)
    after_file=False
    for line in text[offset:].splitlines(keepends=True):
        if after_file and line.strip()=='Image attachment: true':
            after_file=False
        elif line.strip():
            match=re.fullmatch(r'## ([^:\r\n]+): ([^\r\n]+)',line.rstrip('\r\n'))
            if not match:break
            path=match[2]
            after_file=True
            if os.path.isabs(archive_path(path)) and Path(archive_path(path)).name.casefold()==match[1].casefold():
                yield offset+match.start(2),offset+match.end(2),path
        offset+=len(line)


def catalog(home, sources, archive=None, progress=None, selected_ids=None, selected_files=None):
    clean=archive_path if archive is not None else local_path
    home = Path(home)
    projects, chats, index = {}, {}, {}
    state_contexts={}
    rollout_contexts={}
    issues = 0

    def project(key, name, roots):
        entry = projects.setdefault(key, {"Id": key, "Name": name or key, "Roots": []})
        for path in roots:
            if isinstance(path, str) and os.path.isabs(clean(path)) and not store_installation(path) and clean(path) not in entry["Roots"]:
                entry["Roots"].append(clean(path))
        return entry

    def chat(key):
        return chats.setdefault(key, {"Id": key, "Title": "", "Project": "", "Paths": set(),
                                      "Files": set(), "History":set(), "Attachments":set(), "Children": set(), "Updated": 0, "Pinned": False,
                                      "Archived": False, "Metadata": set(), "Guardian": False, "Parents": set()})

    state = {}
    try:
        state = json.loads((home / ".codex-global-state.json").read_bytes())
    except FileNotFoundError:
        pass
    except (OSError, ValueError):
        issues += 1
    if not isinstance(state, dict):
        state = {}
        issues += 1
    if not archive:
        try:
            sidebar_spaces.read_live(state, home)
        except (sqlite3.Error, OSError, ValueError):
            issues += 1
    local_projects = state.get("local-projects")
    for key, item in (local_projects if isinstance(local_projects,dict) else {}).items():
        if isinstance(item, dict):
            project(key, item.get("name"), item.get("rootPaths") or [])
    for root in state.get("electron-saved-workspace-roots") or []:
        if isinstance(root,str) and os.path.isabs(clean(root)) and not any(
                os.path.normcase(clean(root)) in {os.path.normcase(p) for p in entry["Roots"]}
                for entry in projects.values()):
            project(root,Path(root).name or root,[root])
    try:
        with (home / "session_index.jsonl").open(encoding="utf-8-sig") as stream:
            for line in stream:
                try:
                    row = json.loads(line)
                    if row.get("id") and row.get("thread_name"):
                        index[row["id"]] = row["thread_name"]
                except (ValueError, AttributeError):
                    issues += 1
    except FileNotFoundError:
        pass
    except (UnicodeError, OSError):
        issues += 1

    def db_rows(db, table, wanted):
        columns = {row[1] for row in db.execute("pragma table_info("+table+")")}
        fields = [field for field in wanted.split() if field in columns]
        if fields:
            for values in db.execute("select "+",".join(fields)+" from "+table):
                yield dict(zip(fields, values))

    def linked_path(entry, path):
        if isinstance(path,str) and os.path.isabs(clean(path)) and not store_installation(path):
            entry["Paths"].add(str(Path(clean(path))))

    def attachment(entry,path):
        if isinstance(path,str) and os.path.isabs(clean(path)) and not store_installation(path):
            entry["Attachments"].add(str(Path(clean(path))))
            linked_path(entry,path)

    original_home=archive.original(home) if archive else home
    profile_root=original_home.parent if original_home and original_home.name.casefold()==".codex" else None
    def workspace_path(path):
        if not isinstance(path,str) or store_installation(path):return None
        value=Path(clean(path))
        if not value.is_absolute() or '..' in value.parts:return None
        # A drive root or the entire Windows profile can be a process cwd.
        # Neither identifies the user's project. Explicit roots and attachments are recorded separately.
        if value==Path(value.anchor) or value==profile_root:return
        if profile_root and value in profile_root.parents:return
        system=os.environ.get('SystemRoot')
        if system and value.is_relative_to(Path(system)):return
        return value

    @lru_cache(maxsize=None)
    def available_path(path,directory):
        if archive:
            saved=archive.saved(path)
            return saved in (archive.directories if directory else archive.entries) or saved in archive.links
        try:
            target=Path(io_path(path))
            return target.is_dir() if directory else target.is_file()
        except OSError:return False

    def attachments(entry, value):
        if isinstance(value,list):
            for part in value:attachments(entry,part)
        elif isinstance(value,dict):
            kind=str(value.get("type","")).lower()
            if kind in ("localimage","local_image","localaudio","local_audio","fileattachment","file_attachment","attachment","input_file"):
                for field in ATTACHMENT_PATH_FIELDS:
                    attachment(entry,value.get(field))
            if kind=="user_message":
                for path in value.get("local_images") or []:attachment(entry,path)
            for field in ("text","message"):
                for _,_,path in document_references(value.get(field)):
                    attachment(entry,path)
            for part in value.values():
                if isinstance(part,(dict,list)):attachments(entry,part)

    roots = {home} | {Path(row["Path"]) for row in sources if row["Role"] == "StateDB"}
    databases=set()
    referenced_rollouts=set()
    def databases_named(root,pattern):
        return sorted(root.glob(pattern)) if archive is None else archive.databases_named(root,pattern)

    def connect(file):
        return sqlite3.connect(readonly_uri(file),uri=True,timeout=2) if archive is None else archive.connect(file)

    for root in sorted(roots):
        for file in databases_named(root,"thread_history_*.sqlite"):
            try:
                db=connect(file)
                try:
                    for table in ("thread_items","thread_turns","thread_realtime_items"):
                        if db.execute("select 1 from sqlite_master where type='table' and name=?",(table,)).fetchone():
                            for tid, in db.execute("select distinct thread_id from "+table):
                                if tid:
                                    chat(tid)["History"].add(str(file))
                    fields={r[1] for r in db.execute('pragma table_info(thread_items)')}
                    if {'thread_id','item_type','item_json'}<=fields:
                        for tid,payload in db.execute("select thread_id,item_json from thread_items where item_type='userMessage'"):
                            if tid and payload:attachments(chat(tid),json.loads(payload))
                    databases.add(str(file))
                finally:
                    db.close()
            except (OSError,sqlite3.Error,ValueError):
                issues+=1
        for file in databases_named(root,"state_*.sqlite"):
            try:
                db = connect(file)
                try:
                    databases.add(str(file))
                    for row in db_rows(db,"projects","id name"):
                        if row.get("id"):
                            project(row["id"],row.get("name"),[])
                    for row in db_rows(db,"project_roots","project_id path"):
                        if row.get("project_id"):
                            project(row["project_id"],None,[row.get("path")])
                    section_names={r["id"]:r["name"] for r in db_rows(db,"thread_sections","id name")
                                   if r.get("id") and r.get("name")}
                    for row in db_rows(db,"threads","id title name cwd archived updated_at is_pinned project_id thread_section_id rollout_path attached_thread_parent_id thread_source source history_mode has_user_event"):
                        if not row.get("id"):
                            continue
                        if selected_ids is not None and row["id"] not in selected_ids:continue
                        item = chat(row["id"])
                        item["Metadata"].add(str(file))
                        item["Guardian"] |= row.get("thread_source") == "guardian_review"
                        source = row.get("source")
                        if not item["Guardian"] and isinstance(source,str) and source.startswith("{"):
                            try:
                                subagent=json.loads(source).get("subagent")
                                item["Guardian"]=isinstance(subagent,dict) and subagent.get("other")=="guardian"
                            except (ValueError,AttributeError):
                                pass
                        item.update(Title=row.get("name") or row.get("title") or item["Title"],
                                    Updated=row.get("updated_at") or 0, Archived=bool(row.get("archived")),
                                    Pinned=bool(row.get("is_pinned")), Project=row.get("project_id") or "")
                        rank=(row.get("updated_at") or 0,int(file.stem[6:]) if file.stem[6:].isdigit() else 0)
                        if item["Id"] not in state_contexts or rank>state_contexts[item["Id"]][0]:
                            state_contexts[item["Id"]]=(rank,row)
                            item["SectionId"]=row.get("thread_section_id")
                            if item["SectionId"]:
                                item["SectionName"]=section_names.get(item["SectionId"]) or ""
                            else:
                                item.pop("SectionName",None)
                        rollout=row.get("rollout_path")
                        if rollout and os.path.isabs(clean(rollout)):
                            for candidate in (rollout,rollout+'.zst'):
                                saved = Path(clean(candidate)) if archive is None else archive.saved(candidate)
                                if saved and (saved.is_file() if archive else available_path(saved,False)):
                                    referenced_rollouts.add(saved)
                        if row.get("attached_thread_parent_id"):
                            chat(row["attached_thread_parent_id"])["Children"].add(item["Id"])
                    for row in db_rows(db,"thread_attachments","thread_id payload"):
                        if row.get("thread_id") and row.get("payload"):
                            try:
                                payload=json.loads(row["payload"])
                                if isinstance(payload,dict):
                                    for field in ATTACHMENT_PATH_FIELDS:
                                        attachment(chat(row["thread_id"]),payload.get(field))
                                    attachments(chat(row["thread_id"]),payload)
                            except (ValueError,TypeError):
                                issues+=1
                    for row in db_rows(db,"thread_spawn_edges","parent_thread_id child_thread_id"):
                        if row.get("parent_thread_id") and row.get("child_thread_id"):
                            chat(row["parent_thread_id"])["Children"].add(row["child_thread_id"])
                finally:
                    db.close()
            except (OSError, sqlite3.Error, ValueError):
                issues += 1

    scanned=set()
    for folder,start,end in (("sessions",85,94),("archived_sessions",94,96),(None,96,97)):
        if selected_files is not None:
            rollouts=referenced_rollouts|selected_files if folder is None else ()
        elif folder is None:rollouts=referenced_rollouts
        elif archive:rollouts=archive.transcripts(folder)
        else:rollouts=(p for p in (home/folder).rglob("*.jsonl*") if p.name.lower().endswith((".jsonl",".jsonl.zst")))
        if progress:rollouts=list(rollouts)
        reported=start-1
        for i,path in enumerate(rollouts):
            if progress:
                percent=start+(end-start)*i//len(rollouts)
                if percent!=reported:
                    progress(percent)
                    reported=percent
            if path in scanned:continue
            scanned.add(path)
            try:
                # Fork ancestry lives in the rollout header, including compressed rollouts.
                try:
                    key = str(uuid.UUID(path.name.removesuffix(".zst").removesuffix(".jsonl")[-36:]))
                except ValueError:
                    key = ""
                with io.TextIOWrapper(open_rollout(path),encoding="utf-8-sig") as stream:
                    meta=json.loads(stream.readline()).get("payload",{})
                    key=meta.get("id") or key
                    if not key:
                        issues+=1
                        continue
                    item=chat(key)
                    if isinstance(meta.get("cwd"),str) and os.path.isabs(clean(meta["cwd"])):
                        rollout_contexts.setdefault(key,set()).add(Path(clean(meta["cwd"])))
                    parent=meta.get("forked_from_id")
                    if isinstance(parent,str) and parent!=key:item["Parents"].add(parent)
                    for line in stream:
                        record=json.loads(line)
                        payload=record.get("payload",{})
                        if not isinstance(payload,dict):continue
                        if payload.get("type")=="user_message" or payload.get("role")=="user":
                            attachments(item,payload)
                        if not (index.get(key) or item["Title"]) and record.get("type")=="event_msg" and payload.get("type")=="user_message":
                            item["Title"]=str(payload.get("message","")).strip()[:120]
                item=chat(key)
                item["Files"].add(str(path))
                item["Archived"] |= folder=="archived_sessions"
                if not item["Updated"]:
                    item["Updated"]=int(path.stat().st_mtime)
            except (OSError, ValueError, AttributeError) as error:
                if isinstance(error,OSError) and key and key in index:chat(key)['MissingRollout']=str(path)
                issues += 1

    # SQLite spawn edges and rollout fork headers record opposite directions.
    for tid,item in chats.items():
        for parent in item["Parents"]:
            if parent in chats:chats[parent]["Children"].add(tid)
        for child_id in item["Children"]:
            if child_id in chats:chats[child_id]["Parents"].add(tid)
    pinned=set(state.get("pinned-thread-ids") or [])
    assignments=state.get("thread-project-assignments") or {}
    projectless=set(state.get("projectless-thread-ids") or [])
    workspace_hints={}
    access_roots={}
    project_moves={}
    for key, mapping in state.items():
        if not isinstance(mapping,dict) or not any(part in key.split(":") for part in
                  ("thread-workspace-root-hints","thread-writable-roots","thread-projectless-output-directories")):
            continue
        for tid, paths in mapping.items():
            if tid in chats:
                for path in paths if isinstance(paths,list) else [paths]:
                    hint=workspace_path(path)
                    if hint and available_path(hint,True):
                        if 'thread-projectless-output-directories' in key.split(':'):
                            linked_path(chats[tid],str(hint))
                        else:
                            access_roots.setdefault(tid,set()).add(hint)
                        if 'thread-workspace-root-hints' in key.split(':'):
                            workspace_hints.setdefault(tid,set()).add(hint)
    # Relative generated materials can be indexed by thread ID under date buckets.
    if not archive:
        for kind in ('attachments','generated_images','visualizations'):
            base=home/kind
            if not available_path(base,True):continue
            for parent,dirs,_ in os.walk(io_path(base)):
                descend=[]
                for name in dirs:
                    path=Path(clean(os.path.join(parent,name)))
                    if name in chats:
                        linked_path(chats[name],str(path))
                    elif not path.is_junction() and not path.is_symlink():
                        descend.append(name)
                dirs[:]=descend
    available=[]
    unavailable=0
    for tid,item in chats.items():
        item["MetadataOnly"] = not (item["Files"] or item["History"])
        if item["MetadataOnly"] and not item["Metadata"] and not item.get("MissingRollout"):
            unavailable += 1
            continue
        row=state_contexts[tid][1] if tid in state_contexts else {}
        assigned=assignments.get(tid,{})
        db_project=item["Project"]
        if isinstance(assigned,dict) and assigned.get("projectId") in projects:
            item["Project"]=assigned["projectId"]
        current=workspace_path(row.get("cwd"))
        previous={p for p in rollout_contexts.get(tid,()) if workspace_path(str(p))}
        hints=workspace_hints.get(tid,set())
        if current and not available_path(current,True):
            # Use directories associated with this project/thread. Preserve the
            # relative workspace (e.g. project/website) when the project moved.
            roots={Path(clean(p)) for key in (item['Project'],db_project)
                   for p in projects.get(key,{}).get('Roots',[]) if workspace_path(p)}
            destinations={root for root in roots|hints if available_path(root,True)}
            moved=set()
            for dest in destinations:
                for parent in (current,*current.parents):
                    if parent in roots or parent.name and parent.name.casefold()==dest.name.casefold():
                        candidate=dest/current.relative_to(parent)
                        if candidate not in current.parents and available_path(candidate,True):moved.add(candidate)
            if not moved:moved=hints-set(current.parents)
            if len(moved)==1:
                previous.add(current)
                current=next(iter(moved))
        if current:
            item["CurrentCwd"]=str(current)
            linked_path(item,str(current))
            item["HistoricalCwds"]=sorted(str(p) for p in previous if p!=current)
            if available_path(current,True):
                retired={p for p in previous if p!=current and not available_path(p,True)}
                for key in (item["Project"],db_project):
                    if key in projects:
                        for old in retired:
                            project_moves.setdefault((key,old),set()).add(current)
                            for root in projects[key]['Roots']:
                                parent=Path(clean(root))
                                if parent not in old.parents or available_path(parent,True):continue
                                tail=old.relative_to(parent).parts
                                if tuple(s.casefold() for s in current.parts[-len(tail):])==tuple(s.casefold() for s in tail):
                                    project_moves.setdefault((key,parent),set()).add(current.parents[len(tail)-1])
                replacements={}
                for source in item["Attachments"]:
                    original=Path(clean(source))
                    if '..' in original.parts or not any(p in retired for p in original.parents) or available_path(original,False):continue
                    candidates={current/original.relative_to(p) for p in original.parents if p in retired}
                    matches=[p for p in candidates if available_path(p,False)]
                    if len(matches)==1:replacements[source]=str(matches[0])
                if replacements:
                    item["AttachmentMoves"]=replacements
                    for field in ("Attachments","Paths"):
                        item[field]={replacements.get(p,p) for p in item[field]}
        elif not row.get('cwd') or not os.path.isabs(clean(row['cwd'])):
            for p in previous:linked_path(item,str(p))
            if len(previous)==1:item["CurrentCwd"]=str(next(iter(previous)))
        # A desktop permission/workspace hint can be the container for every
        # chat on the machine. Preserve independently referenced inputs.
        working_dirs={current} if current else previous
        for root in access_roots.get(tid,()):
            if not any(root in folder.parents for folder in working_dirs):
                linked_path(item,str(root))
        item["ContainerHints"]=sorted(str(root) for root in access_roots.get(tid,()) if str(root) not in item["Paths"]
                                      and any(root in folder.parents for folder in working_dirs))
        # A paginated chat can live entirely in SQLite. Service and metadata-only
        # rows without user events may never have had a local transcript.
        expected=row.get("rollout_path")
        if (expected and os.path.isabs(clean(expected)) and not item["Files"] and not item["Guardian"]
                and (row.get("history_mode")=="legacy" or not item["History"] and (row.get("has_user_event") or tid in index))):
            item["MissingRollout"]=clean(expected)
        if not item["Project"] and tid not in projectless:
            matches=[(len(root),p["Id"]) for p in projects.values() for root in p["Roots"]
                     if any(os.path.normcase(path).startswith(os.path.normcase(root).rstrip("\\")+"\\") or
                            os.path.normcase(path)==os.path.normcase(root) for path in item["Paths"])]
            if matches:
                item["Project"]=max(matches)[1]
        item["Pinned"] |= tid in pinned
        item["Title"]=index.get(tid) or item["Title"] or "Чат от "+datetime.date.fromtimestamp(item["Updated"]).strftime("%d.%m.%Y")
        for key in ("Files","Paths","Attachments","Children","Parents","History","Metadata"):
            item[key]=sorted(item[key])
        available.append(item)
    for key,p in projects.items():
        roots=[]
        for root in p['Roots']:
            matches=project_moves.get((key,Path(clean(root))),set())
            actual=str(next(iter(matches))) if len(matches)==1 else root
            if not any(Path(existing)==Path(actual) for existing in roots):roots.append(actual)
        p['Roots']=roots
    sidebar_spaces.annotate(state, projects, chats)
    for host, mapping in (state.get('app-server-project-id-by-legacy-project-id-by-host') or {}).items():
        if host.startswith('local:') and Path(clean(host[6:])) == original_home and isinstance(mapping,dict):
            for legacy, server in mapping.items():
                if legacy in projects and server in projects and legacy != server:
                    projects[server]['AliasOf'] = legacy
                    for space in projects[server].get('Spaces', []):
                        if space not in projects[legacy].setdefault('Spaces', []):
                            projects[legacy]['Spaces'].append(space)
    return list(projects.values()),sorted(available,key=lambda row:row["Updated"],reverse=True),sorted(databases),issues,unavailable


def backup_workspaces(request):
    sources=[{'Role':'StateDB','Path':p} for p in request['DatabaseFolders']]
    selected=request.get('Ids')
    ids=set(selected) if selected is not None else None
    files={Path(local_path(p)) for p in request['Files']} if ids is not None and request.get('Files') is not None else None
    projects,chats,_,_,_=catalog(request['Home'],sources,selected_ids=ids,selected_files=files)
    roots={p['Id']:p['Roots'] for p in projects}
    result=[]
    for chat in chats:
        if ids is not None and chat['Id'] not in ids:continue
        current=chat.get('CurrentCwd')
        required=set(chat['Paths']+chat['Files']+chat['History']+chat['Metadata'])
        if chat.get('MissingRollout'):required.add(chat['MissingRollout'])
        for root in roots.get(chat['Project'],[]):
            if not current or Path(root) not in Path(current).parents:required.add(root)
        result.append(dict(Id=chat['Id'],Title=chat['Title'],Owned=sorted(required),Inputs=chat['Attachments'],
                           Current=None if chat['MetadataOnly'] else current,Previous=chat.get('HistoricalCwds',[]),
                           Attachments=chat.get('AttachmentMoves',{})))
    return result


if __name__=='__main__':
    import sys
    try:
        print(json.dumps(backup_workspaces(json.load(sys.stdin.buffer))))
    except Exception as error:
        print(json.dumps(str(error)))
        sys.exit(1)
