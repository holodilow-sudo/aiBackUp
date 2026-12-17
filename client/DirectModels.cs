using System;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
namespace AIBackup {
internal sealed class RestoreProgress {
    public string Phase {get;set;}
    public string Detail {get;set;}
    public int Percent {get;set;}
    public int Files {get;set;}
    public int Total {get;set;}
    public long Written {get;set;}
    public RestoreProgress(){Percent=-1;Files=-1;Total=-1;Written=-1;}
}
public sealed class BackupPolicy {
    public string Schedule="interval", Kind="full";
    public int Hours=24, MinuteOfDay=1380, Days=0;
    public void Validate(){
        if(!(Schedule=="interval"||Schedule=="daily"||Schedule=="manual") || !(Kind=="full"||Kind=="incremental"||Kind=="differential") ||
            Hours<1||Hours>720||MinuteOfDay<0||MinuteOfDay>=1440||Days<0||Days>3650)throw new InvalidDataException("Недопустимая схема копирования.");
    }
    public bool Due(DateTime last,DateTime now){
        if(Schedule=="manual")return false;
        if(Schedule=="interval")return last==DateTime.MinValue||now>=last.AddHours(Hours);
        var local=now.ToLocalTime();var slot=local.Date.AddMinutes(MinuteOfDay);
        return local>=slot&&(last==DateTime.MinValue||last.ToLocalTime()<slot);
    }
}
public sealed class BackupCalendar {
    public bool Enabled, AllowClose, OnlyChangedChats, ByDate=true;
    public bool ArchiveZip=true;
    public string Kind="full", LastSlot;
    public int Minute=1380, WeekMask=31;
    public List<string> Dates=new List<string>();
    public DateTime ChangedUtc;
    internal static string DateKey(DateTime day){return day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);}
    internal string DueSlot(DateTime utc){
        if(!Enabled||Minute<0||Minute>=1440)return null;
        var local=utc.ToLocalTime();
        int weekday=((int)local.DayOfWeek+6)%7;
        if(ByDate?(Dates==null||!Dates.Contains(DateKey(local))):(WeekMask&(1<<weekday))==0)return null;
        var slot=local.Date.AddMinutes(Minute);
        if(local<slot||ChangedUtc!=DateTime.MinValue&&ChangedUtc.ToLocalTime()>=slot.AddMinutes(1))return null;
        string key=slot.ToString("yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture);
        return String.CompareOrdinal(key,LastSlot)>0?key:null;
    }
}
public sealed class PointInfo {
    public string Id,Computer,Owner,User,CreatedUtc;
    internal string SnapshotPath;
    public string Title;
    public long Bytes;
    public int Files;
    public bool HasCodexRecords;
    public override string ToString(){return DateTimeOffset.Parse(CreatedUtc).ToLocalTime().ToString("dd.MM.yyyy HH:mm")+"    "+Computer+"    "+(HasCodexRecords?"Данные Codex":"Только файлы")+"    "+(Bytes/1048576d).ToString("0.0")+" МБ";}
}
}
