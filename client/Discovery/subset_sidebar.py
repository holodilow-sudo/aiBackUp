"""Save the desktop sidebar records needed to import a chat selection."""
import json
import os
import sys
from pathlib import Path

from links import clean, io_path
import sidebar_spaces


def select(state, ids, projects, home):
    def pick(mapping, keys):
        return {key: value for key, value in (mapping or {}).items() if key in keys}

    result = {}
    assignments = pick(state.get('thread-project-assignments'), ids)
    projects.update(a['projectId'] for a in assignments.values() if isinstance(a, dict) and a.get('projectId'))
    result['thread-project-assignments'] = assignments
    aliases = {}
    for host, mapping in (state.get('app-server-project-id-by-legacy-project-id-by-host') or {}).items():
        if host.startswith('local:') and Path(clean(host[6:])) == home:
            kept = {k: v for k, v in mapping.items() if k in projects or v in projects}
            if kept:
                aliases[host] = kept
                projects.update(kept)
                projects.update(kept.values())
    if aliases:
        result['app-server-project-id-by-legacy-project-id-by-host'] = aliases
    for key in ('local-projects', 'project-appearances'):
        if key in state:
            result[key] = pick(state[key], projects)
    def order(value):
        if isinstance(value, list):
            return [order(v) for v in value if not isinstance(v, str) or v in ids]
        if isinstance(value, dict):
            return {k: order(v) for k,v in value.items() if len(k)!=36 or k in ids}
        return value
    if 'sidebar-project-thread-orders' in state:
        result['sidebar-project-thread-orders'] = {k: order(v) for k,v in pick(state['sidebar-project-thread-orders'], projects).items()}
    for key, keys in [('pinned-thread-ids', ids), ('projectless-thread-ids', ids), ('project-order', projects)]:
        if key in state:
            result[key] = [v for v in state[key] or [] if v in keys]
    roots = {Path(clean(p)) for p in projects if os.path.isabs(p)}
    for item in result.get('local-projects', {}).values():
        roots.update(Path(clean(p)) for p in item.get('rootPaths') or [])
    for key in ('electron-saved-workspace-roots', 'active-workspace-roots'):
        if key in state:
            result[key] = [p for p in state[key] or [] if Path(clean(p)) in roots]
    if 'electron-workspace-root-labels' in state:
        result['electron-workspace-root-labels'] = {p:v for p,v in (state['electron-workspace-root-labels'] or {}).items() if Path(clean(p)) in roots}
    for key, value in state.items():
        if isinstance(value, dict) and set(key.split(':')) & {'thread-project-membership-host-ids','thread-workspace-root-hints','thread-writable-roots','thread-projectless-output-directories'}:
            result[key] = pick(value, ids)
    key = 'electron-thread-read-state-v1'
    if key in state:
        read = state[key] or {}
        result[key] = {'version':read.get('version', 1), 'unreadByIdentity':{k:pick(v, ids) for k,v in (read.get('unreadByIdentity') or {}).items() if isinstance(v, dict)}}
    result.update(sidebar_spaces.subset(state, ids, projects))
    return result


if __name__ == '__main__':
    try:
        job = json.load(sys.stdin.buffer)
        source = Path(job['Source'])
        state = json.loads(Path(io_path(source)).read_bytes())
        sidebar_spaces.read_live(state, source.parent)
        data = select(state, set(job['Ids']), set(job.get('ProjectIds') or []), source.parent)
        with open(io_path(job['Target']), 'x', encoding='utf-8') as stream:
            json.dump(data, stream, ensure_ascii=False, separators=(',', ':'))
        print('true')
    except Exception as error:
        print(json.dumps(str(error)))
        sys.exit(1)
