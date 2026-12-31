using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class Launcher
{
    Control RuntimePicker()
    {
        var box = Combo();
        box.Name = "runtime_path";
        box.Items.Add(new Option("", "Basalt v0.12.0 · 内置"));
        string path = Stored("runtime_path","");
        if (path.Length > 0) box.Items.Add(new Option(path,ModelHost.FullPath(path)));
        box.SelectedIndex = box.Items.Count - 1;
        values["runtime_path"] = () => ((Option)box.SelectedItem).Value;
        box.SelectedIndexChanged += (s,e) => {
            if (box.SelectedItem != null) {
                try { RefreshBasaltGpus(); }
                catch (Exception ex) { Write(log,ex.Message + Environment.NewLine); }
                SetState(GpuStatus());
            }
        };
        var browse = SmallButton("选择目录…");
        browse.Click += (s,e) => {
            using (var dialog = new FolderBrowserDialog { Description = "选择内含 bin 和 serve 的 Basalt 发行目录",
                SelectedPath = ModelHost.FullPath(values["runtime_path"]()), ShowNewFolderButton = false }) {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string folder = dialog.SelectedPath;
                if (!File.Exists(Path.Combine(folder,"bin","basalt.exe")) || !File.Exists(Path.Combine(folder,"serve","server.py"))) {
                    MessageBox.Show(this,"请选择包含 bin\\basalt.exe 和 serve\\server.py 的 Basalt 目录。","运行时目录无效");
                    return;
                }
                box.Items.Add(new Option(folder,folder));
                box.SelectedIndex = box.Items.Count - 1;
                while (box.Items.Count > 2) box.Items.RemoveAt(1);
            }
        };
        return PickerRow(box,browse);
    }

    Control ModelPicker()
    {
        string stored = Stored("model_path", "");
        if (stored.Length == 0) {
            try {
                stored = Directory.GetFiles(ModelHost.Root,"*.basalt")
                    .OrderBy(x=>x,StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault(p=> {
                        string arch=ModelHost.PackArchitecture(p);
                        return BasaltFamily.All.Any(f=>f.Arch==arch);
                    }) ?? "";
            } catch(Exception ex) {
                if(!(ex is IOException) && !(ex is UnauthorizedAccessException) && !(ex is System.Security.SecurityException)) throw;
                Write(log,"无法扫描程序目录，可使用“选择文件…”手动添加模型。\n");
            }
            // Apply model defaults before the editors are constructed on a fresh copy.
            if(!BasaltFamily.For(stored).Qwen) {
                var preset=BasaltProfile.ForOtherFile(stored,saved);
                foreach(var pair in preset.Fields)
                    if(pair.Key!="api_model" || !saved.ContainsKey(pair.Key)) saved[pair.Key]=pair.Value;
            }
        }
        var path = new TextBox { Name = "model_path", ReadOnly = true, BackColor = System.Drawing.Color.White,
            Text = ModelHost.FullPath(stored) };
        values["model_path"] = () => path.Text;
        var browse = SmallButton("选择文件…");
        browse.Click += (s,e) => {
            using (var dlg = new OpenFileDialog { Title = "选择 Basalt 模型", Filter = "Basalt 模型 (*.basalt)|*.basalt",
                InitialDirectory = File.Exists(path.Text) ? Path.GetDirectoryName(path.Text) : ModelHost.Root }) {
                dlg.Multiselect=true;
                dlg.Title="添加 Basalt 模型（可多选）";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                SelectProfileFiles(dlg.FileNames);
            }
        };
        return PickerRow(path,browse);
    }

    string GpuStatus()
    {
        if(readingInventory) return "正在检测显卡…";
        if(gpu.SelectedItem is GpuMode && string.IsNullOrWhiteSpace(values["model_path"]())) return "请选择模型文件";
        return gpu.SelectedItem is GpuMode ? "已停止" : "未检测到兼容主卡";
    }

    string gpuInventory;
    bool readingInventory;

    async void ReadDesktopGpus()
    {
        if(readingInventory || Disposing || IsDisposed || server!=null || preparing) return;
        readingInventory=true;
        SetState("正在检测显卡…");
        try {
            var output=await System.Threading.Tasks.Task.Run(()=>ModelHost.ReadInventory());
            if(Disposing || IsDisposed) return;
            gpuInventory=output;
            RefreshBasaltGpus();
            BasaltStartup.Note("显卡检测结束");
        } catch(Exception ex) {
            if(Disposing || IsDisposed) return;
            BasaltStartup.Note("显卡检测失败",ex);
            gpuInventory="";
            gpu.Items.Clear();
            gpu.Items.Add("无法读取 NVIDIA 显卡，请检查驱动并刷新");
            gpu.SelectedIndex=0;
            Write(log,"显卡检测失败，可以选择模型并在确认驱动正常后点击“刷新”。"+ex.GetBaseException().Message+Environment.NewLine);
        } finally {
            readingInventory=false;
            if(!IsDisposed && !Disposing && !preparing && server==null) SetState(GpuStatus());
        }
    }

    void RefreshBasaltGpus()
    {
        string previous = gpu.SelectedItem is GpuMode ? gpu.SelectedItem.ToString() : Stored("gpu","");
        string gpuIdBeforeRefresh=gpu.SelectedItem is GpuMode ? ((GpuMode)gpu.SelectedItem).Id : Stored("gpu_id","");
        if(gpuInventory==null) return;
        if(!(gpu.SelectedItem is GpuMode) && activeProfile!=null) {
            string id, label;
            if(activeProfile.Fields.TryGetValue("gpu_id",out id)) gpuIdBeforeRefresh=id ?? "";
            if(activeProfile.Fields.TryGetValue("gpu",out label)) previous=label ?? "";
        }
        gpu.Items.Clear();
        var modes = ModelHost.ModesForRuntime(gpuInventory,values["runtime_path"](),museModel,values["model_path"]());
        gpu.Items.AddRange(modes.ToArray());
        if (modes.Count == 0) gpu.Items.Add(
            !string.IsNullOrWhiteSpace(values["runtime_path"]()) ? "外部运行时需要计算能力 12.0 的 NVIDIA 主卡" :
            museModel ? "Muse Glimmer 需要 RTX 30、40 或 50 系列主卡"
                      : "内置引擎需要 RTX 30、40 或 50 系列主卡"
        );
        int index=modes.FindIndex(m=>m.Id==gpuIdBeforeRefresh);
        if(index<0) index=modes.FindIndex(m=>m.Name==previous);
        // Legacy settings identified a single GPU by its display name only.
        if(index<0 && previous.EndsWith("（单卡）")) {
            string name=previous.Substring(0,previous.Length-4);
            index=modes.FindIndex(m=>!m.Devices.Contains(",") && m.Name.Contains(name));
        }
        gpu.SelectedIndex=Math.Max(0,index);
    }

    Dictionary<string,string> BasaltSettings(bool includeProfiles=true)
    {
        var config = values.ToDictionary(x => x.Key,x => x.Value());
        config["gpu"] = gpu.SelectedItem is GpuMode ? gpu.SelectedItem.ToString() : Stored("gpu","");
        config["gpu_id"]=gpu.SelectedItem is GpuMode ? ((GpuMode)gpu.SelectedItem).Id : Stored("gpu_id","");
        // On a machine without the profile's GPUs, keep its own selection when switching away.
        if(!(gpu.SelectedItem is GpuMode) && activeProfile!=null) {
            foreach(var key in new[]{"gpu","gpu_id"}) {
                string savedCard;
                if(activeProfile.Fields.TryGetValue(key,out savedCard)) config[key]=savedCard;
            }
        }
        if(includeProfiles) SaveProfileFields(config);
        return config;
    }
}
