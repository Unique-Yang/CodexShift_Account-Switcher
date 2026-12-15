using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace Switcher {
    // Only quota fields cross the persistence boundary. Identity is the full workspace key's digest.
    internal sealed class UsageSample {
        public sealed class Window {
            public double? used_percent {get;set;}
            public int? window_minutes {get;set;}
            public long? resets_at {get;set;}
            internal bool Valid {get{return used_percent>=0 && used_percent<=100 && window_minutes>0 && window_minutes<=525600;}}
        }
        public string plan {get;set;}
        public long updated_at {get;set;}
        public Window primary {get;set;}
        public Window secondary {get;set;}

        static Window Capture(Limit limit) {
            if(!limit.Remaining.HasValue || !limit.Reset.HasValue) return null;
            var window=new Window{used_percent=100-limit.Remaining.Value,window_minutes=limit.Minutes,
                resets_at=limit.Reset.Value.ToUnixTimeSeconds()};
            return window.Valid?window:null;
        }
        internal static UsageSample FromVerified(Quota quota,string plan) {
            if(!quota.Online || quota.FromLocal || !quota.Updated.HasValue) return null;
            var sample=new UsageSample{plan=plan,updated_at=quota.Updated.Value.ToUnixTimeSeconds(),
                primary=Capture(quota.Short),secondary=Capture(quota.Week)};
            if(sample.primary==null && sample.secondary==null) return null;
            // A partial response must not erase an entire Business quota window.
            if((String.Equals(plan,"business",StringComparison.OrdinalIgnoreCase) ||
                String.Equals(plan,"team",StringComparison.OrdinalIgnoreCase)) &&
               (sample.primary==null || sample.secondary==null)) return null;
            return sample;
        }

        sealed class NativeWindow {
            public double? usedPercent {get;set;}
            public int? windowDurationMins {get;set;}
            public long? resetsAt {get;set;}
            public Window Convert() {
                var w=new Window{used_percent=usedPercent,window_minutes=windowDurationMins,resets_at=resetsAt};
                return w.Valid?w:null;
            }
        }
        sealed class Bucket {
            public string planType {get;set;}
            public NativeWindow primary {get;set;}
            public NativeWindow secondary {get;set;}
        }
        sealed class Result {
            public string accountId {get;set;}
            public Bucket rateLimits {get;set;}
            public Dictionary<string,Bucket> rateLimitsByLimitId {get;set;}
        }
        internal static UsageSample Parse(object raw,string expectedId) {
            var reply=new JavaScriptSerializer().ConvertToType<Result>(raw);
            if(reply==null || String.IsNullOrWhiteSpace(expectedId) || reply.accountId!=expectedId)
                throw new InvalidOperationException("无法核实额度所属空间。");
            Bucket bucket;
            if(reply.rateLimitsByLimitId==null || !reply.rateLimitsByLimitId.TryGetValue("codex",out bucket) || bucket==null)
                bucket=reply.rateLimits;
            if(bucket==null) throw new InvalidOperationException("该空间暂无额度数据。");
            var sample=new UsageSample {plan=bucket.planType,updated_at=DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                primary=bucket.primary==null?null:bucket.primary.Convert(),
                secondary=bucket.secondary==null?null:bucket.secondary.Convert()};
            if(sample.primary==null && sample.secondary==null) throw new InvalidOperationException("该空间暂无额度数据。");
            return sample;
        }
        internal Quota Apply(Account row,bool online) {
            var json=new JavaScriptSerializer();
            row.usage=json.DeserializeObject(json.Serialize(this));
            if(!String.IsNullOrWhiteSpace(plan)) row.plan=plan;
            var quota=Quota.Read(row.usage,false);
            quota.Online=online;
            return quota;
        }
        internal Quota CachedQuota() {
            var json=new JavaScriptSerializer();
            return Quota.Read(json.DeserializeObject(json.Serialize(this)),false);
        }
    }

    internal sealed partial class WorkspaceNames {
        string UsagePath(string key) {return Path.Combine(directory,Digest(key)+".quota.json");}
        internal void RememberVerified(string key,UsageSample sample) {
            if(directory==null || sample==null || sample.updated_at>DateTimeOffset.UtcNow.ToUnixTimeSeconds()+60) return;
            try {
                var prior=LoadUsage(key);
                if(prior!=null && prior.updated_at>sample.updated_at) return;
                SaveUsage(key,sample);
            } catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
        internal void SaveUsage(string key,UsageSample sample) {
            if(directory==null) return;
            WriteCache(UsagePath(key),new JavaScriptSerializer().Serialize(sample));
        }
        void WriteCache(string path,string value) {
            Directory.CreateDirectory(directory);
            var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.WriteAllText(tmp,value,new UTF8Encoding(false));
                if(File.Exists(path)) File.Replace(tmp,path,null); else File.Move(tmp,path);
            } finally {if(File.Exists(tmp)) File.Delete(tmp);}
        }
        internal UsageSample LoadUsage(string key) {
            if(directory==null) return null;
            try {
                var path=UsagePath(key);
                if(!File.Exists(path) || new FileInfo(path).Length>4096) return null;
                var sample=new JavaScriptSerializer().Deserialize<UsageSample>(File.ReadAllText(path,Encoding.UTF8));
                if(sample==null || sample.updated_at<=0 || sample.updated_at>DateTimeOffset.UtcNow.ToUnixTimeSeconds()+60 ||
                   (sample.primary==null && sample.secondary==null) ||
                   (sample.primary!=null && !sample.primary.Valid) || (sample.secondary!=null && !sample.secondary.Valid)) return null;
                return sample;
            } catch(Exception) {return null;}
        }
    }
}
