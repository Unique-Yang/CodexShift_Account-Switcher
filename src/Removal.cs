using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Switcher {
    internal interface IRemoval {
        void Remove(string[] keys);
    }

    // Capture what the user saw, without retaining any session or usage data.
    internal sealed class Removal {
        readonly string active;
        readonly Dictionary<string,string> saved;
        readonly string[] keys;
        public bool IncludesCurrent {get{return keys.Contains(active);}}
        public bool Last {get{return keys.Length==saved.Count;}}
        public int Count {get{return keys.Length;}}
        public bool Verified {get;private set;}
        public IEnumerable<string> Keys {get{return keys.ToArray();}}
        internal static Account[] Group(Roster roster,Account selected) {
            return roster.accounts.Where(a=>a.Stored && a.GroupKey==selected.GroupKey).ToArray();
        }
        internal static string Arguments(string[] ids) {
            if(ids==null || ids.Length==0 || ids.Distinct().Count()!=ids.Length ||
                ids.Any(k=>String.IsNullOrEmpty(k) || !Regex.IsMatch(k,@"\A[A-Za-z0-9_][A-Za-z0-9_.@+-]*::[A-Za-z0-9_][A-Za-z0-9_.@+-]*\z")))
                throw new InvalidOperationException("无法核实账号标识，已取消删除。");
            return "remove "+String.Join(" ",ids)+" --json";
        }
        public Removal(Roster roster,Account selected,bool whole) {
            if(selected==null || !selected.Stored || !roster.accounts.Contains(selected))
                throw new InvalidOperationException("请刷新列表，选择已保存的工作空间。");
            saved=roster.accounts.Where(a=>a.Stored).ToDictionary(a=>a.account_key,a=>a.email);
            active=roster.active_account_key;
            keys=whole ? Group(roster,selected).Select(a=>a.account_key).ToArray() : new[]{selected.account_key};
            Arguments(keys);
        }
        void Verify(Roster fresh,bool after) {
            if(!after && (fresh.SessionUnknown || (fresh.RegistryConflict &&
                (IncludesCurrent || keys.Contains(fresh.RegistryActiveKey)))))
                throw new InvalidOperationException("本机记录和当前登录未同步。为避免误删，请重新登录此账号后再删除。");
            var expected=after?saved.Keys.Except(keys):saved.Keys.AsEnumerable();
            if(!new HashSet<string>(expected).SetEquals(fresh.accounts.Where(a=>a.Stored).Select(a=>a.account_key)) ||
                fresh.accounts.Any(a=>a.Stored && saved[a.account_key]!=a.email) ||
                (after && IncludesCurrent ? (!Last && fresh.Active==null) : fresh.active_account_key!=active))
                throw new InvalidOperationException(after?"删除结果与预期不符，请核对最新列表。":"账号列表已变化，已取消删除。请重新选择。");
        }
        public void Run(IBackend backend,Action<string> report) {
            var writer=backend as IRemoval;
            if(writer==null) throw new InvalidOperationException("本机组件不支持删除账号。");
            Verify(backend.List(),false);
            bool reopen=false;
            try {
                if(IncludesCurrent) {
                    report("正在退出 Codex…");
                    reopen=backend.CloseApp(report);
                    Verify(backend.List(),false);
                    backend.EnsureClosed();
                }
                report("正在删除本机登录记录…");
                writer.Remove(keys.ToArray());
                Verify(backend.List(),true);
                Verified=true;
            } finally {
                if(reopen) {
                    report("正在重新打开 Codex…");
                    backend.Reopen();
                }
            }
        }
    }
}
