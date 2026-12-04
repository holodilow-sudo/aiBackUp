"""Return selectable canonical targets with all recorded reasons for inclusion."""
import json
import os
import pathlib
import sys
from discovery_auto import discover_all
from chat_catalog import catalog
from links import io_path
from restore_images import FORMATS, checked_images

def find_embedded_images(chats):
    def unavailable(path):
        try:
            return not pathlib.Path(io_path(path)).is_file()
        except OSError:
            return True
    for chat in chats:
        missing = {p for value in chat['Paths'] if (p := pathlib.Path(value)).suffix.lower() in FORMATS
                   and unavailable(p)}
        if not missing:
            continue
        try:
            found = checked_images({chat['Id']: chat}, missing, lambda p: pathlib.Path(io_path(p)))
        except (OSError, ValueError, EOFError):
            # Unverified references stay required in the picker.
            continue
        chat['EmbeddedPaths'] = sorted(map(str, found))

def selectable(report):
    rows = {}
    for candidate in report["candidates"]:
        path = candidate["canonical"]
        if candidate.get("blocked") or not candidate.get("available"):
            continue
        key = os.path.normcase(path)
        row = rows.setdefault(key, {"Path": path, "Role": candidate["role"], "Evidence": []})
        reason = candidate["evidence"]
        if reason not in row["Evidence"]:
            row["Evidence"].append(reason)
    return {"Rows": list(rows.values()), "Issues": len(report["issues"]), "Edges":report.get("backup_edges",[])}

if __name__ == "__main__":
    env = dict(os.environ)
    env["CODEX_HOME"] = sys.argv[1]
    def progress(value):
        print("P "+str(value),file=sys.stderr,flush=True)
    result=selectable(discover_all(environment=env,progress=progress))
    result["Projects"],result["Chats"],result["Databases"],issues,result["UnavailableChats"]=catalog(sys.argv[1],result["Rows"],progress=progress)
    progress(98)
    find_embedded_images(result["Chats"])
    result["CatalogIssues"]=issues
    result["Issues"]+=issues
    print(json.dumps(result, ensure_ascii=True))
