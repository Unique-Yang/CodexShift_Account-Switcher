using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;


namespace Switcher {
    internal sealed class Account {
        public int number { get; set; }
        public string account_key { get; set; }
        public string alias { get; set; }
        public string email { get; set; }
        public string account_name { get; set; }
        public string plan { get; set; }
        public bool active { get; set; }
        public object usage { get; set; }
        internal Quota Quota;
        internal string Workspace;
        internal bool Multiple;
        internal string NativeName;
        internal bool Pending,NeedsLogin,Linked,QuotaOnly;
        internal bool Stored {get{return !Linked && !Pending;}}
        internal Account DisplayCopy() {return (Account)MemberwiseClone();}
        internal string PlanText {
            get {
                var p=First(plan,Linked?"当前登录可用":"未知套餐");
                return Char.ToUpperInvariant(p[0])+p.Substring(1);
            }
        }
        // Group by login, never by an editable nickname or a workspace display name.
        internal string GroupKey {
            get {
                int split=account_key.IndexOf("::",StringComparison.Ordinal);
                if(split<1 || String.IsNullOrWhiteSpace(email) ||
                   account_key.StartsWith("apikey::",StringComparison.OrdinalIgnoreCase)) return "id:"+account_key;
                return "login:"+account_key.Substring(0,split)+"::"+email.Trim().ToUpperInvariant();
            }
        }

        public string Title {
            get { return Multiple ? Workspace : First(email,alias,account_name,"账号 " + number); }
        }
        public string Details {
            get {
                return String.Join("   ·   ",new[]{ PlanText,Multiple?email:Workspace }
                    .Where(x=>!String.IsNullOrWhiteSpace(x) && x!=Title).Distinct());
            }
        }
        static string First(params string[] items) {
            return items.First(x => !String.IsNullOrWhiteSpace(x)).Trim();
        }
    }

    internal sealed class Roster {
        public Account[] accounts { get; set; }
        public string active_account_key { get; set; }
        internal string RegistryActiveKey;
        internal bool SessionUnknown;
        internal bool SessionVerified;
        internal bool RegistryConflict {get{return RegistryActiveKey!=null && RegistryActiveKey!=active_account_key;}}
        // The registry may keep yesterday's selection when Codex changes workspace in place.
        // Keep its original identity for write checks. Never infer the active row from name or quota.
        internal bool Align(Session session) {
            string key=null;
            Account linked=null;
            if(session!=null) {
                session.Check(session.ActiveKey);
                if(accounts.Any(a=>a.Stored && a.account_key==session.ActiveKey)) key=session.ActiveKey;
                else {
                    var owner=accounts.FirstOrDefault(a=>a.Stored && session.Owns(a));
                    var space=session.Spaces.FirstOrDefault(w=>w.accountId==session.selectedWorkspaceAccountId);
                    if(owner!=null && space!=null && !space.NeedsSignIn) {
                        key=session.ActiveKey;
                        linked=new Account{account_key=key,email=owner.email,Linked=true,NativeName=space.Title};
                    }
                }
            }
            if(RegistryActiveKey==null) RegistryActiveKey=active_account_key??"";
            bool changed=active_account_key!=key || SessionUnknown!=(key==null);
            if(changed) {
                accounts=accounts.Where(a=>a.Stored).ToArray();
                if(linked!=null) accounts=accounts.Concat(new[]{linked}).ToArray();
            }
            SessionUnknown=key==null;
            active_account_key=key;
            foreach(var a in accounts) a.active=key!=null && a.account_key==key;
            SessionVerified=key!=null && session.Owns(Active);
            return changed;
        }
        public static Roster Parse(string json) {
            Roster roster;
            try { roster = new JavaScriptSerializer().Deserialize<Roster>(json); }
            catch { throw new InvalidOperationException("无法识别账号列表，请检查 codex-auth 的版本。"); }
            if (roster == null || roster.accounts == null ||
                roster.accounts.Any(a => a == null || a.number < 1 || String.IsNullOrEmpty(a.account_key)) ||
                roster.accounts.Select(a => a.number).Distinct().Count() != roster.accounts.Length ||
                roster.accounts.Select(a => a.account_key).Distinct().Count() != roster.accounts.Length ||
                roster.accounts.Count(a => a.active) > 1 ||
                roster.accounts.Any(a => a.active != (a.account_key == roster.active_account_key)) ||
                (!String.IsNullOrEmpty(roster.active_account_key) && !roster.accounts.Any(a => a.active)))
                throw new InvalidOperationException("本地账号状态不一致。请关闭其他切换工具后刷新。");
            return roster;
        }

        public Account Active { get { return accounts.SingleOrDefault(a => a.active); } }
        // Row controls close over their Account. Keep those objects when only their values changed.
        internal bool UpdateMatchingRows(Roster next) {
            if(active_account_key!=next.active_account_key || SessionUnknown!=next.SessionUnknown ||
               accounts.Length!=next.accounts.Length) return false;
            var byKey=next.accounts.ToDictionary(a=>a.account_key,StringComparer.Ordinal);
            foreach(var row in accounts) {
                Account fresh;
                if(!byKey.TryGetValue(row.account_key,out fresh) || row.GroupKey!=fresh.GroupKey ||
                    row.active!=fresh.active || row.Linked!=fresh.Linked || row.Pending!=fresh.Pending ||
                    row.QuotaOnly!=fresh.QuotaOnly || row.NeedsLogin!=fresh.NeedsLogin) return false;
            }
            RegistryActiveKey=next.RegistryActiveKey;
            SessionVerified=next.SessionVerified;
            foreach(var row in accounts) {
                var fresh=byKey[row.account_key];
                row.number=fresh.number;
                row.email=fresh.email;
                row.alias=fresh.alias;
                row.account_name=fresh.account_name;
                row.NativeName=fresh.NativeName??row.NativeName;
                row.plan=fresh.plan??row.plan;
                row.usage=fresh.usage;
                if(fresh.Linked && fresh.Quota!=null && fresh.Quota.Online && fresh.Quota.HasData) row.Quota=fresh.Quota;
                else row.Quota=row.Quota.Cached();
            }
            return true;
        }
        public void CheckSelection(Account target, string original) {
            if (original != active_account_key || (target != null && (SessionUnknown || target.Pending || target.QuotaOnly || target.account_key==original ||
                (target.Linked ? Active==null || Active.GroupKey!=target.GroupKey :
                !accounts.Any(a => a.Stored && !a.active && a.account_key==target.account_key)))))
                throw new InvalidOperationException("账号列表已变化，请刷新后重新选择。");
        }
    }

    internal interface IBackend {
        Roster List(CancellationToken cancel=default(CancellationToken));
        void Switch(string workspaceKey);
        void Login();
        bool CloseApp(Action<string> report);
        void EnsureClosed();
        void Reopen();
        void WaitForRefresh();
        void Snapshot();
    }

    // Only used before shutdown. Never substitute this check for the fresh read before a write.
    internal interface ISwitchProbe {
        Roster Preflight(string previousKey);
        long LoginStamp();
    }
    internal sealed class RegistryUnavailable : InvalidOperationException {
        internal RegistryUnavailable(string message):base(message) {}
    }
    internal sealed class SwitchRejected : InvalidOperationException {
        internal SwitchRejected(string message):base(message) {}
    }

    internal sealed class StartupTimeout : InvalidOperationException {
        internal StartupTimeout(string message):base(message) {}
    }
    internal sealed class Workflow {
        readonly IBackend backend;
        readonly WorkspaceNames preferences;
        public Workflow(IBackend backend,WorkspaceNames preferences=null) { this.backend = backend;this.preferences=preferences; }

        public string Summary {get;private set;}
        internal Roster Verified {get;private set;}
        internal bool CheckingStartup {get;private set;}
        internal bool CheckingLogin {get;private set;}
        bool missingReply;
        internal bool MatchesTarget(Roster data,Account target) {
            if(target==null || data==null || data.SessionUnknown || data.Active==null ||
               data.Active.account_key!=target.account_key) return false;
            // Registry flags alone can refer to the last saved workspace while the
            // active native session is in another workspace of the same login.
            return !missingReply || (data.SessionVerified && data.Active.GroupKey==target.GroupKey);
        }

        // Account state can briefly be unavailable after a process exits or a login changes.
        // Never retry a write just because a read still shows the previous workspace.
        Roster ReadState(string expected,string previous,Action<string> report,bool preflight=false) {
            var probe=backend as ISwitchProbe;
            var watch=Stopwatch.StartNew();
            for(int attempt=0;;attempt++) {
                try {
                    var data=attempt==0 && preflight && probe!=null ? probe.Preflight(previous) : backend.List();
                    // A different, known third account is not a transient result.
                    bool stale=data.SessionUnknown || (data.active_account_key!=expected && data.active_account_key==previous);
                    if(!stale || attempt>=2 || watch.ElapsedMilliseconds>=2000) return data;
                } catch(RegistryUnavailable) {
                    // A local reader may lose a race with a file lock. Do not retry invalid
                    // data, failed integrity checks or a reader that already timed out.
                    if(attempt>=2 || watch.ElapsedMilliseconds>=2000) throw;
                }
                report("正在复核登录状态…");
                Thread.Sleep(attempt==0?120:300);
            }
        }
        void SwitchStored(Account target,Roster before,Action<string> report) {
            var probe=backend as ISwitchProbe;
            long stamp=probe==null?0:probe.LoginStamp();
            try {backend.Switch(target.account_key);}
            catch(SwitchRejected) {
                // Only retry a completed, rejected command with an unchanged login file,
                // unchanged selection and an unambiguous saved target. Never retry a timeout.
                if(stamp==0 || before.Active==null || !before.Active.Stored || before.RegistryConflict ||
                   probe.LoginStamp()!=stamp) throw;
                report("切换命令未完成，正在核对原登录…");
                Thread.Sleep(180);
                var current=backend.List();
                current.CheckSelection(target,before.active_account_key);
                if(current.RegistryConflict || current.Active==null || !current.Active.Stored ||
                   current.Active.GroupKey!=before.Active.GroupKey || probe.LoginStamp()!=stamp) throw;
                backend.EnsureClosed();
                backend.Switch(target.account_key);
            }
        }
        public void Run(Account target, string previousKey, Action<string> report,bool syncOnly=false) {
            report("正在核对账号列表…");
            Summary=null;
            Verified=null;
            missingReply=CheckingStartup=CheckingLogin=false;
            var initial=target==null?backend.List():ReadState(previousKey,previousKey,report,true);
            initial.CheckSelection(target, previousKey);
            report("正在等待桌面应用退出…");
            bool wasOpen = backend.CloseApp(report);
            bool started = false;
            try {
                var before=target==null?backend.List():ReadState(previousKey,previousKey,report);
                before.CheckSelection(target, previousKey);
                backend.EnsureClosed();
                if(syncOnly) {
                    report("正在同步当前登录…");
                } else if (target == null) {
                    report("请在浏览器中完成登录，可在登录窗口取消。");
                    backend.Login();
                } else {
                    report("正在切换账号…");
                    if(target.Linked || (before.Active!=null && before.Active.Linked && before.Active.GroupKey==target.GroupKey)) {
                        using(var client=((IDiscovery)backend).OpenSession()) {
                            var login=client.List(false);
                            login.Check(previousKey);
                            var space=login.Spaces.SingleOrDefault(w=>login.Key(w.accountId)==target.account_key);
                            if(space==null || (!space.NeedsSignIn && !space.canAccessWithSession.HasValue)) {
                                login=client.List(true);
                                login.Check(previousKey);
                                space=login.Spaces.SingleOrDefault(w=>login.Key(w.accountId)==target.account_key);
                            }
                            if(!login.Owns(target) || space==null || !space.Accessible)
                                throw new InvalidOperationException("当前登录已无法直接访问该空间，请刷新或重新授权。");
                            backend.EnsureClosed();
                            // Do not repeat the write. Dispose this client before consulting
                            // a fresh session, even if the server returned an RPC error.
                            try {client.Select(login,space.accountId).Check(target.account_key);}
                            catch(WorkspaceReplyMissing) {missingReply=true;}
                            catch(TimeoutException) {missingReply=true;}
                            catch(IOException) {missingReply=true;}
                        }
                    } else SwitchStored(target,before,report);
                    report(missingReply?"正在复核实际工作空间…":"正在核对目标账号…");
                }
                var saved=target==null?backend.List():ReadState(target.account_key,previousKey,report);
                var now = saved.Active;
                // If the first read still shows the original login, restore the desktop
                // that was open anyway, then verify the requested key after startup.
                bool deferred=missingReply && wasOpen && (now==null || now.account_key==previousKey);
                if(!deferred) {
                    if (target!=null && now!=null && now.account_key==previousKey)
                        throw new InvalidOperationException("仍是原账号，未确认切换。请检查目标空间是否需要重新授权。");
                    if (now==null || (target!=null && !MatchesTarget(saved,target)))
                        throw new InvalidOperationException("无法确认当前账号，请刷新列表并核对后再使用。");
                }
                if(syncOnly && now.account_key!=previousKey) throw new RestoreFailure();
                if(target==null && backend is IDiscovery) {
                    Summary=new WorkspaceSync(backend,(IDiscovery)backend).Run(saved,report,preferences,!syncOnly);
                    if(backend.List().active_account_key!=now.account_key) throw new RestoreFailure();
                }
                report("正在启动 Codex 桌面应用…");
                started = true;
                CheckingStartup=target!=null;
                try {
                    backend.Reopen();
                    report("正在确认 Codex 启动和登录状态…");
                    backend.WaitForRefresh();
                } catch(Exception ex) {
                    // Windows can lose a helper during startup. Only retry observation:
                    // never launch, switch, import or select the workspace a second time.
                    if(target==null || ex is StartupTimeout ||
                       !(ex is System.ComponentModel.Win32Exception || ex is IOException ||
                         ex is UnauthorizedAccessException || ex is InvalidOperationException ||
                         ex is TimeoutException)) throw;
                    report("正在重新确认 Codex 窗口…");
                    backend.WaitForRefresh();
                }
                CheckingStartup=false;
                CheckingLogin=target!=null;
                var latest=target==null?backend.List():ReadState(target.account_key,previousKey,report);
                if (latest.SessionUnknown)
                    throw new InvalidOperationException("Codex 已启动，暂时无法核实登录。请按 F5 刷新。");
                if(missingReply && latest.active_account_key==previousKey)
                    throw new InvalidOperationException("仍在使用原工作空间。请刷新并检查目标空间的授权。");
                CheckingLogin=false;
                if (target!=null ? !MatchesTarget(latest,target) : latest.active_account_key!=now.account_key)
                    throw new InvalidOperationException("当前账号又发生了变化，已停止保存。请检查其他切换工具。");
                if(latest.Active.Stored && !latest.RegistryConflict) {
                    report("正在保存已核实的账号…");
                    backend.Snapshot();
                }
                if(target!=null) Verified=latest;
            } catch (RestoreFailure) {throw;}
            catch (Exception error) {
                if (wasOpen && !started) {
                    try { backend.Reopen(); }
                    catch { throw new InvalidOperationException(error.Message + "\n请手动打开 Codex。"); }
                }
                throw;
            }
        }
    }

    internal sealed class LocalBackend : IBackend, IQuotaSource, IDiscovery, IRemoval, ISwitchProbe {
        public ISessionClient OpenSession(CancellationToken cancel=default(CancellationToken)) {return new CodexSessions(null,cancel);}
        internal const string Family = "OpenAI.Codex_2p2nqsd0c76g0";
#if PACKAGED
        internal static readonly string AuthExe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"runtime","codex-auth.exe");
        internal static void CheckRuntime() {
            if(!File.Exists(AuthExe)) throw new InvalidOperationException("缺少账号管理组件，请使用安装包修复。");
            using(var hash=System.Security.Cryptography.SHA256.Create())
            using(var file=File.OpenRead(AuthExe)) {
                if(BitConverter.ToString(hash.ComputeHash(file)).Replace("-","")!=
                    "F9D04BBDEF75E3A79317628BC7D5C68CD9E977A88A49DA55EF659AA300ACB64E")
                    throw new InvalidOperationException("账号管理组件校验失败，请使用安装包修复。");
            }
        }
#else
        static readonly string Npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
        static readonly string AuthExe = Path.Combine(Npm, @"node_modules\@loongphy\codex-auth\node_modules\@loongphy\codex-auth-win32-x64\bin\codex-auth.exe");
        internal static readonly string CliDir = Path.Combine(Npm, @"node_modules\@openai\codex\node_modules\@openai\codex-win32-x64\vendor\x86_64-pc-windows-msvc\bin");
#endif
        internal static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");

        static string Auth(string arguments, string failure, bool interactive = false, CancellationToken cancel=default(CancellationToken)) {
            cancel.ThrowIfCancellationRequested();
#if PACKAGED
            CheckRuntime();
#else
            if (!File.Exists(AuthExe)) throw new InvalidOperationException("找不到本机的 codex-auth。请检查 npm 全局安装目录。");
#endif
            var info = new ProcessStartInfo(AuthExe, arguments) {
                UseShellExecute = false, CreateNoWindow = !interactive, WorkingDirectory = Path.GetDirectoryName(AuthExe),
                RedirectStandardOutput = !interactive, RedirectStandardError = !interactive
            };
            if (!interactive) info.StandardOutputEncoding = Encoding.UTF8;
            if (interactive) {
                var cli=CodexSessions.Locate();
                if (!File.Exists(cli)) throw new InvalidOperationException("未找到 Codex CLI，请检查桌面应用安装。");
                info.EnvironmentVariables["PATH"] = Path.GetDirectoryName(cli) + ";" + info.EnvironmentVariables["PATH"];
            }
            info.EnvironmentVariables["CODEX_HOME"] = Home;
            using (var process = Process.Start(info)) {
                if (interactive) process.WaitForExit();
                else {
                    var output = process.StandardOutput.ReadToEndAsync();
                    var errors = process.StandardError.ReadToEndAsync();
                    if (arguments.StartsWith("list ")) {
                        WaitForList(process,arguments.Contains("--api ") ? 15000 : 30000,cancel);
                    } else process.WaitForExit(); // Never interrupt an account write.
                    Task.WaitAll(output, errors);
                    if (process.ExitCode == 0) return output.Result;
                }
                if (process.ExitCode != 0) {
                    if(arguments=="list --skip-api --json") throw new RegistryUnavailable(failure);
                    if(arguments.StartsWith("switch ",StringComparison.Ordinal)) throw new SwitchRejected(failure);
                    throw new InvalidOperationException(failure);
                }
                return "";
            }
        }
        // Only used for the list subprocess. A login, import or switch must finish its write.
        internal static void WaitForList(Process reader,int timeout,CancellationToken cancel) {
            var timer=Stopwatch.StartNew();
            while(!cancel.IsCancellationRequested && timer.ElapsedMilliseconds<timeout) {
                int remaining=Math.Max(1,timeout-(int)timer.ElapsedMilliseconds);
                if(reader.WaitForExit(cancel.CanBeCanceled ? Math.Min(60,remaining) : remaining)) return;
            }
            try { reader.Kill(); } catch(InvalidOperationException) { if(!reader.HasExited) throw; }
            if(!reader.WaitForExit(2000)) throw new InvalidOperationException("额度查询未退出，请稍后重试。");
            cancel.ThrowIfCancellationRequested();
            throw new InvalidOperationException("读取本地列表超时，请稍后刷新。");
        }
        static Roster Registry(CancellationToken cancel) {
            return Roster.Parse(Auth("list --skip-api --json", "读取账号失败。请检查 codex-auth 后重试。",false,cancel));
        }
        public long LoginStamp() {
            try {
                var file=new FileInfo(Path.Combine(Home,"auth.json"));
                if(file.Exists && file.Length>0) return file.LastWriteTimeUtc.Ticks;
            } catch(IOException) {} catch(UnauthorizedAccessException) {}
            return 0;
        }
        string verifiedKey;
        long verifiedStamp;
        readonly Stopwatch verifiedAge=new Stopwatch();
        public Roster Preflight(string previousKey) {
            if(previousKey!=null && previousKey==verifiedKey && verifiedStamp!=0 &&
                verifiedAge.ElapsedMilliseconds<60000 && LoginStamp()==verifiedStamp) {
                var local=Registry(CancellationToken.None);
                if(local.active_account_key==previousKey && LoginStamp()==verifiedStamp) return local;
            }
            return List();
        }
        public Roster List(CancellationToken cancel=default(CancellationToken)) {
            long stamp=LoginStamp();
            verifiedKey=null;
            var data=Registry(cancel);
            if(data.accounts.Any(a=>a.account_key.Contains("::") &&
                !a.account_key.StartsWith("apikey::",StringComparison.OrdinalIgnoreCase)) &&
                (data.Active==null || !data.Active.account_key.StartsWith("apikey::",StringComparison.OrdinalIgnoreCase))) {
                try {
                    using(var client=OpenSession(cancel)) data.Align(client.List(false));
                    if(!data.SessionUnknown && !data.RegistryConflict && stamp!=0 && stamp==LoginStamp()) {
                        verifiedStamp=stamp;
                        verifiedKey=data.active_account_key;
                        verifiedAge.Restart();
                    }
                } catch(Exception) {
                    cancel.ThrowIfCancellationRequested();
                    // Do not present an old registry flag as a confirmed login.
                    data.Align(null);
                }
            }
            return data;
        }
        public Roster FetchQuota(CancellationToken cancel=default(CancellationToken)) {
            return Roster.Parse(Auth("list --api --json", "无法更新额度。",false,cancel));
        }
        internal static string SwitchArguments(string workspaceKey) {
            if (String.IsNullOrEmpty(workspaceKey) ||
                !System.Text.RegularExpressions.Regex.IsMatch(workspaceKey,@"\A[A-Za-z0-9_][A-Za-z0-9_.:@+-]*\z"))
                throw new InvalidOperationException("无法识别工作空间标识，请刷新账号列表。");
            return "switch " + workspaceKey + " --no-restart-daemon --json";
        }
        public void Switch(string workspaceKey) {
            Auth(SwitchArguments(workspaceKey),
                 "切换命令未完成，请刷新并核对当前账号。");
        }
        public void Remove(string[] keys) {
            Auth(Removal.Arguments(keys),"本机删除未完成，请先核对刷新后的列表。");
        }
        public void Login() {
            Auth("login", "登录已取消或未完成，请核对当前账号。", true);
        }
        public void WaitForRefresh() {
            var timer=Stopwatch.StartNew();
            var startup=new StartupMonitor();
            while(timer.ElapsedMilliseconds<8000) {
                if(startup.Ready(DesktopExit.MainWindow(),LoginStamp(),timer.ElapsedMilliseconds)) return;
                Thread.Sleep(160);
            }
            throw new StartupTimeout("未确认 Codex 窗口和登录状态，请检查应用是否打开。");
        }
        public void Snapshot() {
            var path = Path.Combine(Home, "auth.json");
            if (!File.Exists(path)) throw new InvalidOperationException("未找到本地登录文件，请确认桌面应用已登录。");
            Auth("import \"" + path + "\"", "桌面应用已启动，但保存账号快照失败。请核对登录状态。");
        }

        public static bool IsOpen() { return DesktopExit.IsOpen(); }
        public bool CloseApp(Action<string> report) {
            return DesktopExit.ShutDown(DesktopExit.Capture, report);
        }
        public void EnsureClosed() {
            if (IsOpen()) throw new InvalidOperationException("检测到桌面应用重新打开，尚未切换。请稍后重试。");
        }
        public void Reopen() {
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            using (Process.Start(explorer, @"shell:AppsFolder\" + Family + "!App")) { }
            for (int i = 0; i < 60; ++i) {
                Thread.Sleep(250);
                if (DesktopExit.Started()) return;
            }
            throw new StartupTimeout("未检测到应用重新启动。请核对当前账号并手动打开 Codex。");
        }
    }
}
