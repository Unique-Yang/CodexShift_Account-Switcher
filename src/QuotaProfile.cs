using System;
using System.Threading;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace Switcher {
    // Each quota-only login belongs to a separate Codex home. Only the official CLI
    // reads or writes authentication material. Never inherit the desktop home.
    internal static class QuotaProfile {
        static readonly string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodexAccountSwitcher","QuotaProfiles");
        static string Home(Account row) {
            if(row==null || !row.Linked || row.Pending || String.IsNullOrWhiteSpace(row.email))
                throw new InvalidOperationException("此空间不支持独立额度授权。");
            return Path.Combine(root,WorkspaceNames.Digest(row.account_key));
        }
        internal static void Isolate(ProcessStartInfo info,string home) {
            if(!String.Equals(Path.GetDirectoryName(Path.GetFullPath(home)),root,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("独立授权路径无效。");
            foreach(var path in new[]{Path.GetDirectoryName(root),root,home})
                if(!Directory.Exists(path) || (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                    throw new InvalidOperationException("独立授权目录不可用。");
            foreach(var name in new[]{"auth.json","config.toml"}) {
                var file=Path.Combine(home,name);
                if(File.Exists(file) && (File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)
                    throw new InvalidOperationException("独立授权文件不可用。");
            }
            info.WorkingDirectory=home;
            info.EnvironmentVariables["CODEX_HOME"]=home;
            foreach(var name in new[]{"CODEX_API_KEY","OPENAI_API_KEY","CODEX_ACCESS_TOKEN","CODEX_AUTH_JSON","CODEX_SQLITE_HOME"})
                info.EnvironmentVariables.Remove(name);
        }
        internal static bool Exists(Account row) {
            return row.Linked && File.Exists(Path.Combine(Home(row),"auth.json"));
        }
        internal static UsageSample VerifiedRead(ISessionClient client,Account row) {
            var login=client.List(false);
            login.Check(row.account_key);
            if(!login.Owns(row)) throw new InvalidOperationException("授权邮箱与工作空间不匹配。");
            return client.ReadUsage(login);
        }
        internal static UsageSample Read(Account row) {
            if(!Exists(row)) throw new InvalidOperationException("请先授权自动刷新。");
            using(var client=new CodexSessions(Home(row))) return VerifiedRead(client,row);
        }
        // A profile can only supplement an existing local login, never select one.
        internal sealed class Reading {
            internal Account Row;
            internal UsageSample Sample;
        }
        internal static Reading[] ReadAll(Account[] saved,WorkspaceNames names,CancellationToken cancel=default(CancellationToken)) {
            if(cancel.IsCancellationRequested || !Directory.Exists(root)) return new Reading[0];
            var homes=Directory.GetDirectories(root).Where(p=>System.Text.RegularExpressions.Regex.IsMatch(
                Path.GetFileName(p),@"\A[0-9A-F]{64}\z") && File.Exists(Path.Combine(p,"auth.json"))).ToArray();
            var results=new System.Collections.Concurrent.ConcurrentBag<Reading>();
            System.Threading.Tasks.Parallel.ForEach(homes,new System.Threading.Tasks.ParallelOptions{MaxDegreeOfParallelism=3},home=>{
                try {
                    if(cancel.IsCancellationRequested) return;
                    using(var client=new CodexSessions(home,cancel)) {
                        var session=client.List(false);
                        session.Check(session.ActiveKey);
                        var owner=saved.FirstOrDefault(a=>a.Stored && session.Owns(a));
                        if(owner==null || saved.Any(a=>a.Stored && a.account_key==session.ActiveKey) || names.Skipped(session.ActiveKey)) return;
                        var space=session.Spaces.FirstOrDefault(w=>w.accountId==session.selectedWorkspaceAccountId);
                        var row=new Account{Linked=true,QuotaOnly=true,email=owner.email,account_key=session.ActiveKey,
                            NativeName=space==null?null:space.Title};
                        if(!String.Equals(Home(row),home,StringComparison.OrdinalIgnoreCase)) return;
                        var sample=VerifiedRead(client,row);
                        if(cancel.IsCancellationRequested) return;
                        results.Add(new Reading{Row=row,Sample=sample});
                        try {names.SaveUsage(row.account_key,sample);} catch(Exception) { /* Online sample remains usable. */ }
                    }
                } catch(Exception) { /* One failed login must not cancel other independent reads. */ }
            });
            return results.OrderBy(r=>r.Row.account_key,StringComparer.Ordinal).ToArray();
        }
        internal static void Merge(Roster data,Reading[] readings) {
            var rows=data.accounts.ToList();
            foreach(var item in readings) {
                var row=rows.FirstOrDefault(a=>a.account_key==item.Row.account_key);
                if(row==null) {
                    if(!rows.Any(a=>a.Stored && a.GroupKey==item.Row.GroupKey)) continue;
                    rows.Add(item.Row);
                    row=item.Row;
                }
                if(!row.Linked || row.GroupKey!=item.Row.GroupKey) continue;
                row.Quota=item.Sample.Apply(row,true);
            }
            data.accounts=rows.ToArray();
        }
        static void Run(Account row,string args) {
            var home=Home(row);
            Directory.CreateDirectory(home);
            var info=new ProcessStartInfo(CodexSessions.Locate(),args+" -c cli_auth_credentials_store=file") {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true
            };
            Isolate(info,home);
            using(var process=Process.Start(info)) {
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                if(!process.WaitForExit(300000)) {
                    try {process.Kill();} catch(InvalidOperationException) {}
                    throw new InvalidOperationException("授权超时，请重新点击「授权刷新」。");
                }
                if(process.ExitCode!=0) throw new InvalidOperationException("独立授权未完成，请核对邮箱和所选空间后重试。");
            }
        }
        internal static UsageSample Authorize(Account row) {
            string id;
            using(var client=new CodexSessions()) {
                var login=client.List(true);
                var target=login.Spaces.SingleOrDefault(w=>login.Key(w.accountId)==row.account_key && w.Accessible);
                Guid workspace;
                if(!login.Owns(row) || target==null || !Guid.TryParseExact(target.accountId,"D",out workspace))
                    throw new InvalidOperationException("未能核实空间，请先刷新列表。");
                id=workspace.ToString("D");
            }
            Run(row,"login -c forced_chatgpt_workspace_id="+id);
            return Read(row);
        }
        internal static void Disconnect(Account row) {
            if(Exists(row)) Run(row,"logout");
        }
    }
}
