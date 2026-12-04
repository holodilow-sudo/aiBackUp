using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace AIBackup {
// All database changes take place on the private online-backup snapshot.
public sealed class ChatSubset {
    public List<string> Files=new List<string>(),Ids=new List<string>();
    // Null on older saved selections and when the user explicitly includes the full profile.
    public List<string> ContentPaths,ProjectShells,ProjectIds,SectionIds;
    public bool ScopedWorkspaceHints;
    public Dictionary<string,List<string>> Databases=new Dictionary<string,List<string>>(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string,List<string>> RequiredMetadata=new Dictionary<string,List<string>>(StringComparer.OrdinalIgnoreCase);
    internal sealed class FileScope {
        readonly HashSet<string> restricted,contents,ancestors;
        internal FileScope(ChatSubset subset,string profile,IEnumerable<string> currentPaths){
            var same=StringComparer.OrdinalIgnoreCase;
            restricted=new HashSet<string>(subset.ProjectShells??new List<string>(),same){profile};
            contents=new HashSet<string>(subset.ContentPaths,same);
            if(currentPaths!=null)contents.UnionWith(currentPaths);
            contents.UnionWith(subset.Files);
            contents.UnionWith(subset.Databases.Keys);
            contents.Add(Path.Combine(profile,".codex-global-state.json"));
            contents.Add(Path.Combine(profile,"session_index.jsonl"));
            contents.ExceptWith(restricted);
            ancestors=new HashSet<string>(same);
            foreach(string path in contents.Concat(restricted)){
                for(string p=Path.GetDirectoryName(path);p!=null;p=Path.GetDirectoryName(p))
                    if(!ancestors.Add(p))break;
            }
        }
        internal bool Allows(string root,string path){
            if(!restricted.Contains(root)||restricted.Contains(path)||ancestors.Contains(path))return true;
            for(string p=path;p!=null&&!String.Equals(p,root,StringComparison.OrdinalIgnoreCase);p=Path.GetDirectoryName(p))
                if(contents.Contains(p))return true;
            return false;
        }
    }
    internal FileScope Scope(string profile,IEnumerable<string> currentPaths=null){return ContentPaths==null?null:new FileScope(this,profile,currentPaths);}
    internal bool NeedsPreparation(string path,string relative){
        return Databases.ContainsKey(path)||String.Equals(relative,"session_index.jsonl",StringComparison.OrdinalIgnoreCase)||
            (ContentPaths!=null&&String.Equals(relative,".codex-global-state.json",StringComparison.OrdinalIgnoreCase));
    }
    internal void CopyIndex(string source,string dest,CancellationToken token){
        var ids=new HashSet<string>(Ids,StringComparer.OrdinalIgnoreCase);
        using(var writer=new StreamWriter(WindowsPath.Io(dest),false,new UTF8Encoding(false))){
            using(var stream=new StreamReader(SourceUnavailable.Read(()=>File.Open(WindowsPath.Io(source),FileMode.Open,FileAccess.Read,FileShare.Read))))
            for(string line;(line=SourceUnavailable.Read(()=>stream.ReadLine()))!=null;){
                token.ThrowIfCancellationRequested();if(String.IsNullOrWhiteSpace(line))continue;
                var fields=Json.Serializer().Deserialize<Dictionary<string,object>>(line);
                object id;if(fields.TryGetValue("id",out id)&&ids.Contains(id as string))writer.WriteLine(line);
            }
        }
    }
    static string Literal(string id){return "'"+id.Replace("'","''")+"'";}
    internal void FilterSnapshot(string source,IntPtr db,CancellationToken token){
        var key=Databases.Keys.FirstOrDefault(path=>String.Equals(path,source,StringComparison.OrdinalIgnoreCase));
        if(key==null)return;
        Sqlite.Exec(db,"PRAGMA journal_mode=DELETE; PRAGMA secure_delete=ON; CREATE TEMP TABLE chosen(id TEXT PRIMARY KEY); BEGIN;");
        foreach(string id in Ids){token.ThrowIfCancellationRequested();Sqlite.Exec(db,"INSERT OR IGNORE INTO temp.chosen VALUES("+Literal(id)+")");}
        var evidence=new List<string>();
        var tables=new[]{"thread_items","thread_turns","thread_realtime_items","thread_history_projection_state",
            "thread_dynamic_tools","thread_attachments","thread_read_receipts","guardian_review_feedback","threads"};
        foreach(string table in tables){
            string col=table=="threads"?"id":"thread_id";
            if(Sqlite.Scalar(db,"SELECT count(*) FROM pragma_table_info('"+table+"') WHERE name='"+col+"'")=="0")continue;
            Sqlite.Exec(db,"DELETE FROM main."+table+" WHERE "+col+" NOT IN (SELECT id FROM temp.chosen)");
            if(table=="thread_items"||table=="thread_turns"||table=="thread_realtime_items")
                evidence.Add("SELECT DISTINCT thread_id AS id FROM main."+table);
        }
        if(Sqlite.Scalar(db,"SELECT count(*) FROM pragma_table_info('thread_spawn_edges') WHERE name IN ('parent_thread_id','child_thread_id')")=="2")
            Sqlite.Exec(db,"DELETE FROM main.thread_spawn_edges WHERE parent_thread_id NOT IN (SELECT id FROM temp.chosen) OR child_thread_id NOT IN (SELECT id FROM temp.chosen)");
        if(ContentPaths!=null&&Sqlite.Scalar(db,"SELECT count(*) FROM pragma_table_info('session_model_ids') WHERE name='session_id'")=="1")
            Sqlite.Exec(db,"DELETE FROM main.session_model_ids WHERE session_id NOT IN (SELECT id FROM temp.chosen)");
        if(ScopedWorkspaceHints&&ProjectIds!=null&&
           Sqlite.Scalar(db,"SELECT count(*) FROM pragma_table_info('projects') WHERE name='id'")=="1"){
            string retained="SELECT id FROM main.projects WHERE id IN ("+String.Join(",",ProjectIds.Select(Literal))+")";
            if(Sqlite.Scalar(db,"SELECT count(*) FROM pragma_table_info('threads') WHERE name='project_id'")=="1")
                retained+=" UNION SELECT project_id FROM main.threads WHERE project_id IS NOT NULL";
            if(Sqlite.Scalar(db,"SELECT count(*) FROM pragma_table_info('project_roots') WHERE name='project_id'")=="1")
                Sqlite.Exec(db,"DELETE FROM main.project_roots WHERE project_id NOT IN ("+retained+")");
            Sqlite.Exec(db,"DELETE FROM main.projects WHERE id NOT IN ("+retained+")");
        }
        if(SectionIds!=null&&Sqlite.Scalar(db,"SELECT count(*) FROM pragma_table_info('thread_sections') WHERE name='id'")=="1"&&
           Sqlite.Scalar(db,"SELECT count(*) FROM pragma_table_info('threads') WHERE name='thread_section_id'")=="1"){
            var extra=String.Join(",",SectionIds.Select(Literal));
            Sqlite.Exec(db,"DELETE FROM main.thread_sections WHERE id NOT IN (SELECT thread_section_id FROM main.threads WHERE thread_section_id IS NOT NULL)"+
                (extra.Length==0?"":" AND id NOT IN ("+extra+")"));
        }
        var required=Databases[key];
        List<string> metadata;
        if(RequiredMetadata!=null&&RequiredMetadata.TryGetValue(key,out metadata)&&metadata.Count>0){
            string retained=Sqlite.Scalar(db,"SELECT count(*) FROM main.threads WHERE id IN ("+String.Join(",",metadata.Select(Literal))+")");
            if(retained!=metadata.Count.ToString(System.Globalization.CultureInfo.InvariantCulture))
                throw new InvalidDataException("Выбранная запись отсутствует в базе Codex. Повторите поиск.");
        }
        if(required.Count>0 && (evidence.Count==0 || Sqlite.Scalar(db,"SELECT count(*) FROM ("+String.Join(" UNION ",evidence)+") WHERE id IN ("+
            String.Join(",",required.Select(Literal))+")")!=required.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            throw new InvalidDataException("История выбранного чата изменилась. Повторите поиск.");
        Sqlite.Exec(db,"COMMIT; VACUUM;");
    }
}
}
