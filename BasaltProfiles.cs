using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

// Only model-specific settings enter this list. Credentials, binding and runtime stay global.
internal sealed class BasaltProfile
{
    public string Name {get;set;}
    public Dictionary<string,string> Fields {get;set;}
    public override string ToString(){return Name;}

    static readonly string[] Keys = {
        "model_path","gpu","gpu_id","gpu_share","dual_workers","peer_exclusive","resident",
        "context","effort","kv","concurrency","drafter","spec","vision","reserve","peer_reserve","ram_reserve","ple",
        "expert_pin_percent","conversation_mib","conversation_slots","conversation_floor","conversation_eviction",
        "max_reply","top_k","temperature","top_p","api_model"
    };

    internal static Dictionary<string,string> Capture(Dictionary<string,string> config)
    {
        var fields=new Dictionary<string,string>();
        foreach(string key in Keys) if(config.ContainsKey(key)) fields[key]=config[key];
        // Older profiles left the peer reserve to the engine. Never inherit it from the previous selection.
        if(!fields.ContainsKey("peer_reserve")) fields["peer_reserve"]="auto";
        if(!fields.ContainsKey("gpu_share")) fields["gpu_share"]="auto";
        if(!fields.ContainsKey("ram_reserve")) fields["ram_reserve"]="auto";
        string percent;
        if(!fields.TryGetValue("expert_pin_percent",out percent) || !ModelHost.ExpertPinPercents.Contains(percent))
            fields["expert_pin_percent"]=ModelHost.DefaultExpertPinPercent;
        string path;
        if(fields.TryGetValue("model_path",out path)) {
            path=ModelHost.FullPath(path);
            if(path.StartsWith(ModelHost.Root,StringComparison.OrdinalIgnoreCase)) path=path.Substring(ModelHost.Root.Length);
            fields["model_path"]=path;
        }
        return fields;
    }

    internal static string Label(string path)
    {
        string name=Path.GetFileNameWithoutExtension(path);
        return string.IsNullOrWhiteSpace(name) ? "默认方案" : name;
    }

    internal static BasaltProfile Create(string name, Dictionary<string,string> config)
    {
        return new BasaltProfile { Name=name, Fields=Capture(config) };
    }

    internal string FullModel { get { return ModelHost.FullPath(Fields["model_path"]); } }

    internal static IEnumerable<BasaltProfile> OtherLocalPacks(BasaltProfile current)
    {
        string full=current.FullModel;
        if(string.IsNullOrWhiteSpace(full) || !File.Exists(full)) yield break;
        string parent=Path.GetDirectoryName(full);
        if(string.IsNullOrWhiteSpace(parent)) yield break;
        string[] files;
        try { files=Directory.GetFiles(parent,"*.basalt"); }
        catch(IOException) { yield break; }
        catch(UnauthorizedAccessException) { yield break; }
        foreach(string path in files.OrderBy(p=>p,StringComparer.OrdinalIgnoreCase)) {
            string arch=ModelHost.PackArchitecture(path);
            if(!string.Equals(full,path,StringComparison.OrdinalIgnoreCase) &&
                BasaltFamily.All.Any(f=>f.Arch==arch))
                yield return ForOtherFile(path,current.Fields);
        }
    }

    internal static BasaltProfile ForOtherFile(string path,Dictionary<string,string> previous)
    {
        var p=Create(Label(path),previous);
        var v=p.Fields;
        v["model_path"]=path;
        var family=BasaltFamily.For(path);
        if(!BasaltFamily.For(previous.TryGetValue("model_path",out var oldPath) ? oldPath : null).Qwen && family.Qwen) {
            v["gpu"]=v["gpu_id"]=""; v["gpu_share"]=v["dual_workers"]=v["peer_reserve"]="auto";
            v["context"]="32768"; v["kv"]="int8"; v["spec"]="4"; v["concurrency"]="1";
            v["drafter"]="auto"; v["resident"]="on"; v["peer_exclusive"]="off";
        }
        if(family.AutoSpec) {
            family.Defaults(v);
        } else if(family.Muse) {
            // Dense Muse has no expert tiers. A new pack should start with the preferred split, independent of the outgoing profile.
            v["gpu"]="";v["gpu_id"]="";
            v["context"]="262144";v["kv"]="int8";v["drafter"]="auto";v["spec"]="16";
            v["resident"]="off";v["peer_exclusive"]="off";v["gpu_share"]="auto";v["dual_workers"]="auto";
            v["concurrency"]="1";v["ple"]="direct";v["reserve"]="256";v["vision"]="dynamic";
            v["peer_reserve"]="auto";v["ram_reserve"]="auto";v["expert_pin_percent"]=ModelHost.DefaultExpertPinPercent;
            v["conversation_mib"]="0";v["conversation_slots"]="1";v["conversation_floor"]="8192";
            v["conversation_eviction"]="lru";v["effort"]="xhigh";v["max_reply"]="0";
            v["temperature"]="0.60";v["top_p"]="0.95";v["top_k"]="20";
        } else if(family.Mix) {
            v["context"]="262144";v["kv"]="fp8";v["drafter"]="auto";v["spec"]="6";
            v["resident"]="off";v["peer_exclusive"]="off";v["gpu_share"]="auto";v["dual_workers"]="auto";
            v["concurrency"]="1";v["ple"]="direct";v["reserve"]="1536";v["vision"]="dynamic";
            v["peer_reserve"]="1536";v["ram_reserve"]="auto";v["expert_pin_percent"]=ModelHost.DefaultExpertPinPercent;
            v["conversation_mib"]="0";v["conversation_slots"]="1";v["conversation_floor"]="8192";
            v["conversation_eviction"]="lru";v["effort"]="high";v["max_reply"]="0";
            v["temperature"]="1.00";v["top_p"]="1.00";v["top_k"]="0";
        }
        v["api_model"]=ModelHost.DefaultApiModel;
        p.Fields=Capture(v);
        return p;
    }
}

internal sealed partial class Launcher
{
    readonly List<BasaltProfile> modelProfiles=new List<BasaltProfile>();
    readonly ComboBox profileList=Combo();
    BasaltProfile activeProfile;
    Button removeProfile;
    bool rebuildingProfiles, museModel;

    static void RestrictChoices(ComboBox box,Option[] choices)
    {
        if(box.Items.Cast<Option>().SequenceEqual(choices)) return;
        var current=box.SelectedItem as Option;
        box.BeginUpdate();
        try {
            box.Items.Clear();
            box.Items.AddRange(choices);
            box.SelectedItem=choices.Contains(current)?current:choices[0];
        } finally { box.EndUpdate(); }
    }

    static string ReserveLabel(int mib)
    {
        return mib>0 && mib%1024==0 ? (mib/1024)+" GiB" : mib+" MiB";
    }

    ComboBox MemoryReservePicker(bool system)
    {
        var sizes=new List<int>{0,64,128,256,384,512,768,1024,1280,1536,1792,2048};
        if(!system) sizes.AddRange(new[]{4096,6144,8192,12288,16384,24576,32768});
        var codes=sizes.Select(n=>n.ToString(ModelHost.Invariant)).ToList();
        var labels=sizes.Select(ReserveLabel).ToList();
        if(system) {
            labels[0]="0 MiB（关闭保护）";
            codes.Insert(0,"auto");
            labels.Insert(0,"引擎默认（2 GiB）");
        }
        return Choices(system?"ram_reserve":"conversation_floor",system?"auto":"8192",codes.ToArray(),labels.ToArray());
    }

    void AddExpertPinOptions(TableLayoutPanel grid,ref int row,ToolTip tips)
    {
        var choices=ModelHost.ExpertPinPercents;
        var box=Choices("expert_pin_percent",ModelHost.DefaultExpertPinPercent,choices,
            choices.Select(p=>p==ModelHost.DefaultExpertPinPercent ? p+"%（默认）" : p+"%").ToArray());
        Field(grid,row,0,"专家锁页上限",box);
        var note=new Label {Name="expert_note",AutoSize=true,Anchor=AnchorStyles.Left};
        grid.Controls.Add(note,2,row++);
        grid.SetColumnSpan(note,2);
        var runtime=grid.Controls.Find("runtime_path",true).OfType<ComboBox>().FirstOrDefault();
        var model=grid.Controls.Find("model_path",true).OfType<TextBox>().Single();
        EventHandler update=(s,e)=>{
            var selected=runtime==null ? null : runtime.SelectedItem as Option;
            var family=BasaltFamily.For(model.Text);
            box.Enabled=family.Qwen && (selected==null || string.IsNullOrWhiteSpace(selected.Value));
            note.ForeColor=Color.DimGray;
            if(!family.Qwen) {
                note.Text=family.Name+(family.PeerCards==0 && family.SplitCards==0 ? " · 仅支持单卡" :
                    family.OneSlot ? " · 单路并发" : " · 由引擎管理内存");
                return;
            }
            if(!box.Enabled) { note.Text="外部引擎使用自己的锁页策略。"; return; }
            int percent=int.Parse(values["expert_pin_percent"](),ModelHost.Invariant);
            long total,free,commit;
            string cap=ConversationMemory.Read(out total,out free,out commit)
                ? string.Format(ModelHost.Invariant,"首批上限约 {0:F1} GiB",total/1024d*percent/100d)
                : "按物理内存总量计算";
            if(percent>=75) note.ForeColor=Color.FromArgb(176,83,12);
            note.Text=cap+(percent>=75 ? "，过高可能导致换页。" : "，其余按需读盘。");
        };
        box.SelectedIndexChanged+=update;
        if(runtime!=null) runtime.SelectedIndexChanged+=update;
        model.TextChanged+=update;
        update(null,EventArgs.Empty);
        tips.SetToolTip(box,"内置 Qwen4 和 Flash-Next 自动驻留时，首批专家和交换缓冲区最多占物理内存的这个比例。实际容量受内存预留、提交余量和驱动限制。后续仍可补装专家，超出容量的部分从模型文件读取。");
    }

    // All three quantities can also come from a saved profile with a non-preset value.
    static void SelectCacheChoice(ComboBox box,string raw)
    {
        var option=box.Items.OfType<Option>().FirstOrDefault(o=>o.Value==raw);
        if(option==null) {
            int n;
            if(!int.TryParse(raw,out n) || n<=0) return;
            string label=box.Name=="conversation_slots" ? n.ToString() :
                (n%1024==0 ? (n/1024)+" GiB" : n+" MiB");
            option=new Option(raw,label);
            box.Items.Add(option);
        }
        box.SelectedItem=option;
    }

    void EditCacheLimit(ComboBox budget, ComboBox count, ComboBox floor)
    {
        string current=values["conversation_mib"]();
        using(var dialog=new Form {Text="自定义多对话 KV 缓存",Font=Font,StartPosition=FormStartPosition.CenterParent,
            AutoScaleMode=AutoScaleMode.Font,FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,
            ShowInTaskbar=false,ClientSize=new Size(420,248)}) {
            var auto=new CheckBox {Text="按剩余内存自动分配",AutoSize=true,Checked=current=="auto",Left=18,Top=14};
            var cap=new NumericUpDown {Minimum=1,Maximum=4096,Left=205,Top=53,Width=188,Enabled=!auto.Checked};
            var keep=new NumericUpDown {Minimum=0,Maximum=1024*1024,Increment=64,Left=205,Top=97,Width=188};
            var slots=new NumericUpDown {Minimum=1,Maximum=1024,Left=205,Top=141,Width=188};
            int mib;
            cap.Value=int.TryParse(current,out mib) && mib>0 ? Math.Min(cap.Maximum,Math.Max(1,mib/1024M)) : 64;
            keep.Value=Math.Min(keep.Maximum,int.Parse(values["conversation_floor"]()));
            slots.Value=Math.Min(slots.Maximum,int.Parse(values["conversation_slots"]()));
            auto.CheckedChanged+=(s,e)=>cap.Enabled=!auto.Checked;
            var ok=SmallButton("确定");
            var cancel=SmallButton("取消");
            ok.Anchor=cancel.Anchor=AnchorStyles.Top|AnchorStyles.Left;
            ok.Location=new Point(222,198);cancel.Location=new Point(312,198);
            ok.DialogResult=DialogResult.OK;cancel.DialogResult=DialogResult.Cancel;
            dialog.Controls.AddRange(new Control[]{auto,cap,keep,slots,
                new Label {Text="容量上限（GiB）",AutoSize=true,Left=16,Top=56},
                new Label {Text="缓存预留（MiB）",AutoSize=true,Left=16,Top=100},
                new Label {Text="暂存对话上限（条）",AutoSize=true,Left=16,Top=144},ok,cancel});
            dialog.AcceptButton=ok;dialog.CancelButton=cancel;
            if(dialog.ShowDialog(this)!=DialogResult.OK) return;
            SelectCacheChoice(budget,auto.Checked?"auto":((int)cap.Value*1024).ToString(ModelHost.Invariant));
            SelectCacheChoice(count,((int)slots.Value).ToString(ModelHost.Invariant));
            SelectCacheChoice(floor,((int)keep.Value).ToString(ModelHost.Invariant));
        }
    }

    void AddConversationOptions(TableLayoutPanel grid,ref int row,ToolTip tips,ComboBox ramReserve)
    {
        Heading(grid,row++,"多对话 KV 缓存 · 系统内存");
        var budget=Choices("conversation_mib","auto",
            new[]{"auto","0","2048","4096","8192","12288","16384","24576","32768","49152","65536","81920","98304","114688"},
            new[]{"自动 · 按剩余内存","引擎默认 · 不额外暂存","2 GiB","4 GiB","8 GiB","12 GiB","16 GiB","24 GiB","32 GiB","48 GiB","64 GiB","80 GiB","96 GiB","112 GiB"});
        var count=Choices("conversation_slots","64",new[]{"1","2","4","6","8","12","16","24","32","48","64","96","128","256"});
        var floor=MemoryReservePicker(false);
        foreach(var box in new[]{budget,count,floor}) SelectCacheChoice(box,Stored(box.Name,values[box.Name]()));
        var eviction=Choices("conversation_eviction","lru",new[]{"lru","value"},
            new[]{"最久未用的先移除","优先保留能省更多预填充的对话"});
        var custom=SmallButton("自定义…");
        custom.Click+=(s,e)=>EditCacheLimit(budget,count,floor);
        Field(grid,row,0,"暂存容量上限",PickerRow(budget,custom));
        Field(grid,row++,2,"暂存对话上限",count);
        Field(grid,row,0,"缓存预留内存",floor);
        Field(grid,row++,2,"缓存淘汰策略",eviction);
        var hint=new Label {Name="memory_note",AutoSize=true,ForeColor=Color.DimGray};
        grid.Controls.Add(hint,0,row++);grid.SetColumnSpan(hint,4);
        EventHandler update=(s,e)=>{
            string mode=values["conversation_mib"]();
            count.Enabled=floor.Enabled=eviction.Enabled=mode!="0";
            if(mode=="0") { hint.Text="使用引擎默认缓存，不额外暂存对话。"; return; }
            long total,free,commit;
            if(!ConversationMemory.Read(out total,out free,out commit)) { hint.Text="暂时无法读取系统内存。"; return; }
            int effective=Math.Max(ConversationMemory.SystemReserve(values["ram_reserve"]()),int.Parse(values["conversation_floor"]()));
            long available=Math.Max(0L,Math.Min(free,commit)-effective);
            hint.ForeColor=effective<1024 ? Color.FromArgb(176,83,12) : Color.DimGray;
            hint.Text=string.Format(ModelHost.Invariant,
                "可用 {0:F1} GiB　　可提交 {1:F1} GiB\r\n保留 {2}　　暂存余量 {3:F1} GiB",
                free/1024d,commit/1024d,ReserveLabel(effective),available/1024d);
        };
        budget.SelectedIndexChanged+=update;
        floor.SelectedIndexChanged+=update;
        ramReserve.SelectedIndexChanged+=update;
        var timer=new System.Windows.Forms.Timer {Interval=2000};
        timer.Tick+=(s,e)=>{if(settings.Visible && WindowState!=FormWindowState.Minimized)update(s,e);};
        Load+=(s,e)=>timer.Start();
        Disposed+=(s,e)=>timer.Dispose();
        update(null,EventArgs.Empty);
        tips.SetToolTip(budget,"自动模式在每次暂存时检查可用物理内存与系统提交余量，保留指定空间。内存紧张时回收旧缓存，不会预占整块内存。停止模型后清空。");
        tips.SetToolTip(custom,"手动输入容量、预留内存和对话条数，随当前模型方案保存。");
        tips.SetToolTip(hint,"这里显示整台电脑的实时余量。已暂存的对话数和内存用量见“请求统计”。");
        tips.SetToolTip(count,"只控制暂存数量，不增加并发请求。每条占用随词元量增长，容量和条数任一先到上限都会触发淘汰。");
        tips.SetToolTip(floor,"仅影响多对话暂存。暂存时取系统预留与缓存预留中的较大值，二者不相加。0 MiB 表示只遵守系统预留。");
        tips.SetToolTip(eviction,"频繁在几个对话间切换可用最久未用策略。长短对话混用时可按单位内存节省的提示词读取量取舍。");
    }

    Control ProfilePicker()
    {
        profileList.Name="model_profile";
        var copy=SmallButton("另存为…");
        var rename=SmallButton("重命名…");
        removeProfile=SmallButton("删除方案");
        copy.Click+=(s,e)=>EditProfile(true);
        rename.Click+=(s,e)=>EditProfile(false);
        removeProfile.Click+=(s,e)=>DeleteProfile();
        profileList.SelectedIndexChanged+=(s,e)=>{
            if(rebuildingProfiles || activeProfile==null) return;
            var to=profileList.SelectedItem as BasaltProfile;
            if(to!=null && to!=activeProfile) ActivateProfile(to,true);
        };
        return PickerRow(profileList,copy,rename,removeProfile);
    }

    void LoadProfiles()
    {
        string encoded=Stored("model_profiles","");
        var live=BasaltSettings(false);
        string name=Stored("profile_name",BasaltProfile.Label(live["model_path"]));
        if(encoded.Length>0) {
            try {
                foreach(var p in json.Deserialize<List<BasaltProfile>>(encoded) ?? new List<BasaltProfile>()) {
                    if(p==null || string.IsNullOrWhiteSpace(p.Name) || p.Fields==null ||
                       !p.Fields.ContainsKey("model_path") || FindProfile(p.Name)!=null) continue;
                    string path;
                    if(!ModelHost.TryFullPath(p.Fields["model_path"],out path)) {
                        ModelHost.ProtectOriginalSettings();
                        Write(log,"已跳过路径无效的模型方案。原配置文件已保留。\n");
                        continue;
                    }
                    p.Fields=BasaltProfile.Capture(p.Fields.Where(pair=>pair.Value!=null || pair.Key=="model_path")
                        .ToDictionary(pair=>pair.Key,pair=>pair.Value ?? ""));
                    modelProfiles.Add(p);
                }
            } catch(Exception ex) {
                ModelHost.ProtectOriginalSettings();
                BasaltStartup.Note("读取模型方案",ex);
                Write(log,"读取模型方案失败，已保留原配置文件和当前启动参数。\n");
            }
        }
        activeProfile=FindProfile(name);
        if(activeProfile==null) {
            activeProfile=BasaltProfile.Create(name,live);
            modelProfiles.Add(activeProfile);
        } else activeProfile.Fields=BasaltProfile.Capture(live);
        if(encoded.Length==0) modelProfiles.AddRange(BasaltProfile.OtherLocalPacks(activeProfile));
        RefreshProfilePicker();
    }

    static bool SameFile(BasaltProfile p,string fullPath)
    {
        return string.Equals(p.FullModel,fullPath,StringComparison.OrdinalIgnoreCase);
    }
    BasaltProfile FindProfile(string name)
    {
        return modelProfiles.FirstOrDefault(p=>string.Equals(p.Name,name,StringComparison.OrdinalIgnoreCase));
    }
    BasaltProfile AddFileProfile(string path)
    {
        var p=BasaltProfile.ForOtherFile(path,activeProfile.Fields);
        string name=p.Name;
        for(int n=2;FindProfile(p.Name)!=null;n++) p.Name=name+" ("+n+")";
        modelProfiles.Add(p);
        return p;
    }
    void SaveProfileFields(Dictionary<string,string> config)
    {
        if(activeProfile==null)return;
        activeProfile.Fields=BasaltProfile.Capture(config);
        config["profile_name"]=activeProfile.Name;
        config["model_profiles"]=json.Serialize(modelProfiles);
    }
    void RefreshProfilePicker()
    {
        rebuildingProfiles=true;
        profileList.BeginUpdate();
        try {
            profileList.Items.Clear();
            profileList.Items.AddRange(modelProfiles.ToArray());
            profileList.SelectedItem=activeProfile;
            removeProfile.Enabled=modelProfiles.Count>1;
        } finally {profileList.EndUpdate();rebuildingProfiles=false;}
    }
    void PersistProfile(string message)
    {
        RefreshProfilePicker();
        try { ModelHost.Save(BasaltSettings()); SetState(message); }
        catch(Exception ex){ MessageBox.Show(this,ex.Message,"方案保存失败"); }
    }

    void SelectProfileFiles(string[] paths)
    {
        if(activeProfile==null || paths.Length==0) return;
        activeProfile.Fields=BasaltProfile.Capture(BasaltSettings(false));
        BasaltProfile target=null;
        int count=0;
        foreach(var path in paths.Distinct(StringComparer.OrdinalIgnoreCase)) {
            if(string.IsNullOrWhiteSpace(values["runtime_path"]())) {
                try { ModelHost.ValidateSelectedPack(path); }
                catch(Exception ex) when(ex is ArgumentException or IOException or UnauthorizedAccessException) {
                    Write(log,Path.GetFileName(path)+" · "+ex.Message+Environment.NewLine);
                    continue;
                }
            }
            var item=modelProfiles.FirstOrDefault(p=>SameFile(p,path));
            if(item==null) { item=AddFileProfile(path); count++; }
            target??=item;
        }
        if(target==null) { SetState("模型未添加，请查看运行日志"); return; }
        if(target!=activeProfile) ActivateProfile(target,false);
        else if(count>0) PersistProfile("已添加 "+count+" 个方案");
    }

    void ActivateProfile(BasaltProfile target,bool capturePrevious)
    {
        if(capturePrevious) activeProfile.Fields=BasaltProfile.Capture(BasaltSettings(false));
        var fields=target.Fields;
        settings.SuspendLayout();
        string warning=null;
        try {
            // Set the pack first so the model-specific options exist before restoring their values.
            settings.Controls.Find("model_path",true).OfType<TextBox>().Single().Text=target.FullModel;
            string id;
            if(fields.TryGetValue("gpu_id",out id) && !string.IsNullOrWhiteSpace(id)) {
                var match=gpu.Items.OfType<GpuMode>().FirstOrDefault(m=>m.Id==id);
                if(match!=null) gpu.SelectedItem=match;
                else if(!readingInventory) warning="方案中的显卡组合不可用，请重新选择推理显卡。";
            } else if(museModel && gpu.Items.Count>0) gpu.SelectedIndex=0;
            foreach(var pair in fields) {
                if(pair.Key=="gpu" || pair.Key=="gpu_id" || pair.Key=="model_path")continue;
                var control=settings.Controls.Find(pair.Key,true).FirstOrDefault();
                var combo=control as ComboBox;
                var check=control as CheckBox;
                var text=control as TextBox;
                var slider=control as TrackBar;
                if(combo!=null) {
                    if(combo.Name is "reserve" or "peer_reserve" or "gpu_share") {
                        SelectGpuChoice(combo,pair.Value);
                        continue;
                    }
                    if(combo.Name=="conversation_mib" || combo.Name=="conversation_floor" || combo.Name=="conversation_slots") {
                        SelectCacheChoice(combo,pair.Value);
                        continue;
                    }
                    var item=combo.Items.OfType<Option>().FirstOrDefault(o=>o.Value==pair.Value);
                    if(item!=null) combo.SelectedItem=item;
                    else if(pair.Key=="context" || pair.Key=="max_reply" || pair.Key=="top_k" ||
                            (pair.Key=="concurrency" && combo.Enabled)) {
                        int n;
                        if(int.TryParse(pair.Value,out n)) SelectLimit(combo,n);
                    }
                } else if(check!=null) check.Checked=pair.Value=="on";
                else if(text!=null) text.Text=pair.Value;
                else if(slider!=null) {
                    decimal f;
                    if(decimal.TryParse(pair.Value,System.Globalization.NumberStyles.Float,ModelHost.Invariant,out f) &&
                       f>=slider.Minimum/100M && f<=100M) {
                        int n=(int)Math.Round(f*100);
                        slider.Maximum=Math.Max(slider.Maximum,n);
                        slider.Value=n;
                    }
                }
            }
            activeProfile=target;
            chatEffort.SelectedIndex=0;
        } finally {settings.ResumeLayout(true);}
        PersistProfile(warning ?? "已切换方案");
    }

    void EditProfile(bool copy)
    {
        if(activeProfile==null)return;
        using(var dialog=new Form {Text=copy?"另存为新方案":"重命名方案",Font=Font,StartPosition=FormStartPosition.CenterParent,
            AutoScaleMode=AutoScaleMode.Font,FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,
            ShowInTaskbar=false,ClientSize=new Size(444,128)}) {
            var edit=new TextBox {Left=16,Top=35,Width=410,MaxLength=120,Text=activeProfile.Name+(copy?" 副本":"")};
            var ok=SmallButton(copy?"另存为":"确定");
            var cancel=SmallButton("取消");
            ok.Anchor=cancel.Anchor=AnchorStyles.Top|AnchorStyles.Left;
            ok.Location=new Point(258,80);cancel.Location=new Point(346,80);
            ok.DialogResult=DialogResult.OK;cancel.DialogResult=DialogResult.Cancel;
            dialog.Controls.AddRange(new Control[]{new Label {Text="方案名称",AutoSize=true,Left=14,Top=9},edit,ok,cancel});
            dialog.AcceptButton=ok;dialog.CancelButton=cancel;
            edit.SelectAll();
            while(dialog.ShowDialog(this)==DialogResult.OK) {
                string name=edit.Text.Trim();
                var existing=FindProfile(name);
                if(name.Length==0 || (existing!=null && (copy || existing!=activeProfile))) {
                    MessageBox.Show(dialog,"请填写一个未使用的方案名称。","方案名称无效");continue;
                }
                if(copy) {
                    activeProfile=BasaltProfile.Create(name,BasaltSettings(false));
                    modelProfiles.Add(activeProfile);
                } else activeProfile.Name=name;
                PersistProfile("方案已保存");
                break;
            }
        }
    }

    void DeleteProfile()
    {
        if(activeProfile==null || modelProfiles.Count<2)return;
        if(MessageBox.Show(this,"删除方案“"+activeProfile.Name+"”？模型文件会保留。","删除方案",
            MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        int index=modelProfiles.IndexOf(activeProfile);
        modelProfiles.RemoveAt(index);
        ActivateProfile(modelProfiles[Math.Min(index,modelProfiles.Count-1)],false);
    }
}
