using System;
using System.Threading;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;

namespace Switcher {
    internal sealed class Membership {
        public string accountId {get;set;}
        public string name {get;set;}
        public string kind {get;set;}
        public bool isDeactivated {get;set;}
        public bool isFedrampCompliantWorkspace {get;set;}
        public bool? canAccessWithSession {get;set;}
        internal bool NeedsSignIn {get{return isFedrampCompliantWorkspace || canAccessWithSession==false;}}
        internal bool Accessible {get{return !isDeactivated && !NeedsSignIn && canAccessWithSession==true;}}
        internal string Title {get{return !String.IsNullOrWhiteSpace(name)?name.Trim():kind=="personal"?"个人空间":"工作空间";}}
    }
    internal sealed class Session {
        public string sessionId {get;set;}
        public string userId {get;set;}
        public string email {get;set;}
        public string selectedWorkspaceAccountId {get;set;}
        public bool isActive {get;set;}
        public Membership[] workspaces {get;set;}
        internal string Key(string id) {return userId+"::"+id;}
        internal string ActiveKey {get{return Key(selectedWorkspaceAccountId);}}
        internal IEnumerable<Membership> Spaces {
            get {return (workspaces??new Membership[0]).Where(w=>w!=null && !w.isDeactivated &&
                !String.IsNullOrWhiteSpace(w.accountId)).GroupBy(w=>w.accountId,StringComparer.Ordinal).Select(g=>g.First());}
        }
        internal void Check(string expected) {
            if(!isActive || String.IsNullOrEmpty(userId) || String.IsNullOrEmpty(selectedWorkspaceAccountId) ||
               String.IsNullOrEmpty(sessionId) || ActiveKey!=expected)
                throw new InvalidOperationException("当前登录和工作空间已变化，请刷新。");
        }
        internal bool Owns(Account row) {
            return !String.IsNullOrWhiteSpace(email) && !String.IsNullOrWhiteSpace(row.email) &&
                String.Equals(email.Trim(),row.email.Trim(),StringComparison.OrdinalIgnoreCase) &&
                row.account_key.StartsWith(userId+"::",StringComparison.Ordinal);
        }
        // Directly accessible spaces use the current Codex session, even without a separate snapshot.
        internal int Expand(Roster data,WorkspaceNames preferences=null) {
            Check(data.active_account_key);
            var list=data.accounts.ToList();
            var added=0;
            foreach(var space in Spaces) {
                var key=Key(space.accountId);
                var row=list.FirstOrDefault(a=>a.account_key==key);
                if(row==null) {
                    if(preferences!=null && preferences.Skipped(key)) continue;
                    bool linked=space.Accessible && Owns(data.Active);
                    row=new Account {account_key=key,email=data.Active.email,Linked=linked,Pending=!linked,NeedsLogin=space.NeedsSignIn};
                    list.Add(row);added++;
                }
                row.NativeName=space.Title;
            }
            data.accounts=list.ToArray();
            return added;
        }
    }

    // The switch request may already have taken effect when the RPC has no result.
    // Keep this separate from an explicit identity mismatch or a failed preflight.
    internal sealed class WorkspaceReplyMissing : InvalidOperationException {
        internal WorkspaceReplyMissing():base("Codex 未确认此工作空间请求。") {}
    }

    internal interface ISessionClient : IDisposable {
        Session List(bool refresh);
        Session Select(Session active,string accountId);
        UsageSample ReadUsage(Session expected);
    }

    // The installed Codex CLI owns authentication, membership checks and workspace selection.
    // Only metadata is exchanged over stdio. No tokens, auth file parsing or HTTP header overrides.
    internal sealed class CodexSessions : ISessionClient {
        sealed class Result {
            public string activeSessionId {get;set;}
            public Session[] sessions {get;set;}
        }
        readonly JavaScriptSerializer json=new JavaScriptSerializer();
        readonly Process process;
        int sequence;
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int GetPackagesByPackageFamily(string family,ref uint count,[Out]IntPtr[] names,ref uint size,IntPtr buffer);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int GetPackagePathByFullName(string name,ref uint size,StringBuilder path);
        internal static string Locate() {
            uint count=0,length=0;
            if(GetPackagesByPackageFamily(LocalBackend.Family,ref count,null,ref length,IntPtr.Zero)==122 &&
                count>0 && count<=32 && length>0 && length<65536) {
                var names=new IntPtr[count];
                var buffer=Marshal.AllocHGlobal((int)length*2);
                try {
                    if(GetPackagesByPackageFamily(LocalBackend.Family,ref count,names,ref length,buffer)==0) {
                        foreach(var ptr in names) {
                            if(ptr==IntPtr.Zero) continue;
                            var name=Marshal.PtrToStringUni(ptr);
                            uint size=32768;
                            var root=new StringBuilder((int)size);
                            if(GetPackagePathByFullName(name,ref size,root)!=0) continue;
                            var exe=Path.Combine(root.ToString(),@"app\resources\codex.exe");
                            if(File.Exists(exe)) return exe;
                        }
                    }
                } finally {Marshal.FreeHGlobal(buffer);}
            }
#if PACKAGED
            return null;
#else
            return Path.Combine(LocalBackend.CliDir,"codex.exe");
#endif
        }
        readonly CancellationToken cancel;
        internal CodexSessions(string quotaHome=null, CancellationToken cancel=default(CancellationToken)) {
            this.cancel=cancel;
            cancel.ThrowIfCancellationRequested();
            var exe=Locate();
            var info=new ProcessStartInfo(exe,quotaHome==null?"app-server --stdio":"app-server --stdio -c cli_auth_credentials_store=file") {
                CreateNoWindow=true,UseShellExecute=false,RedirectStandardInput=true,
                RedirectStandardError=true,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8,
                WorkingDirectory=quotaHome??Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };
            info.EnvironmentVariables["CODEX_HOME"]=quotaHome??LocalBackend.Home;
            if(quotaHome!=null) QuotaProfile.Isolate(info,quotaHome);
            process=Process.Start(info);
            try {
                process.BeginErrorReadLine();
                Call("initialize",new {clientInfo=new {name="codex_account_switcher",title=Program.ProductName,version="1.0.0"},
                    capabilities=new {experimentalApi=true}});
                process.StandardInput.WriteLine("{\"method\":\"initialized\",\"params\":{}}");
            } catch { Dispose();throw; }
        }
        object Call(string method,object args) {
            cancel.ThrowIfCancellationRequested();
            var id=++sequence;
            process.StandardInput.WriteLine(json.Serialize(new {jsonrpc="2.0",id=id,method=method,@params=args}));
            var timer=Stopwatch.StartNew();
            while(timer.ElapsedMilliseconds<25000) {
                var line=process.StandardOutput.ReadLineAsync();
                if(!line.Wait(Math.Max(1,25000-(int)timer.ElapsedMilliseconds),cancel) || line.Result==null) break;
                var msg=json.Deserialize<Dictionary<string,object>>(line.Result);
                object value;
                if(msg==null || !msg.TryGetValue("id",out value) || !Object.Equals(value,id) || msg.ContainsKey("method")) continue;
                if(msg.TryGetValue("result",out value) && value!=null) return value;
                if(method=="accountSession/switch") throw new WorkspaceReplyMissing();
                throw new InvalidOperationException("无法读取 Codex 会话信息，请刷新后重试。");
            }
            throw new TimeoutException();
        }
        Session Active(object result) {
            var list=json.ConvertToType<Result>(result);
            var login=(list.sessions??new Session[0]).SingleOrDefault(s=>s.isActive);
            if(login==null || (list.activeSessionId!=null && login.sessionId!=list.activeSessionId))
                throw new InvalidOperationException("未找到可用的 Codex 登录。");
            return login;
        }
        public Session List(bool refresh) {return Active(Call("accountSession/list",new {refreshWorkspaceMetadata=refresh}));}
        public UsageSample ReadUsage(Session expected) {
            var current=List(false);
            current.Check(expected.ActiveKey);
            if(current.sessionId!=expected.sessionId) throw new InvalidOperationException("当前登录已变化。");
            var reply=Call("account/rateLimits/read",new {excludeResetCreditDetails=true});
            return UsageSample.Parse(reply,current.selectedWorkspaceAccountId);
        }
        public Session Select(Session active,string accountId) {
            var reply=Active(Call("accountSession/switch",new {sessionId=active.sessionId,accountId=accountId,allowBrowserLogin=false}));
            reply.Check(active.Key(accountId));
            if(reply.sessionId!=active.sessionId) throw new InvalidOperationException("当前登录已变化。");
            return reply;
        }
        public void Dispose() {
            try {process.StandardInput.Close();} catch(IOException) {}
            try {
                // Signal EOF first. Only a background reader can receive a cancellation token.
                var timer=Stopwatch.StartNew();
                while(!process.WaitForExit(80)) {
                    if(timer.ElapsedMilliseconds < (cancel.IsCancellationRequested ? 160 : 4000)) continue;
                    process.Kill();
                    process.WaitForExit(2000);
                    break;
                }
            } catch(InvalidOperationException) {}
            finally {process.Dispose();}
        }
    }
}
