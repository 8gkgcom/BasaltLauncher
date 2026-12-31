using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualBasic.FileIO;

internal static class OldBundles
{
    static readonly Regex BundleName = new(
        @"\A(?:engine|ada|ampere|support|cuda|preview|webview)-[0-9a-f]{24}(?:-[0-9a-f]{12})?\z",
        RegexOptions.CultureInvariant);

    static HashSet<string> ActiveKeys()
    {
        var keys=typeof(BasaltBundle).Assembly.GetManifestResourceNames()
            .Where(n=>n.EndsWith(".tar.br",StringComparison.Ordinal) || n.EndsWith(".tar.xz",StringComparison.Ordinal))
            .Select(BasaltBundle.CacheKey).ToList();
        var cuda=keys.Single(n=>n.StartsWith("cuda-",StringComparison.Ordinal));
        var current=new HashSet<string>(keys,StringComparer.OrdinalIgnoreCase);
        foreach(var key in keys.Where(k=>k.StartsWith("engine-") || k.StartsWith("ada-") || k.StartsWith("ampere-")))
            current.Add(key+"-"+cuda[^12..]);
        return current;
    }

    // Inspect only completed folders owned by the launcher. Never follow junctions
    // or remove an installation that received extra files after extraction.
    static bool CanRetire(DirectoryInfo dir,HashSet<string> keep,string external)
    {
        if(!BundleName.IsMatch(dir.Name) || keep.Contains(dir.Name) ||
           dir.Parent?.FullName!=BasaltBundle.Cache || dir.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
           string.Equals(dir.FullName,external,StringComparison.OrdinalIgnoreCase) ||
           external.StartsWith(dir.FullName+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) return false;
        var mark=new FileInfo(Path.Combine(dir.FullName,".ready"));
        if(!mark.Exists || mark.Length>80 || mark.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
           File.ReadAllText(mark.FullName).Trim()!=dir.Name) return false;
        var cutoff=mark.LastWriteTimeUtc.AddSeconds(3);
        var pending=new Stack<DirectoryInfo>();
        pending.Push(dir);
        while(pending.Count!=0){
            foreach(var item in pending.Pop().EnumerateFileSystemInfos()){
                if(item.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
                if(item is DirectoryInfo sub){ pending.Push(sub);continue; }
                string ext=item.Extension.ToLowerInvariant();
                if(ext is ".basalt" or ".gguf" or ".safetensors" or ".log" or ".db" or ".sqlite" or ".jsonl" ||
                   item.Name.StartsWith("launcher-settings",StringComparison.OrdinalIgnoreCase) ||
                   (ext!=".pyc" && item.LastWriteTimeUtc>cutoff))return false;
            }
        }
        return true;
    }

    static void RequireIdle()
    {
        using var self=Process.GetCurrentProcess();
        foreach(string name in new[] {self.ProcessName,"BasaltLauncher","basalt","basalt-peer","basalt-vision","python","msedgewebview2"}.Distinct()){
            foreach(var proc in Process.GetProcessesByName(name)){
                using(proc) {
                    if(proc.Id==self.Id) continue;
                    if(name=="python" || name=="msedgewebview2"){
                        try {
                            if(proc.MainModule?.FileName?.StartsWith(BasaltBundle.Cache+Path.DirectorySeparatorChar,
                               StringComparison.OrdinalIgnoreCase)!=true) continue;
                        } catch(InvalidOperationException){ continue; }
                        catch(System.ComponentModel.Win32Exception){ continue; }
                    }
                    throw new InvalidOperationException("请先退出其他 Basalt 启动器并停止推理。");
                }
            }
        }
    }

    internal static List<string> Scan(string external)
    {
        var root=new DirectoryInfo(BasaltBundle.Cache);
        if(!root.Exists || root.Attributes.HasFlag(FileAttributes.ReparsePoint)) return new List<string>();
        RequireIdle();
        var keep=ActiveKeys();
        return root.EnumerateDirectories().Where(dir=>CanRetire(dir,keep,external)).Select(d=>d.Name).ToList();
    }

    internal static int Recycle(IEnumerable<string> keys,string external)
    {
        RequireIdle();
        var keep=ActiveKeys();
        int count=0;
        foreach(string name in keys){
            if(!BundleName.IsMatch(name)) continue;
            using var mutex=new Mutex(false,@"Local\BasaltLauncher-"+name);
            try { if(!mutex.WaitOne(0)) continue; } catch(AbandonedMutexException) {}
            try {
                var dir=new DirectoryInfo(Path.Combine(BasaltBundle.Cache,name));
                if(!dir.Exists || dir.Parent.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                    !CanRetire(dir,keep,external))continue;
                FileSystem.DeleteDirectory(dir.FullName,UIOption.OnlyErrorDialogs,RecycleOption.SendToRecycleBin,
                                            UICancelOption.ThrowException);
                if(!Directory.Exists(dir.FullName))count++;
            } finally {mutex.ReleaseMutex();}
        }
        return count;
    }
}

internal sealed partial class Launcher
{
    bool cleaningBundles;
    async Task CleanOldBundles()
    {
        if(cleaningBundles)return;
        if(server!=null || preparing){
            MessageBox.Show(this,"请先停止模型，再清理旧版缓存。","清理旧版缓存");
            return;
        }
        cleaningBundles=true;
        try {
            string external=ModelHost.FullPath(values["runtime_path"]()).TrimEnd(Path.DirectorySeparatorChar);
            var names=await Task.Run(()=>OldBundles.Scan(external));
            if(IsDisposed || Disposing || server!=null || preparing)return;
            if(names.Count==0){
                MessageBox.Show(this,"没有可清理的旧版运行库。","清理旧版缓存");
                return;
            }
            if(MessageBox.Show(this,$"将 {names.Count} 个旧版运行库目录移至回收站？\r\n保留当前版本、模型、配置和日志。",
               "清理旧版缓存",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)
               !=DialogResult.Yes)return;
            // Shell recycle operations use an STA thread.
            if(server!=null || preparing || external!=ModelHost.FullPath(values["runtime_path"]()).TrimEnd(Path.DirectorySeparatorChar))return;
            int count=OldBundles.Recycle(names,external);
            MessageBox.Show(this,$"已移至回收站 {count} 个旧版目录。","清理旧版缓存");
        } catch(OperationCanceledException) {
        } catch(Exception ex) {
            if(!IsDisposed)MessageBox.Show(this,ex.Message,"清理旧版缓存");
        } finally { cleaningBundles=false; }
    }
}
