using System;
using System.Threading;
using System.Collections.Generic;
using System.Linq;

namespace Switcher {
    internal interface IDiscovery {
        ISessionClient OpenSession(CancellationToken cancel=default(CancellationToken));
    }

    internal sealed class RestoreFailure : InvalidOperationException {
        public RestoreFailure():base("无法确认已恢复原空间。已暂停重启，请核对列表后再打开 Codex。"){}
    }

    internal sealed class WorkspaceSync {
        readonly IBackend backend;
        readonly IDiscovery discovery;
        public WorkspaceSync(IBackend backend,IDiscovery discovery) {this.backend=backend;this.discovery=discovery;}
        // On failure, only restore if the active workspace is one that this operation selected.
        void Restore(Session initial,HashSet<string> attempted) {
            var original=initial.ActiveKey;
            try {
                backend.EnsureClosed();
                using(var client=discovery.OpenSession()) {
                    var current=client.List(false);
                    if(current.ActiveKey!=original) {
                        if(current.userId!=initial.userId || !attempted.Contains(current.ActiveKey)) throw new RestoreFailure();
                        current=client.Select(current,initial.selectedWorkspaceAccountId);
                    }
                    current.Check(original);
                }
                if(backend.List().active_account_key!=original) throw new RestoreFailure();
            } catch (RestoreFailure) {throw;}
            catch {
                try {
                    backend.EnsureClosed();
                    var key=backend.List().active_account_key;
                    if(key!=original) {
                        if(!attempted.Contains(key)) throw new RestoreFailure();
                        backend.Switch(original);
                    }
                    if(backend.List().active_account_key!=original) throw new RestoreFailure();
                    using(var check=discovery.OpenSession()) check.List(false).Check(original);
                } catch {throw new RestoreFailure();}
            }
        }
        public string Run(Roster saved,Action<string> report,WorkspaceNames preferences=null,bool newLogin=false) {
            var original=saved.active_account_key;
            if(saved.Active==null) throw new InvalidOperationException("请先登录一个 ChatGPT 账号。");
            report("正在识别当前账号的全部工作空间…");
            Session initial=null;
            var attempted=new HashSet<string>(StringComparer.Ordinal);
            var registered=new HashSet<string>(saved.accounts.Where(a=>a.Stored).Select(a=>a.account_key),StringComparer.Ordinal);
            int added=0,restricted=0,total=0,failed=0,updated=0;
            try {
                using(var client=discovery.OpenSession()) {
                    initial=client.List(true);
                    initial.Check(original);
                    var spaces=initial.Spaces.ToArray();
                    if(!spaces.Any(w=>w.accountId==initial.selectedWorkspaceAccountId))
                        return "未取得完整的空间清单，请稍后刷新。";
                    if(preferences!=null) {
                        if(newLogin) {
                            foreach(var w in spaces) preferences.Skip(initial.Key(w.accountId),false);
                        } else {
                            spaces=spaces.Where(w=>registered.Contains(initial.Key(w.accountId)) ||
                                !preferences.Skipped(initial.Key(w.accountId))).ToArray();
                        }
                    }
                    total=spaces.Length;
                    var missing=spaces.Where(w=>w.accountId!=initial.selectedWorkspaceAccountId && !registered.Contains(initial.Key(w.accountId))).ToArray();
                    restricted=missing.Count(w=>w.NeedsSignIn);
                    var available=missing.Where(w=>!w.NeedsSignIn).ToArray();
                    if(available.Length>0 && spaces.First(w=>w.accountId==initial.selectedWorkspaceAccountId).NeedsSignIn)
                        return "原空间需要额外授权，未自动切换。";
                    var current=initial;
                    for(int i=0;i<available.Length;i++) {
                        var next=available[i];
                        string key=initial.Key(next.accountId);
                        report("正在同步工作空间 "+(i+1)+" / "+available.Length+"，请勿关闭窗口…");
                        backend.EnsureClosed();
                        if(backend.List().active_account_key!=current.ActiveKey) throw new RestoreFailure();
                        attempted.Add(key);
                        try {
                            current=client.Select(current,next.accountId);
                            current.Check(key);
                        } catch(InvalidOperationException) {
                            // A workspace may require SSO even when older CLIs omit canAccessWithSession.
                            var check=client.List(false);
                            if(check.ActiveKey!=current.ActiveKey) throw;
                            failed++;current=check;continue;
                        }
                        backend.EnsureClosed();
                        if(next.Accessible && initial.Owns(saved.Active) && preferences!=null) {
                            if(backend.List().active_account_key!=key) throw new InvalidOperationException("无法核实当前空间。");
                            try {
                                preferences.SaveUsage(key,client.ReadUsage(current));
                                updated++;
                            } catch(Exception) {failed++;}
                            continue;
                        }
                        backend.Snapshot();
                        var snapshot=backend.List();
                        if(snapshot.active_account_key!=key || !snapshot.accounts.Any(a=>a.account_key==key))
                            throw new InvalidOperationException("工作空间与本机记录不一致。");
                        registered.Add(key);added++;
                    }
                }
            } catch(RestoreFailure) {throw;}
            catch {
                return "同步未完成，本次新增 "+added+" 个空间。可稍后点「同步全部」重试。";
            } finally {
                if(initial!=null && attempted.Count>0) {
                    report("正在核对并恢复原工作空间…");
                    Restore(initial,attempted);
                }
            }
            string result="识别到 "+total+" 个空间";
            if(added>0) result+="，新增 "+added+" 个";
            if(updated>0) result+="，已更新 "+updated+" 个空间的额度";
            if(restricted>0) result+="，"+restricted+" 个需单独授权";
            if(failed>0) result+="，"+failed+" 个未完成";
            return result+"。";
        }
    }
}
