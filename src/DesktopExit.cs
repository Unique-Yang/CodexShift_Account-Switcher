using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Switcher {
    // A process alone can be an Electron helper. Wait for the same main window
    // and an unchanged login file before the workflow rechecks the active workspace.
    internal sealed class StartupMonitor {
        IntPtr window;
        long stamp,since;
        internal bool Ready(IntPtr handle,long modified,long elapsed) {
            if(handle==IntPtr.Zero || modified==0 || window!=handle || stamp!=modified) {
                window=handle;
                stamp=modified;
                since=elapsed;
                return false;
            }
            return elapsed-since>=800;
        }
    }

    internal static class DesktopExit {
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
        static extern int GetPackageFamilyName(IntPtr process, ref uint length, StringBuilder family);

        internal static bool Matches(string family, string path, int session, int currentSession) {
            return session == currentSession &&
                String.Equals(family, LocalBackend.Family, StringComparison.OrdinalIgnoreCase) &&
                (path.EndsWith(@"\app\ChatGPT.exe", StringComparison.OrdinalIgnoreCase) ||
                 path.EndsWith(@"\app\Codex.exe", StringComparison.OrdinalIgnoreCase));
        }

        internal static bool IsDesktopWindow(int pid) {
            try {
                using(var p=Process.GetProcessById(pid)) {
                    if(!p.ProcessName.Equals("ChatGPT",StringComparison.OrdinalIgnoreCase) &&
                       !p.ProcessName.Equals("Codex",StringComparison.OrdinalIgnoreCase)) return false;
                    uint length=256;
                    var family=new StringBuilder((int)length);
                    if(GetPackageFamilyName(p.Handle,ref length,family)!=0) return false;
                    using(var self=Process.GetCurrentProcess())
                        return Matches(family.ToString(),p.MainModule.FileName,p.SessionId,self.SessionId);
                }
            } catch(ArgumentException) {return false;}
              catch(Win32Exception) {return false;}
              catch(InvalidOperationException) {return false;}
        }

        // Retain the initially validated process handles until shutdown completes.
        // Never resolve a PID again for termination, or target a newly opened instance.
        internal static Process[] Capture() {return Capture(false);}

        // Startup requires positive evidence of one verified instance. A different
        // helper being inaccessible must not invalidate another verified process.
        // Shutdown and pre-write checks always use strict enumeration.
        static Process[] Capture(bool observingStartup) {
            int session;
            using (var self=Process.GetCurrentProcess()) session=self.SessionId;
            var found=new List<Process>();
            try {
                foreach (var name in new[]{"ChatGPT","Codex"}) {
                    foreach(var p in Process.GetProcessesByName(name)) {
                        bool keep=false;
                        try {
                            if (p.SessionId!=session || p.HasExited) continue;
                            uint length=256;
                            var family=new StringBuilder((int)length);
                            int result=GetPackageFamilyName(p.Handle,ref length,family);
                            if (result==15700) continue; // APPMODEL_ERROR_NO_PACKAGE
                            if (result!=0) throw new Win32Exception(result);
                            var module=p.MainModule;
                            if(module==null || String.IsNullOrEmpty(module.FileName))
                                throw new InvalidOperationException("正在读取桌面应用信息。");
                            if (!Matches(family.ToString(),module.FileName,p.SessionId,session)) continue;
                            found.Add(p); keep=true;
                        } catch (Exception ex) {
                            if (!(ex is InvalidOperationException || ex is Win32Exception)) throw;
                            if (observingStartup) continue;
                            if (!p.WaitForExit(250))
                                throw new InvalidOperationException("无法核验桌面应用的身份或权限，已停止切换。");
                        } finally { if (!keep) p.Dispose(); }
                    }
                }
                return found.ToArray();
            } catch {
                foreach (var p in found) p.Dispose();
                throw;
            }
        }

        static bool AnyRunning(Func<Process[]> capture) {
            var current=capture();
            try { return current.Any(p=>!p.WaitForExit(0)); }
            finally { foreach(var p in current) p.Dispose(); }
        }
        internal static bool IsOpen() { return AnyRunning(Capture); }
        internal static bool Started() { return AnyRunning(()=>Capture(true)); }

        // Electron helpers can exit between the liveness check and any Process API.
        // Suppress a race only if the original handle signals exit. A live process
        // with a failed window query must never be treated as a background process.
        internal static bool TryWhileRunning(Process p, Action<Process> operation) {
            if(p.WaitForExit(0)) return false;
            try { operation(p); return true; }
            catch(InvalidOperationException) { if(!p.WaitForExit(250)) throw; }
            catch(Win32Exception) { if(!p.WaitForExit(250)) throw; }
            return false;
        }
        static IntPtr WindowHandle(Process process) {
            IntPtr handle=IntPtr.Zero;
            if(!TryWhileRunning(process,p=>{
                p.Refresh();
                handle=p.MainWindowHandle;
            })) return IntPtr.Zero;
            return handle!=IntPtr.Zero && !process.WaitForExit(0) ? handle : IntPtr.Zero;
        }
        internal static IntPtr MainWindow() {
            var processes=Capture(true);
            try {
                foreach(var p in processes) {
                    try {
                        var handle=WindowHandle(p);
                        if(handle!=IntPtr.Zero) return handle;
                    } catch(InvalidOperationException) {continue;}
                      catch(Win32Exception) {continue;}
                }
                return IntPtr.Zero;
            } finally { foreach(var p in processes) p.Dispose(); }
        }

        static bool Visible(Process p) {
            return WindowHandle(p)!=IntPtr.Zero;
        }
        static void StopBackground(Process p) {
            if (Visible(p)) throw new InvalidOperationException("桌面窗口仍在前台，已停止切换。请先处理窗口内的提示。");
            try { TryWhileRunning(p,child=>child.Kill()); }
            catch (Win32Exception) { throw new InvalidOperationException("系统未允许关闭桌面后台进程，账号未更改。"); }
        }

        internal static bool ShutDown(Func<Process[]> capture, Action<string> report) {
            var initial=capture();
            try {
                if (initial.Length==0) return false;
                var windows=initial.Where(Visible).ToArray();
                var timer=Stopwatch.StartNew();
                foreach (var p in windows) TryWhileRunning(p,child=>child.CloseMainWindow());
                // A normal close can exit, hide to tray, or reveal another window.
                while (initial.Any(p=>!p.WaitForExit(0))) {
                    if (initial.Any(Visible)) {
                        if (timer.ElapsedMilliseconds>6000)
                            throw new InvalidOperationException("桌面窗口未关闭，账号未更改。请检查是否有未处理的提示。");
                    } else if (timer.ElapsedMilliseconds >= (windows.Length==0 ? 250 : 1600)) {
                        report("正在自动退出托盘中的 Codex…");
                        foreach (var p in windows) StopBackground(p);
                        if (windows.Length!=0) {
                            var drain=Stopwatch.StartNew();
                            while(drain.ElapsedMilliseconds<350 && initial.Any(p=>!p.WaitForExit(0))) Thread.Sleep(35);
                        }
                        foreach (var p in initial.Except(windows)) StopBackground(p);
                        break;
                    }
                    Thread.Sleep(100);
                }
                timer.Restart();
                while (AnyRunning(capture)) {
                    if (timer.ElapsedMilliseconds>5000)
                        throw new InvalidOperationException("桌面应用有新的进程或退出超时，未切换账号。请稍后重试。");
                    Thread.Sleep(150);
                }
                return true;
            } finally { foreach (var p in initial) p.Dispose(); }
        }
    }
}
