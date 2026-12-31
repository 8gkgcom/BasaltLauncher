using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using JavaScriptSerializer = PortableJson;

internal sealed class GpuMode
{
    public string Name, Id, Devices, Engine, PeerLabel, PeerRole;
    public bool AdaMuse, Ampere, TuringPeer, Split;
    public long MainMiB, TotalMiB;
    public bool IsDual { get { return Devices != null && Devices.Count(ch => ch == ',') == 1; } }
    public bool HasPeer => PeerLabel!=null;
    public int MuseMargin => TuringPeer && PeerLabel?.Contains("50HX")==true ? 256 : 512;
    public override string ToString() { return Name; }
}

// Keep one NVML session for the launcher's lifetime. Starting nvidia-smi repeatedly
// during Windows peer decode has coincided with stalled verification windows.
internal static class NvidiaMonitor
{
    [StructLayout(LayoutKind.Sequential)]
    struct ComputeProcess {
        public uint Pid;
        public ulong UsedBytes;
        public uint GpuInstance, ComputeInstance;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct DeviceMemory { public ulong Total, Free, Used; }
    const string Lib="nvml.dll";
    const DllImportSearchPath SystemDll=DllImportSearchPath.System32;
    [DefaultDllImportSearchPaths(SystemDll),DllImport(Lib)] static extern int nvmlInit_v2();
    [DefaultDllImportSearchPaths(SystemDll),DllImport(Lib)] static extern int nvmlShutdown();
    [DefaultDllImportSearchPaths(SystemDll),DllImport(Lib)] static extern int nvmlDeviceGetCount_v2(out uint count);
    [DefaultDllImportSearchPaths(SystemDll),DllImport(Lib)] static extern int nvmlDeviceGetHandleByIndex_v2(uint index,out IntPtr device);
    [DefaultDllImportSearchPaths(SystemDll),DllImport(Lib,ExactSpelling=true)] static extern int nvmlDeviceGetName(IntPtr device,StringBuilder name,uint length);
    [DefaultDllImportSearchPaths(SystemDll),DllImport(Lib,ExactSpelling=true)] static extern int nvmlDeviceGetUUID(IntPtr device,StringBuilder uuid,uint length);
    [DefaultDllImportSearchPaths(SystemDll),DllImport(Lib)] static extern int nvmlDeviceGetCudaComputeCapability(IntPtr device,out int major,out int minor);
    [DefaultDllImportSearchPaths(SystemDll),DllImport(Lib)] static extern int nvmlDeviceGetMemoryInfo(IntPtr device,out DeviceMemory memory);
    [DefaultDllImportSearchPaths(SystemDll),DllImport(Lib)] static extern int nvmlDeviceGetComputeRunningProcesses_v3(IntPtr device,ref uint count,[Out] ComputeProcess[] rows);

    static readonly Lazy<bool> session=new Lazy<bool>(()=>{
        Check(nvmlInit_v2());
        AppDomain.CurrentDomain.ProcessExit+=(s,e)=>nvmlShutdown();
        return true;
    });
    static void Check(int result)
    {
        if(result!=0)throw new IOException("NVIDIA 驱动读取失败，NVML 错误码 "+result);
    }
    static IntPtr[] Devices()
    {
        if(!session.Value)throw new IOException("NVIDIA 驱动未初始化");
        uint count;
        Check(nvmlDeviceGetCount_v2(out count));
        var devices=new IntPtr[count];
        for(uint i=0;i<count;i++) Check(nvmlDeviceGetHandleByIndex_v2(i,out devices[i]));
        return devices;
    }
    static string Name(IntPtr device)
    {
        var name=new StringBuilder(256);
        Check(nvmlDeviceGetName(device,name,(uint)name.Capacity));
        return name.ToString();
    }
    internal static string Inventory()
    {
        var inventory=new StringBuilder();
        var devices=Devices();
        for(int i=0;i<devices.Length;i++){
            var uuid=new StringBuilder(128);
            int major,minor;
            Check(nvmlDeviceGetUUID(devices[i],uuid,(uint)uuid.Capacity));
            Check(nvmlDeviceGetCudaComputeCapability(devices[i],out major,out minor));
            DeviceMemory memory;
            ulong mib=nvmlDeviceGetMemoryInfo(devices[i],out memory)==0 ? memory.Total >> 20 : 0;
            inventory.AppendLine(i+","+Name(devices[i])+","+major+"."+minor+","+uuid+","+mib);
        }
        return inventory.ToString();
    }
    internal static List<string[]> Processes()
    {
        var result=new List<string[]>();
        var devices=Devices();
        for(int i=0;i<devices.Length;i++) {
            string card="#"+i+"   "+Name(devices[i]);
            var entries=new ComputeProcess[64];
            uint count=(uint)entries.Length;
            int status=nvmlDeviceGetComputeRunningProcesses_v3(devices[i],ref count,entries);
            if(status==7 && count<=65536) { // The process list grew beyond the initial buffer.
                count+=16;
                entries=new ComputeProcess[count];
                status=nvmlDeviceGetComputeRunningProcesses_v3(devices[i],ref count,entries);
            }
            Check(status);
            for(int j=0;j<count;j++){
                int pid=(int)entries[j].Pid;
                string name;
                try { using(var proc=Process.GetProcessById(pid))name=proc.ProcessName+".exe"; }
                catch(ArgumentException){continue;}
                catch(InvalidOperationException){continue;}
                catch(System.ComponentModel.Win32Exception){name="权限不足，无法读取名称";}
                result.Add(new[]{card,pid.ToString(),name});
            }
        }
        return result;
    }
}

// The ceiling passed to Basalt is only an accounting limit. The native server reads
// current physical and commit headroom again at admission and under memory pressure.
internal static class ConversationMemory
{
    // The native engine applies the larger of the system and conversation floors.
    // "auto" leaves the engine's original command line unchanged.
    internal static int SystemReserve(string raw)
    {
        if(raw=="auto") return 2048;
        int mib;
        if(!int.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out mib))
            throw new ArgumentException("系统内存预留应为非负整数。");
        return mib;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Status {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern bool GlobalMemoryStatusEx(ref Status value);

    internal static bool Read(out long totalMiB, out long availableMiB, out long commitMiB)
    {
        var status=new Status { Length=(uint)Marshal.SizeOf(typeof(Status)) };
        bool ok=GlobalMemoryStatusEx(ref status);
        totalMiB=(long)(status.TotalPhys >> 20);
        availableMiB=(long)(status.AvailPhys >> 20);
        commitMiB=(long)(status.AvailPageFile >> 20);
        return ok && totalMiB>0;
    }

    internal static int Limit(string mode,int floorMiB)
    {
        if(mode=="auto") {
            long total,free,commit;
            if(!Read(out total,out free,out commit))
                throw new InvalidOperationException("无法读取系统内存总量，请选择自定义暂存容量。");
            // Do not freeze the amount free at launcher startup. Other tasks can
            // release RAM while this same service is still running.
            return (int)Math.Max(1L,Math.Min(int.MaxValue,total-floorMiB));
        }
        int limit;
        if(!int.TryParse(mode, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit<1)
            throw new ArgumentException("请检查多对话缓存容量。");
        return limit;
    }
}

internal static partial class ModelHost
{
    internal static bool ValidShare(string share)
    {
        var parts=(share ?? "").Split(',');
        return parts.Length==2 && parts.All(p=>int.TryParse(p,NumberStyles.None,Invariant,out int n) && n>0);
    }
    internal const string DefaultExpertPinPercent = "45";
    internal static readonly string[] ExpertPinPercents = Enumerable.Range(1,20)
        .Select(i => (i*5).ToString(CultureInfo.InvariantCulture)).ToArray();

    internal const string DefaultApiModel = "basalt";
    internal const string DefaultApiKey = "basalt";
    internal const string DefaultEffort = "xhigh";
    internal static readonly string[] HotShares = { "auto", "1,1", "2,1", "3,1", "1,2" };
    internal static readonly string[] SplitShares = { "auto", "1,1", "6,5", "3,2", "2,1", "3,1", "2,3", "1,2" };
    internal static readonly string[] DualWorkers = { "auto", "1", "2", "3", "4", "6", "8" };
    internal static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    static readonly string PortableSettings = Path.Combine(Root, "launcher-settings.json");
    static string SettingsPath = PortableSettings;
    internal static bool KeepOriginal {get;private set;}
    internal static string SettingsNotice {get;private set;}
    internal static void ProtectOriginalSettings() { KeepOriginal=true; }
    static string UserSettings()
    {
        string data=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(string.IsNullOrWhiteSpace(data)) return null;
        return Path.Combine(data,"BasaltLauncher","Profiles",BasaltStartup.InstallId,"launcher-settings.json");
    }
    internal static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    internal static Dictionary<string,string> ReadSettings()
    {
        var values = new Dictionary<string,string>();
        string local=UserSettings();
        if(File.Exists(local) && (!File.Exists(PortableSettings) ||
           File.GetLastWriteTimeUtc(local)>=File.GetLastWriteTimeUtc(PortableSettings))) {
            SettingsPath=local;
            SettingsNotice="正在使用当前用户的设置文件 "+local;
        }
        if (File.Exists(SettingsPath)) {
            values = new JavaScriptSerializer {MaxJsonLength=16*1024*1024}.Deserialize<Dictionary<string,string>>(
                File.ReadAllText(SettingsPath, Encoding.UTF8));
            if(values==null) throw new InvalidDataException("设置文件内容为空。");
            foreach(string key in new[]{"runtime_path","model_path"}) {
                string raw,full;
                if(values.TryGetValue(key,out raw) && !TryFullPath(raw,out full)) {
                    ProtectOriginalSettings();
                    values.Remove(key);
                    SettingsNotice="旧设置中的路径无效，已跳过。关闭窗口时会保留原文件。";
                }
            }
        }
        if (values.Count > 0 && !values.ContainsKey("ui_version"))
        {
            values["context"] = "262144";
            if (!values.ContainsKey("max_reply") || values["max_reply"] == "256")
                values["max_reply"] = "8192";
        }
        string version;
        if (!values.TryGetValue("ui_version", out version) || version == "2")
            values["effort"] = DefaultEffort;
        return values;
    }

    internal static string FullPath(string path)
    {
        return string.IsNullOrWhiteSpace(path) ? "" : Path.GetFullPath(Path.Combine(Root,Environment.ExpandEnvironmentVariables(path)));
    }

    internal static bool TryFullPath(string path,out string full)
    {
        full="";
        try { full=FullPath(path);return true; }
        catch(ArgumentException) {}
        catch(NotSupportedException) {}
        catch(IOException) {}
        catch(UnauthorizedAccessException) {}
        catch(System.Security.SecurityException) {}
        return false;
    }

    internal static void Save(Dictionary<string,string> config)
    {
        var values = new Dictionary<string,string>(config);
        values["ui_version"] = "6";
        foreach (var key in new[] {"model_path","runtime_path"}) {
            string full = FullPath(values[key]);
            if (full.Length > 0 && string.Equals(full.TrimEnd('\\'),Root.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase))
                values[key] = ".";
            else if (full.StartsWith(Root,StringComparison.OrdinalIgnoreCase)) values[key] = full.Substring(Root.Length);
        }
        string contents=new JavaScriptSerializer {MaxJsonLength=16*1024*1024}.Serialize(values);
        try { WriteSettings(SettingsPath,contents); }
        catch(Exception ex) {
            if(SettingsPath!=PortableSettings || (!(ex is UnauthorizedAccessException) &&
                !(ex is IOException) && !(ex is System.Security.SecurityException))) throw;
            string local=UserSettings();
            if(string.IsNullOrEmpty(local)) throw;
            Directory.CreateDirectory(Path.GetDirectoryName(local));
            WriteSettings(local,contents);
            SettingsPath=local;
            SettingsNotice="程序目录无法保存设置，已改存到 "+local;
            BasaltStartup.Note("切换到当前用户配置",ex);
        }
        KeepOriginal=false;
    }

    static void WriteSettings(string path,string contents)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp,contents,new UTF8Encoding(false));
            if (File.Exists(path)) {
                string backup=KeepOriginal ? path+"."+Guid.NewGuid().ToString("N")+".bak" : null;
                File.Replace(temp,path,backup);
            } else File.Move(temp,path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static List<GpuMode> DetectGpus(string runtime,bool muse=false,string model=null)
    {
        return ModesForRuntime(ReadInventory(),runtime,muse,model);
    }

    internal static List<GpuMode> ModesForRuntime(string inventory,string runtime,bool muse,string model=null)
    {
        bool builtIn=string.IsNullOrWhiteSpace(runtime);
        bool peer = builtIn || File.Exists(Path.Combine(FullPath(runtime), "bin", "basalt-peer.exe"));
        return GpuModes(inventory,peer,muse,builtIn,BasaltFamily.For(model));
    }

    internal static string ReadInventory()
    {
        // Initial discovery runs off the UI thread. The process monitor still reuses an NVML session.
        string tool=new[]{ Path.Combine(Environment.SystemDirectory,"nvidia-smi.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                         "NVIDIA Corporation","NVSMI","nvidia-smi.exe") }.FirstOrDefault(File.Exists);
        if(tool!=null) {
            try {
                string rows=QueryDriver(tool);
                if(!string.IsNullOrWhiteSpace(rows) && !rows.Contains("[N/A]")) return rows;
            }
            catch(System.ComponentModel.Win32Exception) { }
            catch(IOException) { }
            catch(TimeoutException) { }
        }
        try { return NvidiaMonitor.Inventory(); }
        catch(DllNotFoundException) { throw new IOException("没有找到 NVIDIA 显卡驱动组件。"); }
        catch(EntryPointNotFoundException) { throw new IOException("NVIDIA 驱动缺少读取显卡所需的接口。"); }
    }

    static string QueryDriver(string tool)
    {
        var info = new ProcessStartInfo(tool,
            "--query-gpu=index,name,compute_cap,uuid,memory.total --format=csv,noheader,nounits");
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardOutput = true;
        using (var process = Process.Start(info))
        {
            var output=process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(8000)) { process.Kill(); throw new TimeoutException("显卡检测超时。"); }
            if (process.ExitCode != 0) throw new IOException("nvidia-smi 未能读取显卡。");
            return output.GetAwaiter().GetResult();
        }
    }

    static long CardMiB(string[] card)
    {
        long n;
        return card.Length>4 && long.TryParse(card[4],out n) ? n : 0;
    }

    internal static List<GpuMode> GpuModes(string output, bool peer, bool muse=false, bool builtIn=true,BasaltFamily family=null)
    {
        var cards = output.Split(new[] {'\r','\n'}, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(',').Select(x => x.Trim().Replace("NVIDIA GeForce ", "")).ToArray())
            .Where(row => row.Length >= 4).ToList();
        var modes = new List<GpuMode>();
        family??=BasaltFamily.For(null);
        int maxCards=muse ? 8 : Math.Max(family.PeerCards,builtIn ? family.SplitCards : 0);
        bool hasAmpere=builtIn && cards.Any(x=>x[2]=="8.6");
        foreach (var main in cards.Where(x=>x[2]=="12.0" || (builtIn && (x[2]=="8.6" || x[2]=="8.9"))))
        {
            bool ada=main[2]=="8.9";
            bool amp=main[2]=="8.6";
            modes.Add(new GpuMode { Name="单卡 · 主卡 "+main[1]+" #"+main[0], Id=main[3],
                Devices=main[0], Engine="basalt.exe", AdaMuse=ada && muse, Ampere=amp || (ada && !muse),
                MainMiB=CardMiB(main), TotalMiB=CardMiB(main) });
            if ((!peer && !muse) || maxCards<2) continue;
            // The mixed build carries the main kernels for SM86, SM89 and SM120, plus Muse secondary kernels for SM75.
            var others=cards.Where(x=>x[0]!=main[0] &&
                (x[2]=="12.0" || x[2]=="8.9" || (hasAmpere && x[2]=="8.6") ||
                 (builtIn && muse && x[2]=="7.5"))).ToArray();
            // Enumerate every nonempty peer subset, retaining the selected primary as device zero.
            var groups=new List<List<string[]>> {new List<string[]>()};
            foreach(var other in others) {
                int count=groups.Count;
                for(int i=0;i<count;i++) {
                    if(groups[i].Count+1>=maxCards || (groups[i].Count!=0 &&
                       (other[2]=="7.5" || groups[i][0][2]=="7.5"))) continue;
                    var group=new List<string[]>(groups[i]);group.Add(other);groups.Add(group);
                }
            }
            foreach(var group in groups.Where(x=>x.Count>0)) {
                bool different=group.Any(c=>c[2]!=main[2]);
                bool useAmpere=amp || group.Any(c=>c[2]=="8.6") || (ada && !muse) ||
                    (builtIn && different && !muse && !family.Qwen && !family.Mix) ||
                    (builtIn && muse && group.Any(c=>c[2]!=main[2] && !(ada && c[2]=="7.5")));
                if(!builtIn && muse && group.Any(c=>c[2]!=main[2])) continue;
                string peers=string.Join("、",group.Select(c=>c[1]+" #"+c[0]));
                var pair=new GpuMode {Name=(muse?"分层 · ":"")+"主卡 "+main[1]+" #"+main[0]+" + 副卡 "+peers,
                    PeerLabel=peers.Replace("NVIDIA ",""),PeerRole=family.PeerText,Split=muse,
                    Id=main[3]+"|"+string.Join(",",group.Select(c=>c[3]).OrderBy(x=>x)),
                    Devices=main[0]+","+string.Join(",",group.Select(c=>c[0])),Engine=muse || useAmpere?"basalt.exe":"basalt-peer.exe",
                    AdaMuse=ada && !useAmpere,Ampere=useAmpere,TuringPeer=group[0][2]=="7.5",
                    MainMiB=CardMiB(main),TotalMiB=CardMiB(main)+group.Sum(card=>CardMiB(card))};
                if(muse || group.Count+1<=family.PeerCards) modes.Add(pair);
                if(builtIn && !muse && group.Count+1<=family.SplitCards) {
                    modes.Add(new GpuMode { Name="分层 · "+pair.Name,Id=pair.Id+"|split",Devices=pair.Devices,
                        Engine="basalt.exe",PeerLabel=pair.PeerLabel,Split=true,
                        Ampere=useAmpere || different,MainMiB=pair.MainMiB,TotalMiB=pair.TotalMiB });
                }
            }
        }
        // Start with the larger card as primary (head, embedding and DFlash). Saved UUIDs take precedence.
        if(muse && hasAmpere) return modes.OrderByDescending(m=>m.IsDual)
            .ThenByDescending(m=>m.TotalMiB).ThenByDescending(m=>m.MainMiB).ThenBy(m=>m.Ampere).ToList();
        if(muse) return modes.OrderBy(m=>m.AdaMuse).ThenByDescending(m=>m.IsDual)
            .ThenByDescending(m=>m.TotalMiB).ThenByDescending(m=>m.MainMiB).ToList();
        return modes;
    }

    internal static string MonitorFolder(string runtime)
    { return string.IsNullOrWhiteSpace(runtime) ? BasaltBundle.Ensure("preview") : FullPath(runtime); }

    internal static ProcessStartInfo Prepare(Dictionary<string,string> v, GpuMode gpu)
    {
        List<string> arguments;
        return Prepare(v,gpu,out arguments);
    }

    internal static void ValidateSelectedPack(string model,bool builtIn=true)
    {
        if(!File.Exists(model)) throw new FileNotFoundException("请选择本机的 .basalt 模型文件。");
        using (var reader=new BinaryReader(File.Open(model,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))) {
            if(reader.BaseStream.Length<64 || Encoding.ASCII.GetString(reader.ReadBytes(8))!="BASALTMF")
                throw new IOException("所选文件缺少 Basalt 模型头。");
            reader.ReadUInt32(); reader.ReadUInt32();
            if(reader.ReadUInt64()>(ulong)reader.BaseStream.Length) throw new IOException("模型文件下载不完整。");
        }
        if(builtIn) BasaltFamily.ValidatePack(model);
    }

    internal static ProcessStartInfo Prepare(Dictionary<string,string> v, GpuMode gpu,out List<string> arguments)
    {
        string model = FullPath(v["model_path"]);
        bool muse=IsMuse(model);
        var current=DetectGpus(v["runtime_path"],muse,model).FirstOrDefault(x=>x.Id==gpu.Id);
        if(current==null) throw new IOException("显卡列表发生变化，请刷新后重新选择。");
        gpu=current;
        ValidateSelectedPack(model,string.IsNullOrWhiteSpace(v["runtime_path"]));
        if (string.IsNullOrWhiteSpace(v["api_model"]) || v["api_model"].Any(char.IsControl))
            throw new ArgumentException("请输入有效的 API 模型 ID。");
        if (string.IsNullOrEmpty(v["api_key"]) || v["api_key"].Any(c => c < 33 || c > 126))
            throw new ArgumentException("API 密钥应使用可打印的 ASCII 字符，且不含空格。");
        if (int.Parse(v["max_reply"]) >= int.Parse(v["context"]))
            throw new ArgumentException("请将回复上限设为小于上下文长度的值。");
        var port = new TcpListener(IPAddress.Parse(v["listen"]), int.Parse(v["port"]));
        try { port.ExclusiveAddressUse = true; port.Start(); }
        catch (SocketException) { throw new IOException("本机端口 " + v["port"] + " 已占用或不可用，请切换端口。"); }
        finally { port.Stop(); }
        string package = FullPath(v["runtime_path"]);
        string commonBin=null;
        if (package.Length == 0) {
            string common=BasaltBundle.Ensure("cuda");
            commonBin=Path.Combine(common,"bin");
            package=BasaltBundle.Ensure(gpu.Ampere ? "ampere" : gpu.AdaMuse ? "ada" : "engine",common);
        }
        string engine = Path.Combine(package, "bin", gpu.Engine);
        foreach (string file in new[] { engine, Path.Combine(package,"serve","server.py") })
            if (!File.Exists(file)) throw new FileNotFoundException("所选 Basalt 运行时缺少文件：" + file);
        string support = BasaltBundle.Ensure("support");
        string python = Path.Combine(support, "python", "python.exe");
        string host = Path.Combine(support, "server_host.py");
        var args = BuildArguments(host,engine,model,v,gpu);
        arguments=args;
        var info = new ProcessStartInfo(python, string.Join(" ", args.Select(a => "\"" + a + "\"")));
        info.WorkingDirectory = package;
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardInput = info.RedirectStandardOutput = info.RedirectStandardError = true;
        info.StandardOutputEncoding = info.StandardErrorEncoding = Encoding.UTF8;
        info.EnvironmentVariables["PYTHONUTF8"] = "1";
        info.EnvironmentVariables.Remove("PYTHONHOME");
        info.EnvironmentVariables.Remove("PYTHONPATH");
        info.EnvironmentVariables["PYTHONNOUSERSITE"] = "1";
        info.EnvironmentVariables["BASALT_LAUNCHER_MODEL"] = v["api_model"];
        info.EnvironmentVariables["BASALT_LAUNCHER_KEY"] = v["api_key"];
        info.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
        info.EnvironmentVariables["BASALT_LAUNCHER_PACKAGE"] = package;
        if(commonBin!=null) info.EnvironmentVariables["PATH"]=commonBin+";"+info.EnvironmentVariables["PATH"];
        // Each model launch has its own environment. External runtimes retain their own policies.
        if(string.IsNullOrWhiteSpace(v["runtime_path"]) && BasaltFamily.For(model).Qwen) {
            string percent;
            if(!v.TryGetValue("expert_pin_percent",out percent) || !ExpertPinPercents.Contains(percent))
                percent=DefaultExpertPinPercent;
            info.EnvironmentVariables["BASALT_LAUNCHER_PIN_PERCENT"]=percent;
        }
        info.EnvironmentVariables["USERPROFILE"] = BasaltBundle.Cache;
        return info;
    }

    internal static List<string> BuildArguments(string host,string engine,string model,Dictionary<string,string> v,GpuMode gpu)
    {
        var family=BasaltFamily.For(model);
        bool muse=family.Muse, mix=family.Mix;
        if(!family.Kv.Contains(v["kv"]))
            throw new ArgumentException(family.Name+" 不支持所选 KV 格式，请重新选择。");
        if(family.OneSlot && v["concurrency"]!="1")
            throw new ArgumentException(family.Name+" 只支持单路请求。");
        if(family.AutoSpec && v["spec"]!="auto" &&
           (!int.TryParse(v["spec"],NumberStyles.None,Invariant,out int window) || window>family.Window))
            throw new ArgumentException(family.Name+" 的草稿长度超出范围，请改为自动。");
        if(gpu.MainMiB>0 && int.TryParse(v["reserve"],out int mainReserve) && mainReserve>=gpu.MainMiB)
            throw new ArgumentException("主卡预留已达到显存总量，请降低预留值。");
        if(muse) {
            if(!new[]{"int8","nvfp4","fp16","fp8"}.Contains(v["kv"]))
                throw new ArgumentException("Muse Glimmer 支持 INT8、NVFP4、FP16 或 FP8 缓存。");
            if(gpu.TuringPeer && ((v["kv"]!="int8" && v["kv"]!="nvfp4") || v["concurrency"]!="1"))
                throw new ArgumentException("Muse Glimmer 使用 SM75 副卡时需要单路并发，KV 请选择 INT8 或 NVFP4。");
            if(v["vision"]!="dynamic" && v["vision"]!="off")
                throw new ArgumentException("Muse Glimmer 请选择按需视觉编码或关闭视觉。");
            if(int.Parse(v["spec"],Invariant)>16)
                throw new ArgumentException("Muse Glimmer 草稿长度不能超过 16 个词元。");
        }
        if(mix && v["kv"]!="fp8" && v["kv"]!="fp16")
                throw new ArgumentException("DeepSeek V4.1 需要 FP8 或 FP16 缓存。");
        var args=new List<string> {"-I","-X","utf8","-u",host,"--engine-bin",engine,"--model",model,
            "--host",v["listen"],"--port",v["port"],"--gpu",gpu.Devices,"--fit-max-tokens","--request-lines"};
        bool split=muse || gpu.Split;
        if(gpu.Devices.Contains(",")) {
            if(gpu.Devices.Split(',').Length>(split ? family.SplitCards : family.PeerCards))
                throw new ArgumentException(family.Name+" 不支持此显卡组合，请刷新显卡后重新选择。");
            args.AddRange(new[]{"--gpu-mode",split?"split":"peer"});
            string peer, runtime;
            bool builtIn=!v.TryGetValue("runtime_path",out runtime) || string.IsNullOrWhiteSpace(runtime);
            if(((!split && !family.PromptPeer) || (muse && builtIn)) && v.TryGetValue("peer_reserve",out peer) && peer!="auto") {
                int mib;
                if(!int.TryParse(peer,NumberStyles.None,Invariant,out mib))
                    throw new ArgumentException("副卡显存预留应为非负整数。");
                if(gpu.IsDual && gpu.TotalMiB>gpu.MainMiB && mib>=gpu.TotalMiB-gpu.MainMiB)
                    throw new ArgumentException("副卡预留已达到显存总量，请降低预留值。");
                args.AddRange(new[]{"--peer-reserve-mib",mib.ToString(Invariant)});
            }
        }
        // A pair of weights applies only to the selected primary + one peer.
        // Other card counts must not receive pair-specific flags.
        if (gpu.IsDual) {
            string share, workers;
            if ((split || !family.PromptPeer) && v.TryGetValue("gpu_share",out share) && share!="auto") {
                if(!ValidShare(share)) throw new ArgumentException("请为主副卡分配比例填写两个正整数。");
                args.AddRange(new[]{"--gpu-share",share});
            }
            if (!split && !family.PromptPeer && v.TryGetValue("dual_workers",out workers) && workers!="auto" && DualWorkers.Contains(workers))
                args.AddRange(new[]{"--pool-workers",workers});
        }
        bool streamKv=v["kv"]=="nvfp4_stream";
        args.AddRange(new[]{"--max-context",v["context"]});
        if(!family.OneSlot) args.AddRange(new[]{"--max-running",v["concurrency"]});
        if(v["kv"]!="auto") args.AddRange(new[]{"--kv",streamKv ? "nvfp4" : v["kv"]});
        if(v["spec"]!="auto") args.AddRange(new[]{"--spec",v["spec"]});
        args.AddRange(new[]{"--vision",v["vision"],
            "--temperature",v["temperature"],"--top-p",v["top_p"],"--top-k",v["top_k"],
            "--reasoning-effort",v["effort"],"--vram-reserve-mib",v["reserve"]});
        if(family.Ple) args.AddRange(new[]{"--ple-io",v["ple"]});
        // Preserve the 32K resident window for hybrid KV.
        if(streamKv) args.AddRange(new[]{"--kv-resident","32768","--checkpoint-pool-mib","256"});
        // This reserve also controls the expert tier when conversation parking is off.
        string ram;
        if(!v.TryGetValue("ram_reserve",out ram)) ram="auto";
        int ramMiB=ConversationMemory.SystemReserve(ram);
        if(ram!="auto") args.AddRange(new[]{"--ram-reserve-mib",ramMiB.ToString(Invariant)});
        // Conversation parking lives in system RAM. It does not create live slots or change KV precision.
        string cache;
        if(v.TryGetValue("conversation_mib",out cache) && cache!="0") {
            string raw;
            int count,floor;
            if(!v.TryGetValue("conversation_slots",out raw) || !int.TryParse(raw,NumberStyles.None,Invariant,out count) || count<1 ||
               !v.TryGetValue("conversation_floor",out raw) || !int.TryParse(raw,NumberStyles.None,Invariant,out floor))
                throw new ArgumentException("请检查多对话缓存条数和预留内存。");
            int limit=ConversationMemory.Limit(cache,Math.Max(floor,ramMiB));
            args.AddRange(new[]{"--conversation-cache-mib",limit.ToString(Invariant),
                                "--conversation-cache-slots",count.ToString(Invariant),
                                "--conversation-cache-min-free-mib",floor.ToString(Invariant)});
            if(v.TryGetValue("conversation_eviction",out cache) && cache=="value")
                args.AddRange(new[]{"--conversation-cache-eviction","value"});
        }
        // Muse reads its DFlash 2 block from the pack and does not have routed experts.
        if(muse || family.AutoSpec) return args;
        // DeepSeek selects DSpark from the pack and manages its own expert placement.
        if(mix) {
            if(v["spec"]!="0") args.AddRange(new[]{"--draft-experts","32"});
            return args;
        }
        // The engine chooses automatically when this flag is absent.
        if(v["drafter"]!="auto") args.AddRange(new[]{"--drafter",v["drafter"]});
        if(v["resident"]=="on") {
            args.Add("--resident-experts");
            // Valid for one peer in resident mode. Omitting it restores auto selection.
            string exclusive;
            if(gpu.IsDual && !split && (!v.TryGetValue("peer_exclusive",out exclusive) || exclusive!="off"))
                args.Add("--peer-exclusive");
        }
        return args;
    }
}
