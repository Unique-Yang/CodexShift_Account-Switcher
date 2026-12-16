using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;

namespace Switcher {
    sealed class Mock : ISwitchProbe, IBackend, IQuotaSource, IRemoval {
        public void Remove(string[] keys) {
            Calls+="D";
            if(failed) throw new InvalidOperationException("remove failed");
            if(wrong) return;
            roster.accounts=roster.accounts.Where(a=>!keys.Contains(a.account_key)).ToArray();
            if(roster.Active==null) {
                if(roster.accounts.Length>0) roster.accounts[0].active=true;
                roster.active_account_key=roster.Active==null?null:roster.Active.account_key;
            }
        }
        public bool offline,slowQuota,slowList;
        public volatile bool readingList;
        public volatile bool readingQuota,quotaStopped;
        public bool switchedDuringRead;
        public static object Usage(double shortUsed,double weekUsed) {
            var now=DateTimeOffset.Now;
            return new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(
                new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new {
                    source="api",updated_at=now.ToUnixTimeSeconds(),refresh=new {status="ok"},
                    primary=new {used_percent=shortUsed,window_minutes=300,resets_at=now.AddHours(3).ToUnixTimeSeconds()},
                    secondary=new {used_percent=weekUsed,window_minutes=10080,resets_at=now.AddDays(4).ToUnixTimeSeconds()}
                }));
        }
        public Roster FetchQuota(CancellationToken cancel=default(CancellationToken)) {
            if(slowQuota) {
                slowQuota=false;
                readingQuota=true;
                try {
                    // Model a stalled provider. Only cancellation can finish within the UI test timeout.
                    if(cancel.WaitHandle.WaitOne(15000)) quotaStopped=true;
                    cancel.ThrowIfCancellationRequested();
                } finally {readingQuota=false;}
            }
            if(offline) throw new TimeoutException();
            var data=Sample();
            data.accounts[0].usage=Usage(26,62);
            data.accounts[1].usage=Usage(43,100);
            Array.Reverse(data.accounts);
            return data;
        }
        public string Calls = "";
        public bool wrong, blocked, failed, moved, later, snapshotError, closed, noLaunch;
        public int reads,unknownAt,staleAt,rejections,lockedAt;
        public bool changedFile,fast,launchProbeError,windowProbeError,neverConfirmed;
        public int confirmationAttempts;
        public bool loginReadError;
        public long LoginStamp() {return changedFile && Calls.Contains("S")?2:1;}
        public Roster Preflight(string key) {
            if(!fast) return List();
            Calls+="P";
            return roster;
        }
        public bool reopened;
        public Roster roster = Sample();
        public static Roster Sample() {
            return Roster.Parse(@"{""active_account_key"":""a"",""accounts"":[
                {""number"":1,""active"":true,""account_key"":""a"",""email"":""studio@example.com"",""plan"":""business""},
                {""number"":2,""active"":false,""account_key"":""b"",""email"":""personal@example.com"",""plan"":""plus""}]}");
        }
        public Roster List(CancellationToken cancel=default(CancellationToken)) {
            reads++; Calls += "L";
            if(slowList && cancel.CanBeCanceled) {
                slowList=false;
                readingList=true;
                try {
                    cancel.WaitHandle.WaitOne(15000);
                    cancel.ThrowIfCancellationRequested();
                } finally { readingList=false; }
            }
            if(loginReadError && Calls.EndsWith("WL")) throw new System.ComponentModel.Win32Exception(299);
            if(reads==lockedAt) throw new RegistryUnavailable("busy");
            if(reads==unknownAt) {
                var unavailable=Sample();
                unavailable.Align(null);
                return unavailable;
            }
            if(reads==staleAt) return Sample();
            if (moved && reads == 2) roster.accounts[1].number=3;
            if (later && Calls.EndsWith("WL")) roster=Sample();
            return roster;
        }
        public void Switch(string workspaceKey) {
            switchedDuringRead=readingQuota;
            Calls+="S";
            if (workspaceKey!=roster.accounts[1].account_key) throw new Exception("wrong workspace");
            if(rejections>0) {rejections--;throw new SwitchRejected("switch refused");}
            if (failed) throw new InvalidOperationException("switch failed");
            if (!wrong) {
                roster.accounts[0].active=false; roster.accounts[1].active=true;
                roster.active_account_key=workspaceKey;
            }
        }
        public void Login() { Calls+="A"; if(failed) throw new InvalidOperationException("cancelled"); }
        public void EnsureClosed() { if (reopened) throw new InvalidOperationException("unexpected reopen"); }
        public bool CloseApp(Action<string> report) { Calls+="C"; if(blocked) throw new InvalidOperationException("still open"); return !closed; }
        public void Reopen() {
            Calls+="R";
            if(noLaunch) throw new StartupTimeout("app missing");
            if(launchProbeError) throw new System.ComponentModel.Win32Exception(299);
        }
        public void WaitForRefresh() {
            Calls+="W";
            confirmationAttempts++;
            if(neverConfirmed && confirmationAttempts>1) throw new StartupTimeout("no stable window");
            if(neverConfirmed || (windowProbeError && confirmationAttempts==1))
                throw new System.ComponentModel.Win32Exception(299);
        }
        public void Snapshot() { Calls+="I"; if(snapshotError) throw new InvalidOperationException("import failed"); }
    }
    sealed class DiscoveryMock : IBackend,IDiscovery,ISessionClient,IQuotaSource {
        public ManualResetEventSlim holdDiscovery;
        public volatile bool waiting,failDiscovery;
        CancellationToken discoveryCancel;
        public bool discoveryStopped;
        public Roster FetchQuota(CancellationToken cancel=default(CancellationToken)) {
            var rows=List();
            foreach(var row in rows.accounts) row.usage=Mock.Usage(21,42);
            return rows;
        }
        public string current="one",calls="",saved="one";
        public bool failRestore,failSave,deny,foreign,native,revoked,wrongUsage,hideSso;
        public int logins,visits,remoteReads,snapshots;
        public string lostReply;
        string pendingId;
        int afterRestart;
        public Roster List(CancellationToken cancel=default(CancellationToken)) {
            if(native) {
                var stored=new DiscoveryMock{saved=saved}.List();
                if(lostReply=="registry" && visits>0) return stored;
                if(lostReply=="veryLate" && calls.EndsWith("reopened") && ++afterRestart==4)
                    current=pendingId;
                stored.Align(List(false));
                return stored;
            }
            var a=(saved+","+current).Split(',').Distinct().Select((id,i)=>new Account{
                number=i+1,account_key="demo::"+id,active=id==current,email="test@example.com",plan="business"
            }).ToArray();
            return new Roster{accounts=a,active_account_key="demo::"+current};
        }
        public ISessionClient OpenSession(CancellationToken cancel=default(CancellationToken)){
            discoveryCancel=cancel;
            return this;
        }
        public void Dispose(){}
        public Session List(bool refresh) {
            if(refresh) remoteReads++;
            if(refresh && holdDiscovery!=null) {
                waiting=true;
                try {
                    if(!holdDiscovery.Wait(5000,discoveryCancel) || failDiscovery) throw new TimeoutException();
                } catch(OperationCanceledException) {
                    holdDiscovery=null;
                    discoveryStopped=true;
                    throw;
                }
            }
            return new Session {sessionId="test",isActive=true,userId=foreign?"outsider":"demo",selectedWorkspaceAccountId=current,email="test@example.com",
                workspaces=new[]{
                    new Membership{accountId="one",name="研发团队",canAccessWithSession=true},
                    new Membership{accountId="two",name="工作室"},
                    new Membership{accountId="two",name="duplicate"},
                    new Membership{accountId="three",kind="personal",canAccessWithSession=native?(bool?)!revoked:null},
                    new Membership{accountId="sso",canAccessWithSession=false,isDeactivated=hideSso},
                    new Membership{accountId="removed",isDeactivated=true}
                }};
        }
        public UsageSample ReadUsage(Session expected) {
            expected.Check("demo::"+current);
            var json=new System.Web.Script.Serialization.JavaScriptSerializer();
            var raw=json.DeserializeObject(json.Serialize(new {
                accountId=wrongUsage?"other":current,
                rateLimitsByLimitId=new {codex=new {planType="free",primary=new {
                    usedPercent=0,windowDurationMins=43200,resetsAt=DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds()}}}
            }));
            return UsageSample.Parse(raw,current);
        }
        public Session Select(Session session,string id) {
            if(id=="one" && failRestore) throw new InvalidOperationException();
            if(id=="two" && deny) throw new InvalidOperationException();
            if(id=="removed" || id=="sso") throw new Exception("access error");
            if(lostReply!=null) {
                visits++;calls+=" "+id;
                if(lostReply=="late" || lostReply=="veryLate") pendingId=id;
                else if(lostReply=="other") current="two";
                else if(lostReply!="unchanged") current=id;
                if(lostReply=="timeout") throw new TimeoutException();
                throw new WorkspaceReplyMissing();
            }
            current=id;visits++; calls+=" "+id;
            return List(false);
        }
        public void Switch(string key) {
            if(failRestore) throw new InvalidOperationException();
            current=key.Split(':').Last();
        }
        public void Login(){logins++;}
        public void EnsureClosed(){}
        public bool CloseApp(Action<string> report){calls+=" closed";return true;}
        public void Reopen(){
            calls+=" reopened";
            if(pendingId!=null && lostReply=="late") current=pendingId;
        }
        public void WaitForRefresh(){}
        public void Snapshot(){
            snapshots++;
            if(failSave && current!="one") throw new IOException();
            saved+=","+current;
        }
    }
    static class Checks {
        static void CheckStartup() {
            var probe=new StartupMonitor();
            var first=new IntPtr(1);
            var second=new IntPtr(2);
            Assert(!probe.Ready(IntPtr.Zero,1,0) && !probe.Ready(IntPtr.Zero,1,1500),"process alone is not a ready window");
            Assert(!probe.Ready(first,0,1600) && !probe.Ready(first,0,2600),"missing login metadata keeps fallback");
            Assert(!probe.Ready(first,1,2700) && !probe.Ready(first,1,3400),"new main window must stabilize");
            Assert(!probe.Ready(second,1,3500) && !probe.Ready(second,2,4300),"changing window or login restarts settling");
            Assert(!probe.Ready(second,2,5099) && probe.Ready(second,2,5100),"settled window proceeds to final verification");
            var fast=new StartupMonitor();
            Assert(!fast.Ready(first,1,0) && fast.Ready(first,1,800),"stable startup leaves wait after 800 ms instead of 8000 ms");
        }
        static void CheckLinked() {
            var demo=new DiscoveryMock{saved="one,two",native=true,failSave=true};
            var roster=demo.List();
            var login=demo.List(true);
            login.Expand(roster);
            var personal=roster.accounts.Single(a=>a.Linked);
            Assert(!personal.Pending && !personal.Stored && personal.NativeName=="个人空间" && !personal.active &&
                Removal.Group(roster,personal).Length==2 && demo.visits==0,"accessible session-only membership");
            var isolated=new DiscoveryMock{native=true,current="three"};
            var independent=QuotaProfile.VerifiedRead(isolated,personal);
            var reading=new QuotaProfile.Reading{Row=new Account{account_key=personal.account_key,email=personal.email,Linked=true,QuotaOnly=true},Sample=independent};
            QuotaProfile.Merge(roster,new[]{reading});
            Assert(personal.Quota.Online && personal.Quota.Short.Remaining==100 && personal.Quota.Short.Reset.HasValue &&
                !personal.QuotaOnly && demo.current=="one" && isolated.visits==0 && demo.calls=="","independent read keeps switch and session untouched");
            var other=demo.List();
            QuotaProfile.Merge(other,new[]{reading});
            Assert(other.accounts.Single(a=>a.Linked).QuotaOnly && other.Active.account_key=="demo::one","isolated quota remains visible without selecting another login");
            var wrongProfile=false;
            try {QuotaProfile.VerifiedRead(demo,personal);} catch(InvalidOperationException){wrongProfile=true;}
            Assert(wrongProfile && demo.visits==0,"independent login mismatch rejected without switch");
            QuotaProfile.Merge(roster,new QuotaProfile.Reading[0]);
            Assert(personal.Quota.Short.Remaining==100,"one unavailable profile cannot overwrite another reading");
            var dir=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
            var prefs=new WorkspaceNames(dir);
            try {
                var flow=new Workflow(demo,prefs);
                flow.Run(null,"demo::one",s=>{},true);
                var sample=prefs.LoadUsage(personal.account_key);
                Assert(demo.current=="one" && sample!=null && prefs.LoadUsage("demo::one")==null &&
                    demo.calls==" closed three one reopened","native sync caches only personal and restores original");
                var quota=sample.Apply(personal,false);
                Assert(personal.PlanText=="Free" && quota.Short.Label=="30 天剩余" && quota.Short.Remaining==100 &&
                    !quota.Online && !quota.Week.Remaining.HasValue && quota.Short.Reset.HasValue,"single native limit round-trip");
                int online=demo.remoteReads;
                flow.Run(personal,"demo::one",s=>{});
                Assert(demo.remoteReads==online && flow.Verified.Active.Linked,"linked switch avoids redundant remote lookup");
                var selected=demo.List();
                Assert(selected.Active.Linked && selected.RegistryConflict && selected.Active.account_key==personal.account_key,
                    "active session-only space overrides registry");
                flow.Run(selected.accounts.First(a=>a.Stored),"demo::three",s=>{});
                Assert(demo.current=="one" && demo.visits==4,"switch to saved space via native session");
                demo.wrongUsage=true;
                prefs.Forget(personal.account_key);
                flow.Run(null,"demo::one",s=>{},true);
                Assert(demo.current=="one" && prefs.LoadUsage(personal.account_key)==null && flow.Summary.Contains("未完成"),
                    "wrong usage blocked and original restored");
                demo.revoked=true;
                bool blocked=false;
                try {flow.Run(personal,"demo::one",s=>{});} catch(InvalidOperationException){blocked=true;}
                Assert(blocked && demo.current=="one" && demo.visits==6,"recheck access before switching");
                login.selectedWorkspaceAccountId="three";
                login.email="another@example.com";
                roster.Align(login);
                Assert(roster.SessionUnknown && roster.Active==null,"cannot attach to different login");
            } finally {
                prefs.Forget(personal.account_key);
                if(Directory.Exists(dir)) Directory.Delete(dir);
            }
        }
        static void RemovalChecks() {
            var demo=new DiscoveryMock{saved="one,two"};
            var data=demo.List();
            demo.List(true).Expand(data);
            var other=new Account{number=3,account_key="another::two",email=data.Active.email};
            data.accounts=data.accounts.Concat(new[]{other}).ToArray();
            var row=data.accounts[1];
            var all=new Removal(data,row,true);
            var one=new Removal(data,row,false);
            Assert(!one.IncludesCurrent && all.IncludesCurrent && !all.Last && all.Count==2 &&
                Removal.Arguments(all.Keys.ToArray())=="remove demo::one demo::two --json","remove only saved spaces of selected login");
            bool refused=false;
            try {new Removal(data,data.accounts.First(a=>a.Pending),true);} catch(InvalidOperationException){refused=true;}
            Assert(refused,"unsaved membership cannot be removed");
            foreach(var k in new[]{"--all","demo::a --all","1","invalid@example.com","a::a\n","demo::a\"","a::b::c"}) {
                refused=false;
                try {Removal.Arguments(new[]{k});} catch(InvalidOperationException){refused=true;}
                Assert(refused,"reject unsafe or fuzzy remove selector");
            }
            Func<Roster> fresh=()=>{
                var r=demo.List();
                r.accounts=r.accounts.Concat(new[]{other}).Reverse().ToArray();
                return r;
            };
            var m=new Mock{roster=fresh()};
            one.Run(m,s=>{});
            Assert(one.Verified && m.Calls=="LDL" && m.roster.Active.account_key=="demo::one" && m.roster.accounts.Contains(other),"remove one after reorder without restarting");
            m=new Mock{roster=fresh()};
            all.Run(m,s=>{});
            Assert(m.Calls=="LCLDLR" && m.roster.Active==other && all.Verified,"remove current group and restart exactly once");
            other.active=false;
            m=new Mock{roster=demo.List()};
            var last=new Removal(m.roster,m.roster.Active,true);
            last.Run(m,s=>{});
            Assert(last.Last && last.Verified && m.roster.accounts.Length==0 && m.roster.Active==null,"last login removed without snapshot");
            foreach(var test in new[]{new Mock{roster=demo.List()},new Mock{roster=fresh(),blocked=true},
                new Mock{roster=fresh(),failed=true},new Mock{roster=fresh(),wrong=true}}) {
                var choice=new Removal(data,row,true);
                refused=false;
                try {choice.Run(test,s=>{});} catch(InvalidOperationException){refused=true;}
                Assert(refused && !choice.Verified && (test.failed || test.wrong ? test.Calls.EndsWith("R") : !test.Calls.Contains("D")),"stale list, close failure or failed deletion");
            }
            var prefs=new WorkspaceNames(null);
            prefs.Save("demo::two","hello");prefs.Skip("demo::two",true);prefs.Forget("demo::two");
            var discovery=new DiscoveryMock();
            var display=discovery.List();
            discovery.List(true).Expand(display,prefs);
            Assert(prefs.Read("demo::two")=="" && !display.accounts.Any(a=>a.account_key=="demo::two"),"clear label and skip removed workspace on refresh");
            new Workflow(discovery,prefs).Run(null,"demo::one",s=>{},true);
            Assert(!discovery.saved.Contains("two") && discovery.saved.Contains("three"),"sync respects removal");
            new Workflow(discovery,prefs).Run(null,"demo::one",s=>{});
            Assert(!prefs.Skipped("demo::two") && discovery.saved.Contains("two"),"explicit login restores discovery");
        }
        static void Assert(bool condition,string title) {
            if (!condition) throw new Exception(title);
            Console.WriteLine("PASS " + title);
        }
        static void Scenario(Mock mock,string calls,string title, bool success=false, bool add=false, string original="a") {
            bool ok=false;
            try { new Workflow(mock).Run(add?null:Mock.Sample().accounts[1],original,s=>{}); ok=true; }
            catch (InvalidOperationException) {}
            Assert(ok==success && mock.Calls==calls,title+" "+mock.Calls);
        }
        static int Fixture(string mode,string signal) {
            if(mode=="cascade") {
                using(var quit=EventWaitHandle.OpenExisting(signal+"Exit"))
                using(var ready=EventWaitHandle.OpenExisting(signal)) {
                    ready.Set();
                    return quit.WaitOne(10000)?0:1;
                }
            }
            using (var ready=EventWaitHandle.OpenExisting(signal))
            using (var form=new Form{Opacity=0,FormBorderStyle=FormBorderStyle.FixedToolWindow,Text="Switcher test fixture"}) {
                form.Shown+=(s,e)=>{ if (mode=="hidden") form.Hide(); ready.Set(); };
                form.FormClosing+=(s,e)=>{
                    if (mode=="tray") { e.Cancel=true; form.Hide(); }
                    if (mode=="prompt") e.Cancel=true;
                };
                using (var timer=new System.Windows.Forms.Timer{Interval=20000}) {
                    timer.Tick+=(s,e)=>Application.ExitThread(); timer.Start();
                    Application.Run(form);
                }
            }
            return 0;
        }
        static void CheckExitRace() {
            string signal=@"Local\SwitcherRace"+Guid.NewGuid().ToString("N");
            using(var ready=new EventWaitHandle(false,EventResetMode.ManualReset,signal))
            using(var quit=new EventWaitHandle(false,EventResetMode.ManualReset,signal+"Exit"))
            using(var child=Process.Start(new ProcessStartInfo(Application.ExecutablePath,"--fixture cascade "+signal) {
                UseShellExecute=false,CreateNoWindow=true
            })) {
                try {
                    if(!ready.WaitOne(5000)) throw new Exception("race fixture timeout");
                    bool denied=false,invalid=false,triggered=false;
                    try { DesktopExit.TryWhileRunning(child,p=>{throw new System.ComponentModel.Win32Exception(5);}); }
                    catch(System.ComponentModel.Win32Exception) {denied=true;}
                    try { DesktopExit.TryWhileRunning(child,p=>{throw new InvalidOperationException();}); }
                    catch(InvalidOperationException) {invalid=true;}
                    Assert(denied && invalid && !child.HasExited,"live process errors still block shutdown");
                    Process retained=null;
                    bool closed=DesktopExit.ShutDown(()=>{
                        if(child.HasExited) return new Process[0];
                        retained=Process.GetProcessById(child.Id);
                        if(retained.Handle==IntPtr.Zero) throw new Exception("missing fixture handle");
                        return new[]{retained};
                    },msg=>{
                        bool read=DesktopExit.TryWhileRunning(retained,p=>{
                            triggered=true;
                            quit.Set();
                            if(!child.WaitForExit(3000)) throw new Exception("race fixture did not exit");
                            // Same race as the tray fallback: the helper exited just after the check.
                            p.Refresh();
                            GC.KeepAlive(p.MainWindowHandle);
                        });
                        Assert(triggered && !read,"window query tolerates a helper exiting during tray shutdown");
                        Assert(!DesktopExit.TryWhileRunning(retained,p=>{throw new Exception("already exited");}),
                            "exited helper is not targeted a second time");
                    });
                    Assert(closed && triggered && child.ExitCode==0,"normal helper exit permits final shutdown verification");
                } finally { quit.Set();child.WaitForExit(1500); }
            }
        }
        static void CheckClose(string mode) {
            string signal="Local\\SwitcherTest"+Guid.NewGuid().ToString("N");
            using(var ready=new EventWaitHandle(false,EventResetMode.ManualReset,signal))
            using(var child=Process.Start(new ProcessStartInfo(Application.ExecutablePath,"--fixture "+mode+" "+signal) {
                UseShellExecute=false,CreateNoWindow=true
            })) {
                try {
                    if (!ready.WaitOne(8000)) throw new Exception("fixture timeout");
                    child.Refresh();
                    Assert((child.MainWindowHandle==IntPtr.Zero)==(mode=="hidden"),mode+" initial state");
                    bool fallback=false, closed=false;
                    try {
                        closed=DesktopExit.ShutDown(
                            ()=>child.HasExited ? new Process[0] : new[]{Process.GetProcessById(child.Id)},
                            msg=>fallback=true);
                    } catch (InvalidOperationException) { if(mode!="prompt") throw; }
                    if (mode=="prompt") Assert(!closed && !fallback && !child.HasExited,"foreground prompt protected");
                    else Assert(closed && child.WaitForExit(1500) && fallback==(mode!="exit") &&
                        (mode!="exit" || child.ExitCode==0),mode+" handled");
                } finally { if (!child.HasExited) {child.Kill();child.WaitForExit(2000);} }
            }
        }
        static async System.Threading.Tasks.Task WaitForUI(Func<bool> done) {
            var timer=Stopwatch.StartNew();
            while (!done()) {
                await System.Threading.Tasks.Task.Delay(20);
                if(timer.ElapsedMilliseconds>5000) throw new Exception("UI timeout");
            }
        }
        [STAThread] public static int Main(string[] args) {
            try {
                // Exercise the actual quick-window click and child process without reading saved logins.
                if(args.Length==1 && args[0]=="--from-menu") {
                    Program.RunPicker(new Mock(),true);
                    return 0;
                }
                if(args.Length==1 && args[0]=="--menu-click") {
                    var fixtureApp=new System.Windows.Application();
                    var button=new QuickButton(false){ShowInTaskbar=true,Title="快捷入口点击测试",
                        WindowStartupLocation=System.Windows.WindowStartupLocation.CenterScreen};
                    var watchdog=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};
                    var start=Stopwatch.StartNew();
                    watchdog.Tick+=(s,e)=>{if((!button.IsVisible && start.ElapsedMilliseconds>2500) || start.ElapsedMilliseconds>150000) button.Close();};
                    watchdog.Start();
                    fixtureApp.Run(button);
                    return 0;
                }
                if (args.Length==1 && args[0]=="--slow-list") { Thread.Sleep(15000); return 0; }
                if (args.Length==3 && args[0]=="--fixture") return Fixture(args[1],args[2]);
                if (args.Contains("--local") || args.Contains("--quota-check") || args.Contains("--prime-preview")) {
                    var live = new LocalBackend().List();
                    using(var client=new CodexSessions()) {
                        var native=client.List(true);
                        var prefs=new WorkspaceNames(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexAccountSwitcher","Workspaces"));
                        native.Expand(live,prefs);
                        Assert(!live.SessionUnknown && live.Active!=null && live.Active.account_key==native.ActiveKey,
                            "actual Codex session matches selected workspace");
                        Console.WriteLine("Registry corrected: "+live.RegistryConflict);
                        Console.WriteLine("Discovered {0}, pending {1}, additional login {2}, linked {3}",native.Spaces.Count(),live.accounts.Count(a=>a.Pending),live.accounts.Count(a=>a.NeedsLogin),live.accounts.Count(a=>a.Linked));
                        foreach(var row in live.accounts.Where(a=>a.Linked)) {
                            var sample=prefs.LoadUsage(row.account_key);
                            if(sample!=null) {
                                var limit=sample.Apply(row,false).Short;
                                Console.WriteLine("Linked plan {0}, minutes {1}, remaining {2}, reset {3}",row.PlanText,limit.Minutes,limit.Amount(DateTimeOffset.Now),limit.When(DateTimeOffset.Now));
                            }
                        }
                        Console.WriteLine("Selected workspace verified: "+(native.ActiveKey==live.active_account_key));
                        if(args.Contains("--prime-preview")) {
                            prefs.RememberLinked(live,native);
                            var snapshot=new LocalBackend().List();
                            var preview=prefs.Preview(snapshot);
                            Assert(preview.active_account_key==native.ActiveKey && live.accounts.Where(a=>a.Linked)
                                .All(a=>preview.accounts.Any(p=>p.Linked && p.account_key==a.account_key)),
                                "startup restores verified linked spaces before online discovery");
                            Console.WriteLine("Local startup rows in current group: "+preview.accounts.Count(a=>a.GroupKey==preview.Active.GroupKey));
                        }
                        if(args.Contains("--quota-check")) {
                            var online=new LocalBackend().FetchQuota();
                            var readings=QuotaProfile.ReadAll(live.accounts.Where(a=>a.Stored).ToArray(),prefs);
                            foreach(var row in live.accounts) row.Quota=new Quota();
                            QuotaProfile.Merge(live,readings);
                            Quota.Merge(live,online,prefs);
                            foreach(var row in live.accounts.Where(a=>a.Stored && a.GroupKey==live.Active.GroupKey && a.Quota.Online)) {
                                var saved=prefs.LoadUsage(row.account_key);
                                var cached=saved==null?new Quota():saved.CachedQuota();
                                Assert(!cached.Online && cached.Short.Remaining==row.Quota.Short.Remaining &&
                                    cached.Week.Remaining==row.Quota.Week.Remaining && cached.Short.Reset==row.Quota.Short.Reset &&
                                    cached.Week.Reset==row.Quota.Week.Reset,"disk cache matches online amounts and reset times for one workspace");
                            }
                            var eligible=live.accounts.Where(a=>a.Stored || a.Linked).ToArray();
                            foreach(var row in eligible)
                                Console.WriteLine("Source {0}, online {1}, quota {2}, reset {3}",row.Stored?"registry":"independent",
                                    row.Quota.Online,row.Quota.Short.Amount(DateTimeOffset.Now),row.Quota.Short.When(DateTimeOffset.Now));
                            using(var check=new CodexSessions()) {
                                var after=check.List(false);
                                Assert(after.sessionId==native.sessionId && after.ActiveKey==native.ActiveKey,"desktop session and workspace unchanged after automatic reads");
                            }
                            Assert(eligible.All(a=>a.Quota.Online && a.Quota.HasData && a.Quota.Short.Reset.HasValue),"all displayed spaces received fresh measurements");
                        }
                    }
                    Console.WriteLine("Local records: {0}, active: {1}, app running: {2}",live.accounts.Length,live.Active!=null,LocalBackend.IsOpen());
                    var current=DesktopExit.Capture();
                    try { Console.WriteLine("Desktop UI processes: "+current.Length+", visible: "+current.Count(p=>p.MainWindowHandle!=IntPtr.Zero)); }
                    finally { foreach (var p in current) p.Dispose(); }
                    return 0;
                }
                CheckExitRace();
                foreach (string mode in new[]{"exit","tray","hidden","prompt"}) CheckClose(mode);
                using(var cancel=new CancellationTokenSource())
                using(var child=Process.Start(new ProcessStartInfo(Application.ExecutablePath,"--slow-list"){
                    UseShellExecute=false,CreateNoWindow=true
                })) {
                    try {
                        cancel.CancelAfter(150);
                        var timer=Stopwatch.StartNew();
                        bool stopped=false;
                        try { LocalBackend.WaitForList(child,15000,cancel.Token); }
                        catch(OperationCanceledException) {stopped=true;}
                        Assert(stopped && child.HasExited && timer.ElapsedMilliseconds<3000,
                            "stalled list reader reaped in "+timer.ElapsedMilliseconds+" ms");
                    } finally { if(!child.HasExited) child.Kill(); }
                }
                string gui=@"C:\Program Files\WindowsApps\OpenAI.Codex_test\app\ChatGPT.exe";
                Assert(Program.OtherPicker(@"D:\One\Switcher.exe",@"D:\Two\Switcher.exe","CodexShift") &&
                    !Program.OtherPicker(@"D:\One\Switcher.exe",@"D:\One\Switcher.exe","CodexShift"),
                    "CodexShift accepts the new window title across installations");
                Assert(Program.OtherPicker(@"D:\One\Switcher.exe",@"D:\Two\Switcher.exe","Codex 账号切换") &&
                    !Program.OtherPicker(@"D:\One\Switcher.exe",@"d:\one\Switcher.exe","Codex 账号切换") &&
                    !Program.OtherPicker(@"D:\One\Switcher.exe",@"D:\Two\Switcher.exe","Other"),"identify only another picker installation");
                Assert(DesktopExit.Matches(LocalBackend.Family,gui,1,1),"packaged GUI matches");
                Assert(!DesktopExit.Matches(LocalBackend.Family,gui.Replace("ChatGPT.exe",@"resources\codex.exe"),1,1),"exclude CLI");
                Assert(!DesktopExit.Matches("other",gui,1,1),"exclude other packages");
                Assert(!DesktopExit.Matches(LocalBackend.Family,gui,2,1),"exclude other sessions");
                Assert(!DesktopExit.ShutDown(()=>new Process[0],s=>{}),"already closed");
                var unknown=new Mock();
                unknown.roster.Align(null);
                Scenario(unknown,"LLL","cannot write while login remains unknown",false,false,null);
                Scenario(new Mock{reopened=true},"LCLR","reopened before write");
                Scenario(new Mock(),"LCLSLRWLI","switch",true);
                Scenario(new Mock{fast=true},"PCLSLRWLI","fast preflight still verifies after exit and restart",true);
                Scenario(new Mock{lockedAt=1},"LLCLSLRWLI","first registry read fails then succeeds",true);
                Scenario(new Mock{lockedAt=3},"LCLSLLRWLI","registry busy after write never repeats switch",true);
                Scenario(new Mock{lockedAt=4},"LCLSLRWLLI","registry temporarily busy after relaunch",true);
                Scenario(new Mock{unknownAt=1},"LLCLSLRWLI","first session query unavailable",true);
                Scenario(new Mock{unknownAt=2},"LCLLSLRWLI","shutdown temporarily hides login",true);
                Scenario(new Mock{unknownAt=3},"LCLSLLRWLI","session unavailable after switch",true);
                Scenario(new Mock{staleAt=3},"LCLSLLRWLI","stale original immediately after switch",true);
                Scenario(new Mock{staleAt=4},"LCLSLRWLLI","stale original on restart",true);
                Scenario(new Mock{rejections=1},"LCLSLSLRWLI","first command rejected and original verified",true);
                Scenario(new Mock{rejections=2},"LCLSLSR","never issue a third command");
                Scenario(new Mock{rejections=1,changedFile=true},"LCLSR","no retry after login file changed");
                Scenario(new Mock{rejections=1,unknownAt=3},"LCLSLR","no retry with unverified login");
                Scenario(new Mock{blocked=true},"LC","app remained open");
                Scenario(new Mock{moved=true},"LCLSLRWLI","same key after reorder",true);
                Scenario(new Mock{wrong=true},"LCLSLLLR","wrong active account");
                Scenario(new Mock{failed=true},"LCLSR","switch failed");
                Scenario(new Mock{failed=true,closed=true},"LCLS","failed and previously closed");
                Scenario(new Mock{later=true},"LCLSLRWLLL","concurrent change");
                Scenario(new Mock{noLaunch=true},"LCLSLR","launch timeout avoids another wait");
                Scenario(new Mock{launchProbeError=true},"LCLSLRWLI","observe already launched application",true);
                Scenario(new Mock{windowProbeError=true},"LCLSLRWWLI","repeat only startup check",true);
                Scenario(new Mock{neverConfirmed=true},"LCLSLRWW","unverified startup never imports");
                Scenario(new Mock{snapshotError=true},"LCLSLRWLI","snapshot failed");
                Scenario(new Mock(),"LCLALRWLI","login",true,true);
                Scenario(new Mock{failed=true},"LCLAR","login cancelled",false,true);
                Scenario(new Mock(),"L","stale selection",false,false,"b");
                foreach(var json in new[]{"{}", "not json", @"{""accounts"":[{""number"":1,""account_key"":""a""},{""number"":1,""account_key"":""b""}]}",
                    @"{""accounts"":[{""number"":1,""active"":true,""account_key"":""a""}]}"}) {
                    bool rejected=false;
                    try { Roster.Parse(json); } catch (InvalidOperationException) { rejected=true; }
                    Assert(rejected,"reject invalid data");
                }
                CheckStartup();
                CheckLinked();
                var discover=new DiscoveryMock();
                var stale=new DiscoveryMock{saved="one,two"}.List();
                var actual=new DiscoveryMock{current="two"}.List(true);
                Assert(stale.Align(actual) && stale.RegistryConflict && stale.Active.account_key=="demo::two" &&
                    stale.accounts.Count(a=>a.active)==1 && stale.RegistryActiveKey=="demo::one","live session supersedes stale registry");
                Assert(actual.Expand(stale)==2 && stale.Active.NativeName=="工作室" && !stale.Align(actual),
                    "session mismatch corrected before workspace discovery");
                var removeOld=new Removal(stale,stale.accounts[0],false);
                var staleBackend=new Mock{roster=stale};
                bool protectedOld=false;
                try { removeOld.Run(staleBackend,s=>{}); } catch(InvalidOperationException){protectedOld=true;}
                Assert(protectedOld && staleBackend.Calls=="L","do not delete a conflicting registry selection");
                Assert(stale.Align(new DiscoveryMock{foreign=true}.List(true)) && stale.Active==null &&
                    stale.SessionUnknown && stale.accounts.Length==2,"unknown session clears old active marker and pending rows");
                Assert(stale.Align(actual) && stale.Active.account_key=="demo::two" && !stale.SessionUnknown,
                    "fresh session restores verified marker");
                Assert(stale.Align(null) && stale.Active==null && stale.SessionUnknown,"offline status does not assume cached selection");
                var existing=discover.List();
                var activeSession=discover.List(true);
                Assert(activeSession.Expand(existing)==3 && existing.accounts.Length==4 && existing.accounts.Count(x=>x.NeedsLogin)==1,"skip removed, deduplicate, mark SSO");
                Assert(activeSession.Expand(existing)==0 && discover.visits==0,"discovery never changes workspace");
                var workflow=new Workflow(discover);
                workflow.Run(null,"demo::one",s=>{});
                Assert(discover.calls==" closed two three one reopened" && discover.logins==1 && discover.List().accounts.Length==3,"one login auto-syncs accessible spaces and restores");
                workflow.Run(null,"demo::one",s=>{},true);
                Assert(discover.visits==3 && discover.logins==1,"repeat bulk sync skips saved and does not log in");
                var existingLogin=new DiscoveryMock{saved="one,two"};
                new Workflow(existingLogin).Run(null,"demo::one",s=>{},true);
                Assert(existingLogin.calls==" closed three one reopened" && existingLogin.logins==0,"existing login adds only missing spaces");
                var partial=new DiscoveryMock{deny=true};
                new Workflow(partial).Run(null,"demo::one",s=>{},true);
                Assert(partial.calls==" closed three one reopened" && partial.List().accounts.Length==2,"denied space does not block remaining memberships");
                var offline=new DiscoveryMock{failSave=true};
                new Workflow(offline).Run(null,"demo::one",s=>{},true);
                Assert(offline.current=="one" && offline.calls.EndsWith("one reopened"),"failed save restores original before restart");
                var failed=new DiscoveryMock{failRestore=true};
                bool blocked=false;
                try{new Workflow(failed).Run(null,"demo::one",s=>{},true);}catch(RestoreFailure){blocked=true;}
                Assert(blocked && !failed.calls.Contains("reopened"),"block restart when restoration fails");
                var foreign=new DiscoveryMock{foreign=true};
                new Workflow(foreign).Run(null,"demo::one",s=>{},true);
                Assert(foreign.visits==0,"never mix another user's active session");
                var mock=new Mock();
                var spaces=Mock.Sample();
                var first=spaces.accounts[0];var second=spaces.accounts[1];
                first.email="studio@example.com"; second.email="Studio@Example.com";
                first.account_key="user-sample::space-one";second.account_key="user-sample::space-two";
                spaces.active_account_key=first.account_key;
                second.plan=first.plan;
                var labels=new WorkspaceNames(null);
                labels.Apply(spaces);
                Assert(first.Multiple && second.Multiple && first.Title!=second.Title,"same email and plan get distinct stable labels");
                var previous=second.Title;
                Array.Reverse(spaces.accounts);labels.Apply(spaces);
                Assert(second.Title==previous,"workspace label survives reorder");
                Array.Reverse(spaces.accounts);
                labels.Save(second.account_key,"项目组");labels.Apply(spaces);
                Assert(first.Title!=second.Title && second.Title=="项目组","notes belong to one workspace");
                labels.Save(second.account_key,"");
                Assert(LocalBackend.SwitchArguments(second.account_key)=="switch user-sample::space-two --no-restart-daemon --json","switch uses exact key");
                Assert(Desktop.LoginResult(new[]{first.account_key},first,true).Contains("未新增"),"duplicate login reported");
                Assert(Desktop.LoginResult(new[]{first.account_key},second,true).Contains("已添加工作空间"),"same email different workspace is new");
                var response=Mock.Sample();
                response.accounts[0].account_key=second.account_key;response.accounts[0].account_name="研发团队";
                response.accounts[1].account_key=first.account_key;response.accounts[1].account_name="设计团队";
                response.accounts[1].plan="business";
                response.accounts[0].usage=Mock.Usage(81,15);response.accounts[1].usage=Mock.Usage(24,69);
                var reset=(System.Collections.Generic.IDictionary<string,object>)response.accounts[0].usage;
                ((System.Collections.Generic.IDictionary<string,object>)reset["secondary"])["resets_at"]=DateTimeOffset.Now.AddDays(2).ToUnixTimeSeconds();
                first.Quota=new Quota();second.Quota=new Quota();
                Quota.Merge(spaces,response);labels.Apply(spaces);
                Assert(first.Title=="设计团队" && second.Title=="研发团队","workspace names refreshed by key");
                Assert(first.Quota.Short.Remaining==76 && second.Quota.Short.Remaining==19 && first.Quota.Week.Remaining==31 && second.Quota.Week.Remaining==85,"workspace usage isolated");
                Assert(first.Quota.Week.Reset!=second.Quota.Week.Reset,"workspace reset times isolated");
                var switched=new Mock{roster=spaces};
                new Workflow(switched).Run(second,first.account_key,s=>{});
                Assert(spaces.Active==second && switched.Calls=="LCLSLRWLI","same email different workspace switched");
                first.active=true;second.active=false;spaces.active_account_key=first.account_key;
                first.usage=response.accounts[1].usage;second.usage=response.accounts[0].usage;
                var now=DateTimeOffset.Now;
                var decoded=Roster.Parse(@"{""accounts"":[{""number"":1,""account_key"":""sample"",""usage"":{""primary"":{""window_minutes"":300,""used_percent"":26},""secondary"":{""window_minutes"":10080,""used_percent"":82}}}]}");
                var parsed=Quota.Read(decoded.accounts[0].usage,false);
                Assert(parsed.Short.Amount(now)=="74%" && parsed.Week.Amount(now)=="18%","nested quota JSON");
                var quota=Quota.Read(Mock.Usage(26,100),true);
                Assert(quota.Online && quota.Short.Amount(now)=="74%" && quota.Week.Amount(now)=="0%","remaining and exhausted");
                Assert(quota.Short.When(now).Contains("重置") && quota.Week.When(now).Contains(now.AddDays(4).ToString("MM/dd")),"reset dates");
                Assert(quota.Short.Amount(now.AddHours(4))=="—" && quota.Short.When(now.AddHours(4)).Contains("刷新"),"old window hidden");
                Assert(Quota.Read(null,false).Short.Amount(now)=="—","missing is not zero");
                Assert(Quota.Read(Mock.Usage(-1,101),true).HasData==false,"reject out of bounds");
                Assert(Quota.Read(Mock.Usage(0,99.9),true).Week.Amount(now)=="<1%","fractional remainder");
                Assert(!Quota.Read(Mock.Usage(0,0),false).Online,"cache marked offline");
                var malformed=new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(
                    @"{""primary"":{""used_percent"":""NaN"",""resets_at"":9999999999999},""secondary"":null}");
                Assert(!Quota.Read(malformed,true).HasData,"malformed quota isolated");
                RemovalChecks();
                var app=new System.Windows.Application();
                var menuDir=Path.Combine(Path.GetTempPath(),"CodexShift-menu-"+Guid.NewGuid().ToString("N"));
                bool running=false;
                int starts=0;
                Func<MenuEntry> menu=()=>new MenuEntry(menuDir,()=>running,()=>{starts++;running=true;},()=>running=false);
                var window=new Desktop(mock,null,menu()) {ShowInTaskbar=false,ShowActivated=false,WindowStartupLocation=System.Windows.WindowStartupLocation.Manual,Left=32,Top=32};
                Exception failure=null;
                window.ContentRendered+=async (s,e)=>{
                    if(window.Tag!=null) return;
                    window.Tag="testing";
                    try {
                        await WaitForUI(()=>!window.Busy && window.Actions.Length==1 && window.Find<System.Windows.Controls.Button>("Reload").IsEnabled);
                        window.UpdateLayout();
                        Assert(mock.roster.accounts[0].Quota.Short.Amount(now)=="74%" && mock.roster.accounts[1].Quota.Week.Amount(now)=="0%","merge by key in reverse order");
                        Assert(window.Find<System.Windows.Controls.TextBlock>("Identity").Text=="studio@example.com","active identity");
                        var action=window.Actions.Single();
                        Assert(action.IsEnabled && action.ActualWidth>90,"switch button fits");
                        var transform=System.Windows.PresentationSource.FromVisual(window).CompositionTarget.TransformToDevice;
                        Console.WriteLine("Native display DPI "+96*transform.M11);
                        var brand=window.Find<System.Windows.Controls.TextBlock>("BrandName");
                        var header=(System.Windows.Controls.StackPanel)window.Find<System.Windows.Controls.Grid>("TitleBar").Children[0];
                        var terminal=(System.Windows.Controls.Border)header.Children[0];
                        Assert(window.Title=="CodexShift" && brand.Text==window.Title && terminal.Width==28 &&
                            terminal.Background.ToString()=="#FF191C2A" &&
                            ((System.Windows.Controls.Grid)terminal.Child).Children.Count==2,
                            "CodexShift keeps the original terminal mark");
                        var titleBar=window.Find<System.Windows.Controls.Grid>("TitleBar");
                        var brandPanel=titleBar.Children[0] as System.Windows.FrameworkElement;
                        var buttonsPanel=titleBar.Children[1] as System.Windows.FrameworkElement;
                        window.UpdateLayout();
                        Render(window,"preview",2);Render(window,"compact",1);
                        Console.WriteLine("Brand ends at "+brandPanel.TranslatePoint(new System.Windows.Point(brandPanel.ActualWidth,0),titleBar).X+
                            ", controls start at "+buttonsPanel.TranslatePoint(new System.Windows.Point(),titleBar).X);
                        Assert(brandPanel.TranslatePoint(new System.Windows.Point(brandPanel.ActualWidth,0),titleBar).X+8 <=
                            buttonsPanel.TranslatePoint(new System.Windows.Point(),titleBar).X,"CodexShift name and version fit header");
                        await System.Threading.Tasks.Task.Delay(720);
                        CheckSurface(window);window.Left=-12000;
                        var host=new System.Windows.Rect(-2400,20,2400,1400);
                        var logout=new System.Windows.Rect(-2300,920,480,56);
                        var spot=QuickButton.Position(host,logout,2);
                        Assert(host.Contains(spot) && spot.Left==logout.Right+10 && spot.Width==184 && spot.Height==68 &&
                            !spot.IntersectsWith(logout),"quick entry beside logout at 200 percent without overlap");
                        Assert(QuickButton.Position(new System.Windows.Rect(0,0,300,200),new System.Windows.Rect(20,80,240,28),1).IsEmpty &&
                            QuickButton.Position(host,System.Windows.Rect.Empty,1).IsEmpty &&
                            !DesktopExit.IsDesktopWindow(Process.GetCurrentProcess().Id),"menu required, no overlap or unrelated app");
                        await CheckMenu();
                        var face=QuickButton.MakeButton();
                        face.Measure(new System.Windows.Size(92,34));
                        face.Arrange(new System.Windows.Rect(0,0,92,34));face.UpdateLayout();
                        RenderRoot(face,"quick",2);
                        Assert(face.Child.DesiredSize.Width<=90 && face.Child.DesiredSize.Height<=32,"quick label fits");
                        Assert(window.Find<System.Windows.Controls.TextBlock>("Identity").ActualWidth<=368,"identity stays in clear area");
                        double width=window.ActualWidth,height=window.ActualHeight,left=window.Left,top=window.Top;
                        double viewHeight=window.Viewport.ActualHeight,listWidth=window.Rows.ActualWidth;
                        Assert(window.SizeToContent==System.Windows.SizeToContent.Manual &&
                            Math.Abs(width-Math.Min(468,System.Windows.SystemParameters.WorkArea.Width-16))<1 &&
                            Math.Abs(height-Math.Min(720,System.Windows.SystemParameters.WorkArea.Height-16))<1,
                            "compact fixed dimensions fit desktop work area");
                        Action<string> stable=label=>{
                            window.UpdateLayout();
                            Assert(window.ActualHeight==height && window.ActualWidth==width &&
                                window.Left==left && window.Top==top && window.Viewport.ActualHeight==viewHeight &&
                                Math.Abs(window.Rows.ActualWidth-listWidth)<1,label);
                        };
                        Assert(window.Find<System.Windows.Controls.Button>("Reload").Content is System.Windows.Shapes.Path,"vector refresh icon");
                        action.Focus();
                        await System.Threading.Tasks.Task.Delay(25);
                        Assert(mock.Calls=="L","focus alone does not switch");
                        Click(action); Click(action);
                        await WaitForUI(()=>!window.Busy && window.Actions.Length==1 && window.Actions[0]!=action && window.Find<System.Windows.Controls.Button>("Reload").IsEnabled);
                        Assert(mock.Calls=="LLCLSLRWLI" && mock.roster.active_account_key=="b","single click switched once");
                        Assert(window.Find<System.Windows.Controls.TextBlock>("Identity").Text=="personal@example.com","active account refreshed");
                        Assert(mock.roster.Active.Quota.Short.Amount(now)=="57%","quota follows switch");
                        mock.offline=true;
                        mock.roster.accounts[1].usage=Mock.Usage(61,72);
                        Click(window.Find<System.Windows.Controls.Button>("Reload"));
                        await WaitForUI(()=>!window.Busy && window.Find<System.Windows.Controls.Button>("Reload").IsEnabled);
                        Assert(window.Find<System.Windows.Controls.TextBlock>("ActiveStamp").Text.Contains("缓存") && window.Actions[0].IsEnabled,"offline shows cache and keeps actions");
                        Render(window,"offline",1);
                        mock.offline=false;
                        window.Display(new Roster{accounts=new Account[0]});
                        Assert(window.Actions.Length==0,"empty list");
                        Assert(window.Find<System.Windows.Controls.Button>("Add").IsEnabled,"can add");
                        Render(window,"empty",1);
                        stable("empty list keeps fixed window and viewport");
                        var single=Mock.Sample();
                        single.accounts=single.accounts.Take(1).ToArray();
                        window.Display(single);
                        Assert(window.Actions.Length==0,"one active account");
                        var many=Mock.Sample();
                        many.accounts=Enumerable.Range(1,15).Select(i=>new Account{number=i,email="Example "+i,account_key=i.ToString(),plan="plus"}).ToArray();
                        many.accounts[0].active=true;many.active_account_key="1";
                        many.accounts[0].email="a-long-work-address-for-design-reviews@example.com";
                        many.accounts[1].alias="设计团队 · 工作账号";
                        many.accounts[1].email="my-really-long-personal-address-for-work@example.org";
                        many.accounts[2].email="hello@example.org";
                        foreach(var a in many.accounts) a.usage=Mock.Usage(17,53);
                        window.Display(many);window.UpdateLayout();
                        await System.Threading.Tasks.Task.Delay(100);
                        Assert(window.Actions.Length==14,"multi-account display");
                        Assert(window.Viewport.ScrollableHeight>0 && window.Viewport.ScrollableWidth==0,"only vertical scrolling");
                        Assert(window.Actions.All(a=>a.ActualWidth>=100 && a.ActualHeight>=32),"all actions fit");
                        Render(window,"many",1.5);
                        stable("scrollbar does not shift the window or row widths");
                        window.Viewport.ScrollToEnd();window.UpdateLayout();
                        Assert(window.Viewport.VerticalOffset>0 && Math.Abs(window.Viewport.VerticalOffset-window.Viewport.ScrollableHeight)<1,
                            "long list scrolls to final account");
                        var savedOffset=window.Viewport.VerticalOffset;
                        window.Display(many);window.UpdateLayout();
                        Assert(Math.Abs(window.Viewport.VerticalOffset-savedOffset)<1,"same workspace refresh retains scroll position");
                        window.Display(Mock.Sample());window.UpdateLayout();
                        await System.Threading.Tasks.Task.Delay(100);
                        Assert(window.Viewport.VerticalOffset==0 && window.Viewport.ScrollableHeight==0,"refresh restores compact layout");
                        Click(window.Find<System.Windows.Controls.Button>("Reload"));
                        await WaitForUI(()=>!window.Busy && window.Find<System.Windows.Controls.Button>("Reload").IsEnabled);
                        Assert(mock.Calls.EndsWith("LL"),"refresh works");
                        await WaitForUI(()=>window.Find<System.Windows.Controls.Button>("Reload").IsEnabled);
                        window.Display(spaces);window.UpdateLayout();
                        Assert(!first.Quota.HasData && !second.Quota.HasData,"no unverified cache across spaces");
                        Assert(window.Find<System.Windows.Controls.Button>("AddSpace").IsEnabled,"workspace enrollment available");
                        window.ApplyWorkspaceData(spaces,response);
                        window.UpdateLayout();
                        Assert(window.Find<System.Windows.Controls.TextBlock>("Identity").Text=="设计团队" && window.Actions.Length==1,"current workspace and sibling action");
                        Render(window,"workspaces",2);
                        Func<System.Windows.Controls.Border> badge=()=>System.Windows.LogicalTreeHelper.FindLogicalNode(
                            window.Rows,"CurrentWorkspaceBadge") as System.Windows.Controls.Border;
                        var marker=badge();
                        Assert(marker!=null && marker.IsVisible && !marker.Focusable &&
                            System.Windows.Automation.AutomationProperties.GetName(marker).StartsWith("正在使用 设计团队"),
                            "active workspace listed with a non-interactive marker");
                        var activeRow=(System.Windows.Controls.Grid)marker.Parent;
                        Assert(((System.Windows.Controls.StackPanel)activeRow.Parent).Children[0]==activeRow &&
                            !activeRow.Children.OfType<System.Windows.Controls.Button>().Any(),"current workspace first without a switch action");
                        var topUsage=MeterText((System.Windows.Controls.Grid)window.Find<System.Windows.Controls.Border>("CurrentQuota").Child);
                        Assert(topUsage.Contains("76%") && topUsage.Contains("31%") &&
                            MeterText(activeRow.Children.OfType<System.Windows.Controls.Grid>().Single())==topUsage,
                            "active row quota and resets match overview");
                        var changedSession=new Session{userId="user-sample",sessionId="test",isActive=true,selectedWorkspaceAccountId="space-two"};
                        Assert(spaces.Align(changedSession) && spaces.RegistryConflict,"reproduce external workspace switch");
                        window.Display(spaces);window.UpdateLayout();
                        Assert(window.Find<System.Windows.Controls.TextBlock>("Identity").Text=="研发团队" &&
                            MeterText((System.Windows.Controls.Grid)window.Find<System.Windows.Controls.Border>("CurrentQuota").Child).Contains("19%"),
                            "overview quota follows actual workspace even when registry disagrees");
                        Assert(System.Windows.Automation.AutomationProperties.GetName(badge()).StartsWith("正在使用 研发团队") &&
                            window.Actions.Length==1 && System.Windows.Automation.AutomationProperties.GetName(window.Actions[0]).Contains("设计团队"),
                            "marker follows active workspace after change");
                        first.active=true;second.active=false;spaces.active_account_key=first.account_key;
                        window.Display(spaces);
                        Assert(!first.Quota.Online && first.Quota.Week.Remaining==31 && second.Quota.Week.Remaining==85,"per-space offline cache");
                        var demo=new DiscoveryMock{saved="one,two"};
                        var shown=demo.List();
                        var catalog=demo.List(true);
                        catalog.workspaces=catalog.workspaces.Where(w=>w.accountId!="sso").ToArray();
                        catalog.Expand(shown);
                        var values=demo.List();
                        values.accounts[0].usage=Mock.Usage(19,47);
                        values.accounts[1].usage=Mock.Usage(46,32);
                        window.Display(shown);
                        window.ApplyWorkspaceData(shown,values);
                        window.UpdateLayout();
                        await System.Threading.Tasks.Task.Delay(150);
                        Assert(window.Actions.Length==2 && !shown.accounts.Last().Quota.HasData,"pending workspace shown without borrowed quota");
                        Render(window,"discovery",2);
                        var alpha=new Account{number=4,email="design@example.com",account_key="design::one",plan="business",account_name="品牌设计"};
                        var beta=new Account{number=5,email="Design@example.com",account_key="design::two",plan="plus",account_name="个人空间"};
                        var solo=new Account{number=6,email="solo@example.com",account_key="solo::one",plan="plus",usage=Mock.Usage(28,41)};
                        var combined=new Roster{active_account_key=shown.active_account_key,
                            accounts=new[]{alpha,shown.accounts[1],solo,shown.Active,beta,shown.accounts[2]}};
                        var noSwitch=mock.Calls;
                        window.Display(combined);
                        window.ApplyWorkspaceData(combined,values);
                        window.UpdateLayout();
                        Assert(window.Rows.Children.Count==3 && window.GroupHeaders.Length==2 && window.Actions.Length==3,
                            "interleaved workspaces grouped with active first, single account flat");
                        Assert(window.GroupHeaders.All(h=>h.ActualWidth>400 && h.ActualHeight>=48) &&
                            System.Windows.Automation.AutomationProperties.GetName(window.GroupHeaders[0]).Contains("3 个空间"),"wide account header includes active and pending");
                        Render(window,"groups",2);
                        var toggle=window.Find<System.Windows.Controls.Button>("MenuButton");
                        Assert(running && starts==1 && (string)toggle.Content=="菜单入口已开","menu enabled on first open");
                        Func<MenuEntry,Desktop> openMenuTest=entry=>{
                            var w=new Desktop(new Mock(),null,entry){ShowActivated=false,ShowInTaskbar=false,Left=-12000,Top=20,
                                WindowStartupLocation=System.Windows.WindowStartupLocation.Manual};
                            w.Show();return w;
                        };
                        var secondPicker=openMenuTest(menu());
                        await WaitForUI(()=>secondPicker.IsLoaded && !secondPicker.Busy);
                        Assert(starts==1,"menu does not launch a second helper");
                        secondPicker.Close();
                        Click(toggle);
                        Assert(!running && !menu().Enabled && (string)toggle.Content=="开启菜单入口","menu opt-out saved");
                        var disabledPicker=openMenuTest(menu());
                        await WaitForUI(()=>disabledPicker.IsLoaded && !disabledPicker.Busy);
                        Assert(!running && starts==1,"menu stays off after reopening");
                        disabledPicker.Close();
                        Click(toggle);
                        Assert(running && starts==2 && menu().Enabled,"menu re-enable clears opt-out");
                        running=false;
                        var failedPicker=openMenuTest(new MenuEntry(menuDir,()=>false,()=>{throw new InvalidOperationException();},()=>{}));
                        await WaitForUI(()=>failedPicker.IsLoaded && !failedPicker.Busy);
                        var retry=failedPicker.Find<System.Windows.Controls.Button>("MenuButton");
                        Assert(retry.IsEnabled && (string)retry.Content=="开启菜单入口","menu startup failure allows retry");
                        failedPicker.Close();
                        var reopened=openMenuTest(menu());
                        await WaitForUI(()=>reopened.IsLoaded && !reopened.Busy);
                        Assert(running && starts==3,"menu restarts after helper exit");
                        reopened.Close();
                        Directory.Delete(menuDir);
                        stable("async discovery keeps window size and position");
                        var openHeight=window.Rows.ActualHeight;
                        Click(window.GroupHeaders[0]);window.UpdateLayout();
                        Assert(!badge().IsVisible && window.Find<System.Windows.Controls.Border>("CurrentQuota").IsVisible,
                            "collapse hides active row while keeping overview");
                        Assert(window.Actions.Length==1 && window.Rows.ActualHeight<openHeight-100,"collapse reduces list content only");
                        stable("collapse keeps fixed window and viewport");
                        Render(window,"collapsed",2);
                        Click(window.GroupHeaders[1]);window.UpdateLayout();
                        Assert(window.Actions.Length==3 && window.Actions.Any(b=>System.Windows.Automation.AutomationProperties.GetName(b).Contains("品牌设计")),
                            "second login expands independently");
                        Array.Reverse(combined.accounts);
                        window.Display(combined);
                        window.ApplyWorkspaceData(combined,values);
                        window.UpdateLayout();
                        Assert(window.Actions.Length==3 && window.Actions.Any(b=>System.Windows.Automation.AutomationProperties.GetName(b).Contains("品牌设计")) &&
                            !window.Actions.Any(b=>System.Windows.Automation.AutomationProperties.GetName(b).Contains("工作室")),
                            "expanded state survives reload and reordering");
                        Click(window.GroupHeaders[0]);window.UpdateLayout();
                        Assert(badge().IsVisible && System.Windows.Automation.AutomationProperties.GetName(badge()).Contains("研发团队"),
                            "opening restores the active row after reorder");
                        Assert(window.Actions.Length==5 && !shown.accounts[2].Quota.HasData && shown.accounts[1].Quota.Short.Remaining==54 &&
                            mock.Calls==noSwitch && window.Viewport.ScrollableWidth==0,"toggle preserves quotas and never touches login");
                        window.Viewport.ScrollToEnd();window.UpdateLayout();
                        Assert(window.Viewport.VerticalOffset>0,"expanded groups scroll vertically");
                        stable("expanded groups keep fixed window and viewport");
                        window.Display(shown);window.UpdateLayout();
                        mock.roster=demo.List();
                        var remove=window.Find<System.Windows.Controls.Button>("RemoveActive");
                        Assert(remove.IsEnabled && remove.IsVisible,"active removal available");
                        var savedCalls=mock.Calls;
                        Exception popupError=null;
                        Action<bool> respond=accept=>{
                            window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,new Action(()=>{
                                var popup=window.OwnedWindows.Cast<System.Windows.Window>().Single();
                                try {
                                    var root=(System.Windows.Controls.Border)popup.Content;
                                    var body=(System.Windows.Controls.StackPanel)root.Child;
                                    var check=body.Children.OfType<System.Windows.Controls.CheckBox>().Single();
                                    var buttons=body.Children.OfType<System.Windows.Controls.StackPanel>().Single().Children.OfType<System.Windows.Controls.Button>().ToArray();
                                    Assert(check.IsChecked==false && buttons[0].IsDefault && buttons[0].IsCancel && !buttons[1].IsDefault,"safe dialog defaults");
                                    if(!accept) {
                                        check.IsChecked=true;popup.UpdateLayout();
                                        Assert(buttons[1].Content.ToString()=="删除 2 个空间","confirm shows selected scope");
                                        RenderRoot(root,"remove",2);
                                    }
                                    Click(buttons[accept?1:0]);
                                } catch(Exception err){popupError=err;popup.Close();}
                            }));
                        };
                        respond(false);Click(remove);
                        if(popupError!=null) throw popupError;
                        Assert(mock.Calls==savedCalls && !window.Busy,"cancel dialog leaves all records untouched");
                        respond(true);await window.RequestRemoval(shown.accounts[1]);
                        if(popupError!=null) throw popupError;
                        await WaitForUI(()=>!window.Busy && window.Find<System.Windows.Controls.Button>("Reload").IsEnabled);
                        Assert(mock.Calls.EndsWith("LDLL") && window.Actions.Length==0 && mock.roster.Active.account_key=="demo::one","confirmed delete reloads list and keeps active");
                        var beforeShow=mock.Calls;
                        window.WindowState=System.Windows.WindowState.Minimized;
                        Program.Present(window);
                        Assert(window.WindowState==System.Windows.WindowState.Normal && !window.Topmost && mock.Calls==beforeShow,
                            "repeat launch restores picker without changing accounts");
                        await window.RefreshOnReturn();
                        await WaitForUI(()=>!window.Busy && window.Find<System.Windows.Controls.Button>("Reload").IsEnabled);
                        Assert(mock.Calls==beforeShow+"L","reopening refreshes without switching, login, or restart");
                        await CheckFastSwitch();
                        foreach(var mode in new[]{"immediate","late","timeout","unchanged","other","linked","registry","veryLate"})
                            await CheckWorkspaceReply(mode);
                        await CheckRestartNotice(new Mock{launchProbeError=true},"launch probe");
                        await CheckRestartNotice(new Mock{windowProbeError=true},"window probe");
                        await CheckRestartNotice(new Mock{neverConfirmed=true},"unconfirmed desktop");
                        await CheckRestartNotice(new Mock{noLaunch=true},"launch timeout");
                        await CheckRestartNotice(new Mock{windowProbeError=true,later=true},"different login");
                        await CheckRestartNotice(new Mock{neverConfirmed=true,later=true},"unconfirmed with wrong login");
                        await CheckRestartNotice(new Mock{loginReadError=true},"login read recovered");
                        await CheckRestartNotice(new Mock{snapshotError=true},"snapshot failure");
                        await CheckInterruptedRefresh(false);
                        await CheckInterruptedRefresh(true);
                        await CheckStableRefresh();
                        await CheckColdStart();
                    } catch(Exception ex) { failure=ex; }
                    finally {app.Shutdown();}
                };
                app.Run(window);
                if (failure!=null) throw new Exception("UI check failed",failure);
                if (window.Tag==null) throw new Exception("UI did not render");
                return 0;
            } catch (Exception e) { Console.WriteLine(e); return 1; }
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool PrintWindow(IntPtr handle, IntPtr destination,uint flags);
        static async System.Threading.Tasks.Task CheckInterruptedRefresh(bool discovery) {
            var demo=new DiscoveryMock{saved="one,two",native=true,hideSso=true};
            var mock=new Mock();
            var picker=new Desktop(discovery?(IBackend)demo:mock){ShowActivated=false,ShowInTaskbar=false,Left=-12000,Top=20,
                WindowStartupLocation=System.Windows.WindowStartupLocation.Manual};
            var reload=picker.Find<System.Windows.Controls.Button>("Reload");
            using(var gate=new ManualResetEventSlim(false)) {
                try {
                    picker.Show();
                    await WaitForUI(()=>!picker.Busy && reload.IsEnabled && picker.Actions.Length>0);
                    var button=discovery ? picker.Actions.Single(b=>
                        System.Windows.Automation.AutomationProperties.GetName(b).StartsWith("切换到 工作室")) : picker.Actions.Single();
                    if(discovery) demo.holdDiscovery=gate; else mock.slowList=true;
                    var update=picker.RefreshOnReturn();
                    await WaitForUI(()=>discovery?demo.waiting:mock.readingList);
                    Click(button);
                    await WaitForUI(()=>!picker.Busy && reload.IsEnabled);
                    await update;
                    if(discovery)
                        Assert(demo.discoveryStopped && demo.current=="two" && demo.calls==" closed reopened",
                            "switch cancels stalled discovery without a second restart");
                    if(discovery) Assert(picker.Find<System.Windows.Controls.TextBlock>("Message").Foreground.ToString()=="#FF08755A",
                        "rediscovering linked spaces preserves the successful switch notice");
                    else
                        Assert(!mock.readingList && mock.roster.active_account_key=="b" && mock.Calls=="LLLCLSLRWLI",
                            "switch during foreground list refresh rechecks account before writing");
                } finally {gate.Set();picker.Close();}
            }
        }
        static async System.Threading.Tasks.Task CheckWorkspaceReply(string mode) {
            bool linked=mode=="linked";
            var demo=new DiscoveryMock{native=true,saved="one,two",current=linked?"one":"three",lostReply=mode,hideSso=true};
            var picker=new Desktop(demo){ShowActivated=false,ShowInTaskbar=false,Left=-12000,Top=20,
                WindowStartupLocation=System.Windows.WindowStartupLocation.Manual};
            var reload=picker.Find<System.Windows.Controls.Button>("Reload");
            var message=picker.Find<System.Windows.Controls.TextBlock>("Message");
            try {
                picker.Show();
                await WaitForUI(()=>!picker.Busy && reload.IsEnabled && picker.Actions.Length>0);
                var button=picker.Actions.Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)
                    .StartsWith(linked?"切换到 个人空间":"切换到 研发团队"));
                Click(button);
                await WaitForUI(()=>!picker.Busy && reload.IsEnabled);
                bool success=mode!="unchanged" && mode!="other" && mode!="registry";
                if(mode=="veryLate") Assert(message.Foreground.ToString()=="#FF626B7A" &&
                    message.Text.Contains("已切换") && demo.current=="one","workspace reply confirmed on final reload");
                else if(success) Assert(message.Foreground.ToString()=="#FF08755A" && message.Text.Contains("切换完成") &&
                    demo.current==(linked?"three":"one"),"workspace reply "+mode+" verified: "+message.Text);
                else Assert(message.Foreground.ToString()=="#FFB1392D" && !message.Text.Contains("切换完成"),
                    "workspace reply "+mode+" never reports success");
                Assert(demo.visits==1 && demo.calls==(linked?" closed three reopened":" closed one reopened") &&
                    demo.snapshots==(success && !linked && mode!="veryLate"?1:0),"workspace reply "+mode+" only one switch and verified saves");
            } finally {picker.Close();}
        }
        static async System.Threading.Tasks.Task CheckRestartNotice(Mock mock,string test) {
            var picker=new Desktop(mock){ShowActivated=false,ShowInTaskbar=false,Left=-12000,Top=20,
                WindowStartupLocation=System.Windows.WindowStartupLocation.Manual};
            var reload=picker.Find<System.Windows.Controls.Button>("Reload");
            var message=picker.Find<System.Windows.Controls.TextBlock>("Message");
            try {
                picker.Show();
                await WaitForUI(()=>!picker.Busy && reload.IsEnabled && picker.Actions.Length==1);
                Click(picker.Actions.Single());
                await WaitForUI(()=>!picker.Busy && reload.IsEnabled);
                var color=message.Foreground.ToString();
                if(mock.later || mock.snapshotError)
                    Assert(color=="#FFB1392D" && !message.Text.Contains("切换完成"),test+" still shows error");
                else if(mock.loginReadError)
                    Assert(color=="#FF626B7A" && message.Text.Contains("已切换") && mock.Calls.EndsWith("WLL"),
                        test+" checks the refreshed login and discloses missing snapshot");
                else if(mock.neverConfirmed || mock.noLaunch)
                    Assert(color=="#FF626B7A" && message.Text.Contains("已切换") &&
                        message.Text.Contains("手动打开") && !message.Text.Contains("已重启") && !mock.Calls.Contains("I"),
                        test+" reports login separately from startup");
                else
                    Assert(color=="#FF08755A" && message.Text.Contains("切换完成") && mock.roster.active_account_key=="b" &&
                        mock.Calls.EndsWith("LI"),test+" recovers verified target without red error: "+message.Text);
                if(mock.later) Assert(mock.Calls.Contains("RWWL") && mock.roster.active_account_key=="a",
                    test+" checks mismatch after restart");
                Assert(mock.Calls.Count(x=>x=='S')==1 && mock.Calls.Count(x=>x=='R')==1,
                    test+" never repeats switch or relaunch");
            } finally {picker.Close();}
        }
        static async System.Threading.Tasks.Task CheckFastSwitch() {
            var mock=new Mock{slowQuota=true};
            var picker=new Desktop(mock){ShowActivated=false,ShowInTaskbar=false,Left=-12000,Top=20,
                WindowStartupLocation=System.Windows.WindowStartupLocation.Manual};
            var reload=picker.Find<System.Windows.Controls.Button>("Reload");
            try {
                picker.Show();
                await WaitForUI(()=>!picker.Busy && picker.Actions.Length==1 && mock.readingQuota);
                var timer=Stopwatch.StartNew();
                var button=picker.Actions.Single();
                Click(button); Click(button);
                await WaitForUI(()=>!picker.Busy && reload.IsEnabled);
                Assert(mock.quotaStopped && !mock.switchedDuringRead && mock.Calls=="LLCLSLRWLI",
                    "cancel quota before write and perform exactly one verified switch");
                Assert(mock.roster.active_account_key=="b" && mock.roster.Active.Quota.Short.Remaining==57 &&
                    picker.Find<System.Windows.Controls.TextBlock>("Message").Text.Contains("用时"),
                    "new login receives fresh quota and switch duration");
                Assert(timer.ElapsedMilliseconds<3000,"mock switch during 15 s quota stall: "+timer.ElapsedMilliseconds+" ms");
            } finally { picker.Close(); }
        }
        static async System.Threading.Tasks.Task CheckStableRefresh() {
            var demo=new DiscoveryMock{native=true,saved="one,two"};
            var picker=new Desktop(demo){ShowActivated=false,ShowInTaskbar=false,Left=-12000,Top=20,
                WindowStartupLocation=System.Windows.WindowStartupLocation.Manual};
            var reload=picker.Find<System.Windows.Controls.Button>("Reload");
            using(var gate=new ManualResetEventSlim(false)) {
                try {
                    picker.Show();
                    await WaitForUI(()=>!picker.Busy && reload.IsEnabled && picker.GroupHeaders.Length==1);
                    picker.UpdateLayout();
                    var header=picker.GroupHeaders.Single();
                    var personal=picker.Actions.Single(b=>System.Windows.Automation.AutomationProperties.GetName(b).StartsWith("切换到 个人空间"));
                    var y=personal.TranslatePoint(new System.Windows.Point(),picker.Root).Y;
                    demo.holdDiscovery=gate;
                    Click(reload);
                    await WaitForUI(()=>demo.waiting);
                    picker.UpdateLayout();
                    Assert(!reload.IsEnabled && picker.GroupHeaders.Single()==header && personal.IsVisible &&
                        personal.TranslatePoint(new System.Windows.Point(),picker.Root).Y==y,
                        "slow refresh preserves personal row, count and position");
                    gate.Set();
                    await WaitForUI(()=>reload.IsEnabled);
                    Assert(picker.Actions.Contains(personal) && picker.GroupHeaders.Single()==header,
                        "successful refresh updates controls in place");
                    demo.failDiscovery=true;
                    await picker.RefreshOnReturn();
                    Assert(picker.Actions.Contains(personal) && personal.IsVisible && demo.visits==0,
                        "timeout keeps personal space without any switch");
                    Assert(picker.Find<System.Windows.Controls.TextBlock>("Message").Foreground.ToString()=="#FF626B7A",
                        "a membership timeout with verified active space is not a red account error");
                    demo.failDiscovery=false;
                    Click(header);
                    await picker.RefreshOnReturn();
                    Assert(!personal.IsVisible && picker.GroupHeaders.Single()==header,"refresh preserves collapsed group");
                    Click(header);
                    demo.revoked=true;
                    await picker.RefreshOnReturn();
                    Assert(!picker.Actions.Contains(personal) && picker.Actions.Any(b=>
                        System.Windows.Automation.AutomationProperties.GetName(b).StartsWith("单独登录 个人空间")),
                        "confirmed permission change replaces stale action");
                } finally {gate.Set();picker.Close();}
            }
        }
        static async System.Threading.Tasks.Task CheckColdStart() {
            var dir=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
            var demo=new DiscoveryMock{native=true,hideSso=true,saved="one,two"};
            var prefs=new WorkspaceNames(dir);
            var live=demo.List();
            var session=demo.List(true);
            session.Expand(live,prefs);
            prefs.RememberLinked(live,session);
            var personal=live.accounts.Single(a=>a.Linked);
            var profile=new DiscoveryMock{current="three",native=true};
            prefs.SaveUsage(personal.account_key,profile.ReadUsage(profile.List(false)));
            var online=demo.List();
            online.accounts[0].usage=Mock.Usage(100,47);
            online.accounts[1].usage=Mock.Usage(36,22);
            var second=(System.Collections.Generic.IDictionary<string,object>)online.accounts[1].usage;
            var later=DateTimeOffset.Now.AddHours(4).ToUnixTimeSeconds();
            var weekly=DateTimeOffset.Now.AddDays(5).ToUnixTimeSeconds();
            ((System.Collections.Generic.IDictionary<string,object>)second["primary"])["resets_at"]=later;
            ((System.Collections.Generic.IDictionary<string,object>)second["secondary"])["resets_at"]=weekly;
            Array.Reverse(online.accounts);
            prefs.Apply(live);
            foreach(var row in live.accounts) row.Quota=new Quota();
            Quota.Merge(live,online,prefs);
            var partial=demo.List();
            partial.accounts[0].usage=Mock.Usage(89,19);
            ((System.Collections.Generic.IDictionary<string,object>)partial.accounts[0].usage).Remove("secondary");
            partial.accounts[1].usage=Mock.Usage(21,15);
            ((System.Collections.Generic.IDictionary<string,object>)partial.accounts[1].usage)["source"]="local";
            Quota.Merge(live,partial,prefs);
            using(var gate=new ManualResetEventSlim(false)) {
                demo.holdDiscovery=gate;
                var picker=new Desktop(demo,new WorkspaceNames(dir)){ShowActivated=false,ShowInTaskbar=false,Left=-12000,Top=20,
                    WindowStartupLocation=System.Windows.WindowStartupLocation.Manual};
                try {
                    var local=demo.List();
                    var preview=prefs.Preview(local);
                    Assert(local.accounts.Length==2 && preview.accounts.Length==3 && preview.Active.account_key==local.active_account_key,
                        "preview leaves registry and current selection intact");
                    var other=demo.List();
                    foreach(var row in other.accounts) row.email="different@example.com";
                    Assert(prefs.Preview(other).accounts.Length==2,"startup hints isolated by login");
                    prefs.Skip(personal.account_key,true);
                    Assert(prefs.Preview(local).accounts.Length==2,"startup ignores removed space");
                    prefs.Skip(personal.account_key,false);
                    picker.Show();
                    await WaitForUI(()=>demo.waiting);
                    picker.UpdateLayout();
                    var header=picker.GroupHeaders.Single();
                    var button=picker.Actions.Single(a=>System.Windows.Automation.AutomationProperties.GetName(a).StartsWith("切换到 个人空间，Free"));
                    Assert(button.IsVisible && System.Windows.Automation.AutomationProperties.GetName(header).Contains("3 个空间") &&
                        !picker.Find<System.Windows.Controls.Button>("Reload").IsEnabled,
                        "cold start shows three spaces and cached personal plan while network is blocked");
                    var marker=(System.Windows.Controls.Border)System.Windows.LogicalTreeHelper.FindLogicalNode(picker.Rows,"CurrentWorkspaceBadge");
                    var active=(System.Windows.Controls.Grid)marker.Parent;
                    var otherRow=(System.Windows.Controls.Grid)picker.Actions.Single(a=>a!=button).Parent;
                    string hero=MeterText((System.Windows.Controls.Grid)picker.Find<System.Windows.Controls.Border>("CurrentQuota").Child);
                    string first=MeterText(active.Children.OfType<System.Windows.Controls.Grid>().Single());
                    string sibling=MeterText(otherRow.Children.OfType<System.Windows.Controls.Grid>().Single());
                    Assert(first==hero && first.Contains("0%") && first.Contains("53%") &&
                        !hero.Contains("正在查询") && picker.Find<System.Windows.Controls.TextBlock>("ActiveStamp").Text.Contains("缓存"),
                        "cold start Business hero and current row retain zero and weekly cache");
                    Assert(sibling.Contains("64%") && sibling.Contains("78%") && !sibling.Contains("正在查询") &&
                        sibling.Contains(DateTimeOffset.FromUnixTimeSeconds(later).LocalDateTime.ToString("HH:mm")) &&
                        sibling.Contains(DateTimeOffset.FromUnixTimeSeconds(weekly).LocalDateTime.ToString("MM/dd")) &&
                        first.Split(new[]{"重置"},StringSplitOptions.None).Length==3,
                        "cold start second Business keeps distinct amounts and both reset times after incomplete refresh");
                    gate.Set();
                    await WaitForUI(()=>picker.Find<System.Windows.Controls.Button>("Reload").IsEnabled);
                    Assert(picker.Actions.Contains(button) && picker.GroupHeaders.Single()==header && demo.visits==0,
                        "startup refresh reuses the same personal row without switching");
                    Assert(MeterText((System.Windows.Controls.Grid)picker.Find<System.Windows.Controls.Border>("CurrentQuota").Child).Contains("79%") &&
                        prefs.LoadUsage("demo::one").CachedQuota().Short.Remaining==79,"online data replaces saved Business quota");
                    demo.revoked=true;
                    await picker.RefreshOnReturn();
                    Assert(prefs.Preview(local).accounts.Length==2 && !picker.Actions.Contains(button),
                        "confirmed loss of access clears startup hint");
                } finally {
                    gate.Set();picker.Close();
                    foreach(var row in live.accounts) prefs.Forget(row.account_key);
                    var file=Path.Combine(dir,WorkspaceNames.Digest(personal.GroupKey)+".linked.json");
                    if(File.Exists(file)) File.Delete(file);
                    if(Directory.Exists(dir)) Directory.Delete(dir);
                }
            }
        }
        static void CheckSurface(Desktop window) {
            var hwnd=new System.Windows.Interop.WindowInteropHelper(window).Handle;
            var scale=System.Windows.PresentationSource.FromVisual(window).CompositionTarget.TransformToDevice.M11;
            using(var bitmap=new Bitmap((int)Math.Round(window.ActualWidth*scale),(int)Math.Round(window.ActualHeight*scale))) {
                using(var g=Graphics.FromImage(bitmap)) {
                    var hdc=g.GetHdc();
                    bool ok;
                    try{ok=PrintWindow(hwnd,hdc,3);}finally{g.ReleaseHdc(hdc);}
                    if(!ok){Console.WriteLine("PrintWindow unavailable");return;}
                }
                bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"native.png"),System.Drawing.Imaging.ImageFormat.Png);
                if(bitmap.GetPixel(20,20).R<200){Console.WriteLine("Native capture unavailable");return;}
                foreach(var button in new[]{window.Find<System.Windows.Controls.Button>("Reload"),window.Find<System.Windows.Controls.Button>("Add"),window.Actions[0]}) {
                    var pos=button.TranslatePoint(new System.Windows.Point(0,0),window.Root);
                    var x=(int)Math.Round(pos.X*scale);var y=(int)Math.Round(pos.Y*scale);
                    int dx=(int)Math.Round(button.ActualWidth*scale)-1,dy=(int)Math.Round(button.ActualHeight*scale)-1;
                    Assert(bitmap.GetPixel(x,y).R>210 && bitmap.GetPixel(x+dx,y).R>210 && bitmap.GetPixel(x,y+dy).R>210 && bitmap.GetPixel(x+dx,y+dy).R>210,"clear native corners "+button.Name);
                }
            }
        }
        static async System.Threading.Tasks.Task CheckMenu() {
            var surface=new System.Windows.Controls.Grid{Width=392,Height=142,Background=System.Windows.Media.Brushes.WhiteSmoke};
            var stack=new System.Windows.Controls.StackPanel();
            foreach(var name in new[]{"设置","帮助","退出登录"}) {
                var item=new System.Windows.Controls.Button{Content=name,Height=34,FontSize=13,
                    Background=System.Windows.Media.Brushes.White,BorderThickness=new System.Windows.Thickness(0),
                    Padding=new System.Windows.Thickness(14,0,0,0),HorizontalContentAlignment=System.Windows.HorizontalAlignment.Left};
                stack.Children.Add(item);
            }
            var panel=new System.Windows.Controls.GroupBox{Width=240,Padding=new System.Windows.Thickness(0),
                HorizontalAlignment=System.Windows.HorizontalAlignment.Left,Margin=new System.Windows.Thickness(10,0,0,0),
                VerticalAlignment=System.Windows.VerticalAlignment.Center,Content=stack,Background=System.Windows.Media.Brushes.White};
            surface.Children.Add(panel);
            var sample=new System.Windows.Window{ShowActivated=false,ShowInTaskbar=false,WindowStyle=System.Windows.WindowStyle.None,
                ResizeMode=System.Windows.ResizeMode.NoResize,Title="测试菜单",SizeToContent=System.Windows.SizeToContent.WidthAndHeight,Content=surface};
            try {
                sample.Show();sample.UpdateLayout();
                var handle=new System.Windows.Interop.WindowInteropHelper(sample).Handle;
                var scale=System.Windows.PresentationSource.FromVisual(sample).CompositionTarget.TransformToDevice.M11;
                var rect=await System.Threading.Tasks.Task.Run(()=>MenuAnchor.Locate(handle,scale));
                Assert(!rect.IsEmpty,"visible test menu identified");
                var origin=surface.PointToScreen(new System.Windows.Point(0,0));
                var target=QuickButton.Position(new System.Windows.Rect(origin.X,origin.Y,surface.ActualWidth*scale,surface.ActualHeight*scale),rect,scale);
                Assert(!target.IsEmpty && target.Left>rect.Right,"menu anchor aligns on right");
                var entry=QuickButton.MakeButton();
                entry.HorizontalAlignment=System.Windows.HorizontalAlignment.Left;
                entry.VerticalAlignment=System.Windows.VerticalAlignment.Top;
                entry.Margin=new System.Windows.Thickness((target.Left-origin.X)/scale,(target.Top-origin.Y)/scale,0,0);
                surface.Children.Add(entry);sample.UpdateLayout();RenderRoot(surface,"menu",2);
                panel.Visibility=System.Windows.Visibility.Collapsed;sample.UpdateLayout();
                Assert((await System.Threading.Tasks.Task.Run(()=>MenuAnchor.Locate(handle,scale))).IsEmpty,"no anchor when mock menu closes");
            } finally {sample.Close();}
        }
        static string MeterText(System.Windows.Controls.Grid meter) {
            return String.Join("|",meter.Children.OfType<System.Windows.Controls.StackPanel>()
                .SelectMany(p=>p.Children.OfType<System.Windows.Controls.DockPanel>())
                .SelectMany(p=>p.Children.OfType<System.Windows.Controls.TextBlock>()).Select(t=>t.Text));
        }
        static void Click(System.Windows.Controls.Button button) {
            button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        }
        static void Render(Desktop window,string name,double scale) {
            window.UpdateLayout();
            RenderRoot(window.Root,name,scale);
        }
        static void RenderRoot(System.Windows.FrameworkElement root,string name,double scale) {
            var image=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Round(root.ActualWidth*scale),
                (int)Math.Round(root.ActualHeight*scale),96*scale,96*scale,System.Windows.Media.PixelFormats.Pbgra32);
            image.Render(root);
            var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
            using(var file=File.Create(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name+".png"))) png.Save(file);
        }
    }
}
