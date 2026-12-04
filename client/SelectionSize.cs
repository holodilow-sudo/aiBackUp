using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace AIBackup {
internal sealed class SourceBytes {
    internal long Bytes;
    internal bool Partial;
    internal bool FilteredMetadata;
    internal void Add(SourceBytes other){Bytes+=other.Bytes;Partial|=other.Partial;FilteredMetadata|=other.FilteredMetadata;}
}

internal sealed class SelectionSize {
    internal readonly SourceBytes Total=new SourceBytes();
    internal readonly Dictionary<string,SourceBytes> Rows=new Dictionary<string,SourceBytes>(StringComparer.OrdinalIgnoreCase);

    static string Key(string path){
        string full=Path.GetFullPath(WindowsPath.Display(path));
        return full.Length==Path.GetPathRoot(full).Length?full:full.TrimEnd('\\');
    }
    static string ParentRow(string path,HashSet<string> boundaries){
        for(string p=Path.GetDirectoryName(path);p!=null;p=Path.GetDirectoryName(p))
            if(boundaries.Contains(p))return p;
        return null;
    }
    internal SourceBytes ForPath(string path){return Rows[Key(path)];}

    internal static SelectionSize Measure(string[] selected,string[] omitted,string profile,string exports,CancellationToken token,ChatSubset subset=null){
        var result=new SelectionSize();
        var boundaries=new HashSet<string>(omitted.Select(Key),StringComparer.OrdinalIgnoreCase);
        var roots=selected.Select(Key).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p=>p.Length).ToArray();
        boundaries.UnionWith(Engine.InterfaceCaches(roots));
        boundaries.UnionWith(roots);
        var parents=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var scopes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        profile=Key(profile);exports=Key(exports);
        var scopeFilter=subset==null?null:subset.Scope(profile);
        var sessions=subset==null?null:new HashSet<string>(subset.Files,StringComparer.OrdinalIgnoreCase);
        foreach(string root in roots){
            token.ThrowIfCancellationRequested();
            string parent=ParentRow(root,boundaries);
            parents[root]=parent;
            string scope=root;
            if(!String.Equals(root,profile,StringComparison.OrdinalIgnoreCase)&&!String.Equals(root,exports,StringComparison.OrdinalIgnoreCase)&&parent!=null&&scopes.ContainsKey(parent))
                scope=scopes[parent];
            scopes[root]=scope;
            var part=MeasureRow(root,scope,String.Equals(scope,profile,StringComparison.OrdinalIgnoreCase),
                String.Equals(scope,exports,StringComparison.OrdinalIgnoreCase),boundaries,token,sessions,scopeFilter,subset);
            result.Rows.Add(root,part);
            result.Total.Add(part);
        }
        // Each walk stops at other listed paths. Roll their bytes into checked parents
        // for display only. The overall sum already contains each contribution once.
        for(int i=roots.Length-1;i>=0;i--){
            string parent=parents[roots[i]];SourceBytes container;
            if(parent!=null&&result.Rows.TryGetValue(parent,out container))container.Add(result.Rows[roots[i]]);
        }
        return result;
    }
    static SourceBytes MeasureRow(string root,string scope,bool codex,bool exports,HashSet<string> boundaries,CancellationToken token,HashSet<string> sessions,ChatSubset.FileScope scopeFilter,ChatSubset subset){
        var size=new SourceBytes();
        var dirs=new Stack<DirectoryInfo>();
        int prefix=scope.TrimEnd('\\').Length;
        Action<FileSystemInfo,string> visit=(entry,path)=>{
            if(scopeFilter!=null&&!scopeFilter.Allows(scope,path))return;
            var attr=entry.Attributes;
            if(WindowsPath.IsStoredLink(path,attr))return;
            bool directory=(attr&FileAttributes.Directory)!=0;
            string relative=path.Substring(prefix).TrimStart('\\');
            if(relative.Length!=0){
                if(codex&&!directory&&Engine.OmitSession(relative,path,sessions))return;
                if(codex&&(Engine.Ephemeral(relative)||(!directory&&Engine.IsProvisioningGuard(relative))))return;
                if(!directory&&((exports&&Engine.IsExportImport(relative))||Engine.IsSqliteSidecar(path)))return;
            }
            if(!directory&&subset!=null&&subset.NeedsPreparation(path,codex?relative:"")){
                size.FilteredMetadata=true;return;
            }
            if(directory)dirs.Push(entry as DirectoryInfo??new DirectoryInfo(WindowsPath.Io(path)));
            else size.Bytes+=((FileInfo)entry).Length;
        };
        try{
            // A selected descendant covered by a parent cannot include data behind a junction
            // or inside a skipped directory, even if discovery also listed it separately.
            if(!String.Equals(root,scope,StringComparison.OrdinalIgnoreCase)){
                for(string p=Path.GetDirectoryName(root);p!=null;p=Path.GetDirectoryName(p)){
                    token.ThrowIfCancellationRequested();
                    if(WindowsPath.IsStoredLink(p,File.GetAttributes(WindowsPath.Io(p))))return size;
                    if(String.Equals(p,scope,StringComparison.OrdinalIgnoreCase))break;
                    if(codex&&Engine.Ephemeral(p.Substring(prefix).TrimStart('\\')))return size;
                }
            }
            string io=WindowsPath.Io(root);
            var attr=File.GetAttributes(io);
            visit((attr&FileAttributes.Directory)!=0?(FileSystemInfo)new DirectoryInfo(io):new FileInfo(io),root);
            while(dirs.Count!=0){
                token.ThrowIfCancellationRequested();
                try{
                    foreach(var entry in dirs.Pop().EnumerateFileSystemInfos()){
                        token.ThrowIfCancellationRequested();
                        string path=WindowsPath.Display(entry.FullName);
                        if(boundaries.Contains(path))continue;
                        try{visit(entry,path);}
                        catch(IOException){size.Partial=true;}
                        catch(UnauthorizedAccessException){size.Partial=true;}
                    }
                }catch(IOException){size.Partial=true;}
                catch(UnauthorizedAccessException){size.Partial=true;}
            }
        }catch(IOException){size.Partial=true;}
        catch(UnauthorizedAccessException){size.Partial=true;}
        return size;
    }
}

}
