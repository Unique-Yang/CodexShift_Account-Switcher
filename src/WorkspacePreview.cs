using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace Switcher {
    internal sealed partial class WorkspaceNames {
        // A display hint, never a login record. The filename binds it to both user ID
        // and email. Store no user identity, credentials or last-active flag in the file.
        sealed class Hint {
            public string id {get;set;}
            public string title {get;set;}
        }
        string HintPath(string group) {return Path.Combine(directory,Digest(group)+".linked.json");}

        internal void RememberLinked(Roster data,Session login) {
            var current=data.Active;
            if(directory==null || current==null || !login.Owns(current) || login.ActiveKey!=current.account_key ||
                !login.Spaces.Any(w=>w.accountId==login.selectedWorkspaceAccountId)) return;
            var hints=login.Spaces.Where(w=>w.Accessible && data.accounts.Any(a=>a.Linked &&
                a.GroupKey==current.GroupKey && a.account_key==login.Key(w.accountId)))
                .Select(w=>new Hint{id=w.accountId,title=w.Title}).ToArray();
            var path=HintPath(current.GroupKey);
            try {
                if(hints.Length==0) {
                    if(File.Exists(path)) File.Delete(path);
                    return;
                }
                string value=new JavaScriptSerializer().Serialize(hints);
                if(File.Exists(path) && new FileInfo(path).Length<=65536 && File.ReadAllText(path,Encoding.UTF8)==value) return;
                WriteCache(path,value);
            } catch(IOException) {} catch(UnauthorizedAccessException) {}
        }

        // Leave the registry snapshot untouched so live discovery can revoke, remove
        // or reclassify a cached row even when the total number of rows stays the same.
        internal Roster Preview(Roster local) {
            if(directory==null) return local;
            var extra=new List<Account>();
            var seen=new HashSet<string>(local.accounts.Select(a=>a.account_key),StringComparer.Ordinal);
            var current=local.Active;
            foreach(var group in local.accounts.Where(a=>a.Stored && a.GroupKey.StartsWith("login:",StringComparison.Ordinal))
                .GroupBy(a=>a.GroupKey)) {
                var owner=group.First();
                string path=HintPath(group.Key);
                Hint[] hints;
                try {
                    if(!File.Exists(path) || new FileInfo(path).Length>65536) continue;
                    hints=new JavaScriptSerializer().Deserialize<Hint[]>(File.ReadAllText(path,Encoding.UTF8));
                } catch(Exception) {continue;}
                if(hints==null) continue;
                string prefix=owner.account_key.Substring(0,owner.account_key.IndexOf("::",StringComparison.Ordinal)+2);
                foreach(var hint in hints) {
                    if(hint==null || String.IsNullOrWhiteSpace(hint.id) || hint.id.Length>128 ||
                        hint.id.Contains("::") || hint.id.Any(Char.IsControl) || String.IsNullOrWhiteSpace(hint.title) ||
                        hint.title.Length>256 || hint.title.Any(Char.IsControl)) continue;
                    string key=prefix+hint.id;
                    if(!seen.Add(key) || Skipped(key)) continue;
                    var row=new Account{account_key=key,email=owner.email,NativeName=hint.title,Linked=true,
                        QuotaOnly=current==null || current.GroupKey!=group.Key};
                    if(row.QuotaOnly && !QuotaProfile.Exists(row)) continue;
                    extra.Add(row);
                }
            }
            if(extra.Count==0) return local;
            return new Roster{accounts=local.accounts.Select(a=>a.DisplayCopy()).Concat(extra).ToArray(),
                active_account_key=local.active_account_key,RegistryActiveKey=local.RegistryActiveKey,
                SessionUnknown=local.SessionUnknown,SessionVerified=local.SessionVerified};
        }
    }
}
