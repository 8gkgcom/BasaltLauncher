using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class Launcher
{
    void AddSaveButton(FlowLayoutPanel bar)
    {
        var save=ActionButton("保存方案");
        Action persist=()=>{
            try {ModelHost.Save(BasaltSettings());if(server==null) SetState("参数已保存");}
            catch(Exception ex){MessageBox.Show(this,ex.Message,"保存失败");}
        };
        save.Click+=(s,e)=>persist();
        FormClosing+=(s,e)=>{
            if(ModelHost.KeepOriginal) return;
            if(server==null && !preparing)persist();
        };
        bar.Controls.Add(save);
    }

    void MakeSettings()
    {
        settings.Padding=new Padding(12,6,0,6);
        var grid=new TableLayoutPanel {Dock=DockStyle.Top,AutoSize=true,ColumnCount=4};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        const int first = 1;
        settings.AutoScroll = true;
        grid.SuspendLayout();
        gpu.Name="gpu";
        Field(grid,0,0,"模型方案",ProfilePicker(),3);
        Field(grid,first+0,0,"推理引擎",RuntimePicker(),3);
        Field(grid,first+1,0,"模型文件",ModelPicker(),3);
        var refresh=SmallButton("刷新");
        refresh.Click+=(s,e)=>ReadDesktopGpus();
        Field(grid,first+2,0,"推理显卡",PickerRow(gpu,refresh),3);
        Heading(grid,first+3,"推理参数");
        var contextBox=Choices("context","262144",new[]{"4096","8192","16384","32768","65536","131072","262144","524288","1048576"},null,128,1048576);
        var customLimits=SmallButton("自定义…");
        customLimits.Name="custom_limits";
        customLimits.Click+=(s,e)=>EditInferenceLimits();
        Field(grid,first+4,0,"上下文长度",PickerRow(contextBox,customLimits));
        Field(grid,first+4,2,"思考强度",Choices("effort","xhigh",new[]{"none","low","medium","high","xhigh"},new[]{"关闭","轻度","中等","深度","最高"}));
        var kv=Choices("kv","int8",new[]{"int8","fp16","k8v4","q4_0","nvfp4","nvfp4_stream"},
            new[]{"INT8","FP16","INT8 键 / INT4 值","INT4","NVFP4","NVFP4 · 32K 显存 + 系统内存"});
        Field(grid,first+5,0,"KV 缓存",kv);
        Field(grid,first+5,2,"并发请求",Choices("concurrency","1",new[]{"1","2","4","8","16","32","64"},null,1,64));
        Field(grid,first+6,0,"推测解码来源",Choices("drafter","auto",new[]{"auto","mtp","dflash2"},new[]{"自动识别模型内草稿器","MTP","DFlash2"}));
        Field(grid,first+6,2,"推测草稿长度",Choices("spec","8",new[]{"0","2","3","4","8"},new[]{"关闭","2 个词元","3 个词元","4 个词元","8 个词元"}));
        Field(grid,first+7,0,"视觉输入",Choices("vision","dynamic",new[]{"off","dynamic","cpu"},new[]{"关闭","主卡按需加载","CPU 编码"}));
        var reserveNote=new Label {AutoSize=true,Anchor=AnchorStyles.Left,ForeColor=Color.DimGray};
        grid.Controls.Add(reserveNote,2,first+7);
        grid.SetColumnSpan(reserveNote,2);
        var resident=Choices("resident","on",new[]{"on","off"},new[]{"常驻系统内存","引擎自动管理"});
        var exclusive=new CheckBox {Name="peer_exclusive",Text="副卡独占",AccessibleName="副卡专家独占",AutoSize=true,
            Checked=Stored("peer_exclusive","on")!="off",Enabled=false,
            Anchor=AnchorStyles.Right,Margin=new Padding(12,0,0,0)};
        values["peer_exclusive"]=()=>exclusive.Checked ? "on" : "off";
        Field(grid,first+8,0,"专家权重",PickerRow(resident,exclusive));
        resident.AccessibleName="专家权重";
        Field(grid,first+8,2,"词表读取",Choices("ple","direct",new[]{"direct","ram"},new[]{"直接读取磁盘","加载到内存"}));
        int row=first+9;
        var mainReserve=Choices("reserve","1024",
            new[]{"0","64","128","256","384","512","768","1024","1536","2048"},
            new[]{"0 MiB","64 MiB","128 MiB","256 MiB","384 MiB","512 MiB","768 MiB","1024 MiB","1536 MiB","2048 MiB"});
        var peerReserve=Choices("peer_reserve","auto",
            new[]{"auto","0","64","128","256","384","512","768","1024","1536","2048"},
            new[]{"引擎默认（600 MiB）","0 MiB","64 MiB","128 MiB","256 MiB","384 MiB","512 MiB","768 MiB","1024 MiB","1536 MiB","2048 MiB"});
        var customMemory=SmallButton("自定义…");
        customMemory.Name="custom_vram";
        Field(grid,row,0,"主卡显存预留",PickerRow(mainReserve,customMemory));
        SelectGpuChoice(mainReserve,Stored("reserve","1024"));
        SelectGpuChoice(peerReserve,Stored("peer_reserve","auto"));
        Field(grid,row++,2,"副卡显存预留",peerReserve);
        var ramReserve=MemoryReservePicker(true);
        Field(grid,row,0,"系统内存预留",ramReserve);
        var ramNote=new Label {AutoSize=true,Anchor=AnchorStyles.Left};
        grid.Controls.Add(ramNote,2,row++);
        grid.SetColumnSpan(ramNote,2);
        EventHandler updateRam=(s,e)=>{
            int mib=ConversationMemory.SystemReserve(values["ram_reserve"]());
            ramNote.ForeColor=mib<1024 ? Color.FromArgb(176,83,12) : Color.DimGray;
            ramNote.Text=mib==0 ? "已关闭内存保护，可能导致系统卡顿或分配失败。" :
                mib<1024 ? "预留较低，可能出现换页或内存不足。" :
                museModel ? "为系统和其他程序保留内存。" : "内存不足时，专家权重按需读盘。";
        };
        ramReserve.SelectedIndexChanged+=updateRam;
        updateRam(null,EventArgs.Empty);
        var tips=new ToolTip { AutoPopDelay=12000 };
        AddExpertPinOptions(grid,ref row,tips);
        Field(grid,row++,0,"组合方式",SecondaryModePicker(tips));
        var share=Choices("gpu_share","auto",ModelHost.HotShares);
        SelectGpuChoice(share,Stored("gpu_share","auto"));
        var workers=Choices("dual_workers","auto",ModelHost.DualWorkers,new[]{
            "自动 · 引擎分配","1 个 · 降低 CPU 占用","2 个","3 个","4 个","6 个","8 个"});
        var customShare=SmallButton("自定义…");
        customShare.Name="custom_share";
        Field(grid,row,0,"分配比例",PickerRow(share,customShare));
        var shareTitle=grid.Controls.OfType<Label>().Single(l=>l.Text=="分配比例");
        customMemory.Click+= (s,e)=>EditGpuSettings(mainReserve,peerReserve,share,false);
        customShare.Click+= (s,e)=>EditGpuSettings(mainReserve,peerReserve,share,true);
        Field(grid,row,2,"双卡 CPU 线程",workers);
        row++;
        var packPath=grid.Controls.Find("model_path",true).OfType<TextBox>().Single();
        var source=grid.Controls.Find("drafter",true).OfType<ComboBox>().Single();
        var window=grid.Controls.Find("spec",true).OfType<ComboBox>().Single();
        var vision=grid.Controls.Find("vision",true).OfType<ComboBox>().Single();
        var ple=grid.Controls.Find("ple",true).OfType<ComboBox>().Single();
        var running=grid.Controls.Find("concurrency",true).OfType<ComboBox>().Single();
        var normalKv=kv.Items.Cast<Option>().ToArray();
        var normalSource=source.Items.Cast<Option>().ToArray();
        var normalWindow=window.Items.Cast<Option>().ToArray();
        var normalVision=vision.Items.Cast<Option>().ToArray();
        var normalRunning=running.Items.Cast<Option>().ToArray();
        var museVision=normalVision.Where(o=>o.Value!="cpu").ToArray();
        var museSource=new[]{new Option("auto","DFlash 2 · 模型内置")};
        var museWindow=normalWindow.Concat(new[]{new Option("16","16 个词元")}).ToArray();
        var museKv=new[]{new Option("int8","INT8"),new Option("nvfp4","NVFP4"),new Option("fp8","FP8"),new Option("fp16","FP16")};
        var turingKv=museKv.Where(o=>o.Value=="int8" || o.Value=="nvfp4").ToArray();
        var turingRunning=normalRunning.Where(o=>o.Value=="1").ToArray();
        var mixKv=new[]{new Option("fp8","FP8"),new Option("fp16","FP16")};
        var mixSource=new[]{new Option("auto","DSpark · 模型内置")};
        var mixWindow=normalWindow.Concat(new[]{new Option("6","6 个词元")}).OrderBy(o=>int.Parse(o.Value)).ToArray();
        Action<ComboBox,Option[],string> setOptions=(box,options,defaultValue)=>{
            string value=Stored(box.Name,defaultValue);
            box.Items.Clear();
            box.Items.AddRange(options);
            box.SelectedItem=options.FirstOrDefault(o=>o.Value==value) ?? options.First(o=>o.Value==defaultValue);
        };
        var family=BasaltFamily.For(packPath.Text);
        EventHandler packChanged=(s,e)=>{
            family=BasaltFamily.For(packPath.Text);
            bool mix=family.Mix;
            museModel=family.Muse;
            if(family.AutoSpec) {
                var formats=family.Kv.Select(k=>new Option(k,k=="auto" ? "由模型管理" : k.ToUpperInvariant())).ToArray();
                setOptions(kv,formats,family.Kv[0]);
                setOptions(source,new[]{new Option("auto",family.Draft+" · 自动")},"auto");
                var sizes=new[]{new Option("auto","自动 · 按模型"),new Option("0","关闭")}
                    .Concat(Enumerable.Range(2,family.Window-1).Select(n=>new Option(n.ToString(),n+" 个词元"))).ToArray();
                setOptions(window,sizes,"auto");
            } else {
                setOptions(kv,museModel?museKv:mix?mixKv:normalKv,mix?"fp8":"int8");
                setOptions(source,museModel?museSource:mix?mixSource:normalSource,"auto");
                setOptions(window,museModel?museWindow:mix?mixWindow:normalWindow,museModel?"16":mix?"6":"8");
            }
            setOptions(vision,museModel?museVision:normalVision,family.AutoSpec?"off":"dynamic");
            setOptions(running,family.OneSlot?turingRunning:normalRunning,"1");
            kv.Enabled=family.Kv.Length>1;
            source.Enabled=resident.Enabled=family.Qwen;
            ple.Enabled=family.Ple;
            if(!family.Qwen) {
                resident.SelectedItem=resident.Items.Cast<Option>().First(o=>o.Value=="off");
                exclusive.Checked=false;
            }
            updateRam(null,EventArgs.Empty);
            tips.SetToolTip(kv,museModel ? "Muse 的 NVFP4 缓存只压缩全局注意力层。SM75 副卡可选 INT8、NVFP4，限单路并发。" :
                mix ? "DeepSeek 支持 FP8 和 FP16。FP8 可节省显存。" :
                family.AutoSpec ? family.Name+" · 按模型内核提供可用格式。" :
                "长上下文可选 NVFP4 混合缓存。每层保留 32K 个词元在显存，其余从锁页内存读取。建议单并发，会增加内存占用，精度和速度可能变化。");
            if(s!=null) {
                try { RefreshBasaltGpus(); }
                catch(Exception ex) { Write(log,ex.Message+Environment.NewLine); }
            }
        };
        packPath.TextChanged+=packChanged;
        packChanged(null,EventArgs.Empty);
        bool? shownSplit=null;
        bool updatingDual=false;
        EventHandler updateDual=(s,e)=>{
            if(updatingDual) return;
            var mode=gpu.SelectedItem as GpuMode;
            bool dual=mode!=null && mode.IsDual;
            bool hasPeer=mode!=null && mode.HasPeer;
            bool split=museModel || mode?.Split==true;
            bool builtIn=string.IsNullOrWhiteSpace(values["runtime_path"]());
            bool turing=museModel && mode!=null && mode.TuringPeer;
            if(museModel) {
                RestrictChoices(kv,turing?turingKv:museKv);
                if(turing || running.Items.Count==1) RestrictChoices(running,turing?turingRunning:normalRunning);
            }
            running.Enabled=!turing && !family.OneSlot;
            share.Enabled=customShare.Enabled=dual && (split || !family.PromptPeer);
            workers.Enabled=dual && !split && !family.PromptPeer;
            exclusive.Enabled=dual && !split && family.Qwen && values["resident"]()=="on";
            peerReserve.Enabled=hasPeer && ((!split && !family.PromptPeer) || (museModel && builtIn));
            if(shownSplit!=split) {
                shownSplit=split;
                shareTitle.Text=share.AccessibleName=split ? "分层比例" : "专家分配";
                SetGpuShares(share,split);
                tips.SetToolTip(share, split ? "主卡 ∶ 副卡。按目标显存占用比例分层，实际边界取整到模型层。手动比例不合适时可能无法加载，建议先用自动。" :
                    "主卡 ∶ 副卡。控制热门专家的分配比例，实际计算量随输入变化。");
            }
            string autoLabel=!hasPeer ? "自动" : !peerReserve.Enabled ? "内核自动管理" :
                "自动 · "+(museModel ? mode.MuseMargin : 600)+" MiB";
            if(((Option)peerReserve.Items[0]).Label!=autoLabel) {
                updatingDual=true;
                try { peerReserve.Items[0]=new Option("auto",autoLabel); }
                finally { updatingDual=false; }
            }
            int peerMiB;
            bool low=int.Parse(values["reserve"]())<256 ||
                     (peerReserve.Enabled && int.TryParse(values["peer_reserve"](),out peerMiB) && peerMiB<256);
            reserveNote.ForeColor=low ? Color.FromArgb(176,83,12) : Color.DimGray;
            reserveNote.Text=low ? "显存预留较低，可能出现卡顿或显存不足。" :
                mode==null ? "请选择受支持的 NVIDIA 主卡。" :
                !hasPeer ? "单卡模式仅使用主卡显存预留。" :
                !peerReserve.Enabled ? "此组合由内核管理副卡预留。" :
                split && dual && values["gpu_share"]()!="auto" ? "手动分层如显存不足，请改回自动。" :
                turing ? "SM75 副卡分层 · 单路 · INT8 或 NVFP4 KV" :
                museModel ? "按层分配，预留值对每张副卡生效。" :
                family.Mix ? "双卡 peer，建议两张卡各预留 1536 MiB。" :
                hasPeer ? "副卡预留按每张副卡单独计算。" : "单卡模式仅使用主卡显存预留。";
        };
        packPath.TextChanged+=updateDual;
        gpu.SelectedIndexChanged+=updateDual;
        resident.SelectedIndexChanged+=updateDual;
        mainReserve.SelectedIndexChanged+=updateDual;
        peerReserve.SelectedIndexChanged+=updateDual;
        share.SelectedIndexChanged+=(s,e)=>{if(share.SelectedItem!=null) updateDual(s,e);};
        updateDual(null,EventArgs.Empty);
        tips.SetToolTip(mainReserve,"0 MiB 表示不额外预留。内置引擎仍会为计算缓冲分配显存，实际可用空间还受驱动限制。");
        tips.SetToolTip(peerReserve,"选择多卡时生效。每张副卡使用这个预留值。选择引擎默认可沿用原来的分配策略。");
        tips.SetToolTip(ramReserve,"控制专家分配和运行时的系统内存保护。降低预留可增加专家驻留空间。0 MiB 会关闭加载和运行时的内存保护，仍受驱动、可提交内存和必要缓冲区限制。");
        tips.SetToolTip(exclusive,"双卡且专家权重常驻时生效。勾选后，副卡上的专家不再额外保留系统内存副本。取消勾选由引擎自动决定。");
        tips.SetToolTip(customMemory,"自定义主副卡预留的 MiB 数和双卡分配比例。");
        tips.SetToolTip(customLimits,"自定义上下文长度、并发请求、对话回复上限和采样候选数。");
        tips.SetToolTip(workers,"仅设置双卡模式下 CPU 专家池的工作线程数，另有主线程负责调度。");
        AddConversationOptions(grid,ref row,tips,ramReserve);
        Disposed+=(s,e)=>tips.Dispose();
        Heading(grid,row,"生成与服务");
        Field(grid,row+1,0,"对话回复上限",Choices("max_reply","0",new[]{"0","1024","4096","8192","16384","32768","65536","131072","262144","524288"},new[]{"自动 · 剩余上下文","1024","4096","8192","16384","32768","65536","131072","262144","524288"},0,1048575));
        Field(grid,row+1,2,"采样候选数",Choices("top_k","20",new[]{"0","1","10","20","40","64"},null,0,248320));
        Field(grid,row+2,0,"温度",Slider("temperature",1M,0,200));
        Field(grid,row+2,2,"采样累计概率",Slider("top_p",0.95M,1,100));
        Field(grid,row+3,0,"监听地址",Choices("listen","127.0.0.1",new[]{"127.0.0.1","0.0.0.0"},new[]{"127.0.0.1 · 本机","0.0.0.0 · 所有网卡"}));
        int n;
        const string defaultPort="8080";
        var port=new NumericUpDown {Name="port",Minimum=1,Maximum=65535,Dock=DockStyle.Fill};
        port.Value=int.TryParse(Stored("port",defaultPort),out n) && n>0 && n<=65535 ? n : int.Parse(defaultPort);
        values["port"]=()=>port.Value.ToString(ModelHost.Invariant);
        Field(grid,row+3,2,"端口",port);
        var model=new TextBox {Name="api_model",Text=Stored("api_model",ModelHost.DefaultApiModel),Dock=DockStyle.Fill};
        var key=new TextBox {Name="api_key",Text=Stored("api_key",ModelHost.DefaultApiKey),Dock=DockStyle.Fill,UseSystemPasswordChar=true};
        tips.SetToolTip(key,"默认密钥为公开示例值。开启局域网访问前，请改成自己的密钥。");
        values["api_model"]=()=>model.Text.Trim();values["api_key"]=()=>key.Text.Trim();
        Field(grid,row+4,0,"API 模型 ID",model);Field(grid,row+4,2,"API 密钥",key);
        var hint=new Label {AutoSize=true,ForeColor=System.Drawing.Color.DimGray,
            Text="回复上限用于启动器内的对话，包含思考内容。外部客户端按请求参数控制。"};
        grid.Controls.Add(hint,0,row+5);grid.SetColumnSpan(hint,4);
        tips.SetToolTip(grid.Controls.Find("max_reply",true).Single(),hint.Text);
        ArrangeStartupSettings(grid,reserveNote,ramNote,tips);
    }
}
