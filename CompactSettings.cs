using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class Launcher
{
    static (int Min,int Max) LimitBounds(string key) => key switch {
        "context"=>(128,1048576), "concurrency"=>(1,64), "max_reply"=>(0,1048575), "top_k"=>(0,248320),
        _=>throw new ArgumentOutOfRangeException(nameof(key))
    };

    static void SelectLimit(ComboBox box,int n)
    {
        var bounds=LimitBounds(box.Name);
        if(n<bounds.Min || n>bounds.Max) return;
        string raw=n.ToString(ModelHost.Invariant);
        var item=box.Items.OfType<Option>().FirstOrDefault(o=>o.Value==raw);
        if(item==null) {
            string label=box.Name is "context" or "max_reply" ? n.ToString("N0",ModelHost.Invariant)+" 个词元" : raw;
            item=new Option(raw,label);
            box.Items.Add(item);
        }
        box.SelectedItem=item;
    }

    void EditInferenceLimits()
    {
        using var dialog=new Form { Text="自定义推理参数",Font=Font,ShowInTaskbar=false,
            StartPosition=FormStartPosition.CenterParent,AutoScaleMode=AutoScaleMode.Dpi,
            AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,FormBorderStyle=FormBorderStyle.FixedDialog,
            MinimizeBox=false,MaximizeBox=false,BackColor=Color.White,ForeColor=Ink };
        var grid=new TableLayoutPanel { AutoSize=true,ColumnCount=2,Padding=new Padding(15),Dock=DockStyle.Fill };
        dialog.Controls.Add(grid);
        var fields=new Dictionary<ComboBox,NumericUpDown>();
        NumericUpDown Add(string id,string caption) {
            var box=(ComboBox)settings.Controls.Find(id,true).Single();
            var bounds=LimitBounds(id);
            var input=new NumericUpDown { Minimum=bounds.Min,Maximum=bounds.Max,Value=int.Parse(values[id]()),
                Enabled=box.Enabled,ThousandsSeparator=true,AccessibleName=caption,Width=155,Margin=new Padding(6) };
            grid.Controls.Add(new Label {Text=caption,AutoSize=true,Anchor=AnchorStyles.Left},0,fields.Count);
            grid.Controls.Add(input,1,fields.Count);
            fields.Add(box,input);
            return input;
        }
        var context=Add("context","上下文长度（词元）");
        Add("concurrency","并发请求");
        var reply=Add("max_reply","对话回复上限（0 为自动）");
        Add("top_k","采样候选数（Top K）");
        var hint=new Label {AutoSize=true,Margin=new Padding(3,8,3,8)};
        grid.Controls.Add(hint,0,4); grid.SetColumnSpan(hint,2);
        var buttons=new FlowLayoutPanel {AutoSize=true,Anchor=AnchorStyles.Right,WrapContents=false};
        var ok=SmallButton("确定");
        var cancel=SmallButton("取消");
        ok.DialogResult=DialogResult.OK; cancel.DialogResult=DialogResult.Cancel;
        buttons.Controls.AddRange(new Control[]{ok,cancel});
        grid.Controls.Add(buttons,0,5); grid.SetColumnSpan(buttons,2);
        dialog.AcceptButton=ok; dialog.CancelButton=cancel;
        void ValidateLimits() {
            ok.Enabled=reply.Value<context.Value;
            hint.ForeColor=ok.Enabled ? Color.DimGray : Color.FromArgb(176,83,12);
            hint.Text=ok.Enabled ? "自动回复上限会使用当前对话的剩余上下文。" : "回复上限应小于上下文长度。";
        }
        context.ValueChanged+=(s,e)=>ValidateLimits();
        reply.ValueChanged+=(s,e)=>ValidateLimits();
        ValidateLimits();
        if(dialog.ShowDialog(this)!=DialogResult.OK) return;
        foreach(var pair in fields) if(pair.Value.Enabled) SelectLimit(pair.Key,(int)pair.Value.Value);
    }

    // This is a second view of the GPU picker. One UUID selection drives both controls and the saved profile.
    ComboBox SecondaryModePicker(ToolTip tips)
    {
        var picker=Combo();
        picker.Name="card2_mode";
        bool syncing=false;
        void Sync()
        {
            var selected=gpu.SelectedItem as GpuMode;
            syncing=true;
            picker.BeginUpdate();
            try {
                picker.Items.Clear();
                if(selected==null) {
                    picker.Items.Add(new Option("","等待选择主卡"));
                    picker.SelectedIndex=0;
                } else {
                    string primary=selected.Devices.Split(',')[0];
                    foreach(var mode in gpu.Items.OfType<GpuMode>().Where(m=>m.Devices.Split(',')[0]==primary)) {
                        string label=mode.PeerLabel==null ? "关闭 · 仅主卡" :
                            (mode.Split ? "分层" : mode.PeerRole)+" · "+mode.PeerLabel;
                        int index=picker.Items.Add(new Option(mode.Id,label));
                        if(mode==selected) picker.SelectedIndex=index;
                    }
                }
                picker.Enabled=picker.Items.Count>1;
            } finally { picker.EndUpdate(); syncing=false; }
        }
        gpu.SelectedIndexChanged+=(s,e)=>Sync();
        picker.SelectedIndexChanged+=(s,e)=>{
            if(syncing || picker.SelectedItem is not Option option) return;
            var match=gpu.Items.OfType<GpuMode>().FirstOrDefault(m=>m.Id==option.Value);
            if(match!=null && match!=gpu.SelectedItem) gpu.SelectedItem=match;
        };
        tips.SetToolTip(picker,"保留当前主卡，选择副卡或切回单卡。分层把连续的模型层放到不同卡上。专家协作只将部分专家交给副卡。");
        Sync();
        return picker;
    }

    // Move the existing editors, keeping their values, change handlers, and profile bindings.
    void ArrangeStartupSettings(TableLayoutPanel source, Label vram, Label ram, ToolTip tips)
    {
        settings.Padding=Padding.Empty;
        settings.BackColor=Color.White;
        var panel=new Panel { Dock=DockStyle.Top, Margin=Padding.Empty, BackColor=Color.White };
        var top=new TableLayoutPanel { Dock=DockStyle.Top, ColumnCount=4,RowCount=3,Margin=Padding.Empty };
        var body=new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=6,RowCount=13,Margin=Padding.Empty };
        panel.SuspendLayout(); top.SuspendLayout(); body.SuspendLayout();
        panel.Controls.Add(body);
        panel.Controls.Add(top);
        settings.Controls.Add(panel);
        var editors=new List<Control>();
        var titles=new List<Control>();
        var notes=new List<Label>();
        var labels=new List<Label>();
        var fields=new Dictionary<string,(Label caption,Control editor)>();
        for(int i=0;i<3;i++) top.RowStyles.Add(new RowStyle(SizeType.Absolute,34));
        for(int i=0;i<13;i++) body.RowStyles.Add(new RowStyle(SizeType.Absolute,34));
        for(int i=0;i<2;i++){
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,86));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,i==0 ? 55 : 45));
        }
        for(int i=0;i<3;i++){
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,100));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/3));
        }
        // Field() assigns both the caption and editor explicit cell coordinates.
        var all=source.Controls.Cast<Control>().ToArray();
        foreach(var editor in all.Where(c=>source.GetColumn(c) is 1 or 3)){
            var caption=all.OfType<Label>().Single(c=>source.GetRow(c)==source.GetRow(editor)
                                                     && source.GetColumn(c)==source.GetColumn(editor)-1);
            string id=editor.Name.Length>0 ? editor.Name : editor.Controls[0].Name;
            fields.Add(id,(caption,editor));
        }
        void Place(TableLayoutPanel grid,int column,int row,string id,int span=1)
        {
            var (caption,editor)=fields[id];
            fields.Remove(id);
            labels.Add(caption);
            editors.Add(editor);
            caption.ForeColor=Ink;
            caption.Margin=editor.Margin=Padding.Empty;
            editor.Dock=DockStyle.None;
            editor.Anchor=AnchorStyles.Left|AnchorStyles.Right;
            if(editor is TableLayoutPanel table) table.AutoSize=false;
            grid.Controls.Add(caption,column,row);
            grid.Controls.Add(editor,column+1,row);
            grid.SetColumnSpan(editor,span);
        }
        void Section(int column,int row,string title)
        {
            var strip=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty };
            strip.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            strip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            strip.Controls.Add(new Label {AutoSize=true,Text=title,ForeColor=Green,Anchor=AnchorStyles.Left,
                Font=new Font(Font,FontStyle.Bold), Margin=new Padding(0,0,9,0)},0,0);
            strip.Controls.Add(new Panel {Height=1,BackColor=Color.FromArgb(201,220,218),
                Anchor=AnchorStyles.Left|AnchorStyles.Right, Margin=Padding.Empty},1,0);
            body.Controls.Add(strip,column,row);
            body.SetColumnSpan(strip,2);
            titles.Add(strip);
        }
        void Note(Label label,int column,int row,int rows=1)
        {
            label.AutoSize=false;
            label.AutoEllipsis=true;
            label.TextAlign=ContentAlignment.MiddleLeft;
            label.Dock=DockStyle.Fill;
            label.UseMnemonic=false;
            label.Margin=Padding.Empty;
            body.Controls.Add(label,column,row);
            body.SetColumnSpan(label,2);
            body.SetRowSpan(label,rows);
            notes.Add(label);
        }
        Place(top,0,0,"model_profile");
        Place(top,2,0,"runtime_path");
        Place(top,0,1,"model_path",3);
        Place(top,0,2,"gpu",3);
        Section(0,0,"推理参数");
        Section(2,0,"显存、内存与专家");
        Section(4,0,"多对话 KV 缓存");
        Section(0,8,"生成与采样");
        Section(2,8,"卡 2 · 副卡设置");
        Section(4,8,"API 服务");
        string[][] columns={
            ["context","effort","kv","concurrency","vision","drafter","spec"],
            ["reserve","ram_reserve","ple","resident","expert_pin_percent"],
            ["conversation_mib","conversation_slots","conversation_floor","conversation_eviction"],
            ["max_reply","top_k","temperature","top_p"],
            ["card2_mode","peer_reserve","gpu_share","dual_workers"],
            ["listen","port","api_model","api_key"]
        };
        for(int block=0;block<columns.Length;block++)
            for(int i=0;i<columns[block].Length;i++)
                Place(body,2*(block%3),(block<3?1:9)+i,columns[block][i]);
        Note((Label)source.Controls["expert_note"],2,6);
        Note(vram,2,7);
        Note(ram,4,7);
        Note((Label)source.Controls["memory_note"],4,5,2);
        if(fields.Count!=0) throw new InvalidOperationException("缺少启动参数布局 "+string.Join(", ",fields.Keys));
        source.Dispose();
        foreach(var editor in editors){
            var combo=editor as ComboBox ?? editor.Controls.OfType<ComboBox>().FirstOrDefault();
            if(combo==null)continue;
            combo.DropDown+=(s,e)=>{
                int width=combo.Items.Cast<object>().Select(o=>TextRenderer.MeasureText(o.ToString(),combo.Font).Width)
                    .DefaultIfEmpty(0).Max()+SystemInformation.VerticalScrollBarWidth+12;
                combo.DropDownWidth=Math.Min(Screen.FromControl(combo).WorkingArea.Width,Math.Max(combo.Width,width));
            };
        }
        foreach(var label in notes.Take(3)) {
            tips.SetToolTip(label,label.Text);
            label.TextChanged+=(s,e)=>tips.SetToolTip(label,label.Text);
        }
        body.ResumeLayout(false);top.ResumeLayout(false);panel.ResumeLayout(true);
        Load+=(s,e)=>{
            Rectangle work=Screen.FromControl(this).WorkingArea;
            int Px(int n)=>(int)Math.Round(n*DeviceDpi/96d);
            bool small=work.Height<Px(695) || work.Width<Px(1150);
            bool narrow=work.Width<Px(940);
            bool shortScreen=work.Height<Px(530);
            bool compact=work.Height<Px(456);
            if(small) panel.Font=new Font(Font.FontFamily,compact?7.5f:shortScreen?8.5f:9f,FontStyle.Regular);
            if(compact) {
                foreach(var section in titles) section.Controls[0].Font=new Font(panel.Font,FontStyle.Bold);
                tabs.Font=new Font(Font.FontFamily,8.5f,FontStyle.Regular);
            }
            if(narrow){
                // Keep the full descriptions available to assistive technology and on hover.
                foreach(var label in labels){
                    string name=label.Text;
                    label.Text=name switch {
                        "主卡显存预留"=>"主卡预留", "副卡显存预留"=>"副卡预留",
                        "系统内存预留"=>"内存预留", "专家锁页上限"=>"锁页上限",
                        "双卡热门专家"=>"专家分配", "双卡 CPU 线程"=>"双卡线程",
                        "推测解码来源"=>"草稿来源", "推测草稿长度"=>"草稿长度",
                        "暂存容量上限"=>"容量上限", "暂存对话上限"=>"对话上限",
                        "缓存预留内存"=>"缓存预留", "缓存淘汰策略"=>"淘汰策略",
                        "对话回复上限"=>"回复上限", "采样候选数"=>"Top K",
                        "采样累计概率"=>"Top P", "上下文长度"=>"上下文", _=>name
                    };
                    if(label.Text!=name) tips.SetToolTip(label,name);
                }
                foreach(var box in new[]{"resident","conversation_mib"}){
                    var combo=(ComboBox)body.Controls.Find(box,true).Single();
                    for(int i=0;i<combo.Items.Count;i++){
                        var item=(Option)combo.Items[i];
                        string caption=(box,item.Value) switch {
                            ("resident","on")=>"内存常驻", ("resident","off")=>"自动管理",
                            ("conversation_mib","auto")=>"自动分配", ("conversation_mib","0")=>"不暂存",
                            _=>item.Label
                        };
                        if(caption!=item.Label) combo.Items[i]=new Option(item.Value,caption);
                    }
                }
            }
            if(shortScreen) {
                var file=top.GetControlFromPosition(1,1);
                var card=top.GetControlFromPosition(1,2);
                var caption=top.GetControlFromPosition(0,2);
                top.SuspendLayout();
                top.SetColumnSpan(file,1);
                top.SetColumnSpan(card,1);
                top.SetCellPosition(caption,new TableLayoutPanelCellPosition(2,1));
                top.SetCellPosition(card,new TableLayoutPanelCellPosition(3,1));
                top.RowCount=2;
                top.RowStyles.RemoveAt(2);
                top.ResumeLayout();
                tabs.Padding=new Point(8,compact ? 1 : 3);
                var header=(TableLayoutPanel)Controls.Find("launcherHeader",true).Single();
                header.Padding=new Padding(Px(8),0,Px(8),0);
                var title=(Label)header.Controls["launcherTitle"];
                title.Font=new Font("Segoe UI",compact?12:14,FontStyle.Bold);
                tabs.Parent.Margin=new Padding(Px(6),Px(2),Px(6),Px(2));
                var path=(TextBox)file.Controls["model_path"];
                tips.SetToolTip(path,path.Text);
                path.TextChanged+=(s,e)=>tips.SetToolTip(path,path.Text);
            }
            foreach(var btn in editors.SelectMany(c=>c.Controls.OfType<Button>())){
                btn.MinimumSize=new Size(Px(compact?54:small?62:74),Px(compact?19:small?23:27));
                btn.Padding=new Padding(Px(small?3:6),0,Px(small?3:6),0);
                btn.Margin=new Padding(Px(5),0,0,0);
            }
            int pad=Px(small?7:14);
            int gap=Px(small?10:22);
            int edge=Px(compact?1:small?3:8);
            panel.Padding=new Padding(pad,edge,pad,edge);
            top.ColumnStyles[0].Width=Px(small?65:78);
            top.ColumnStyles[2].Width=Px(small?65:78);
            foreach(Control c in top.Controls)
                if(top.GetColumn(c)==1 && top.GetColumnSpan(c)==1) c.Margin=new Padding(0,0,gap,0);
            int labelWidth=labels.Max(l=>TextRenderer.MeasureText(l.Text,l.Font).Width)+Px(small?3:7);
            for(int c=0;c<3;c++) body.ColumnStyles[c*2].Width=labelWidth;
            foreach(Control child in body.Controls){
                if(body.GetColumn(child)+body.GetColumnSpan(child)<6 &&
                   (body.GetColumnSpan(child)==2 || body.GetColumn(child)%2==1))
                    child.Margin=new Padding(0,0,gap,0);
            }
            int natural=Math.Max(gpu.PreferredHeight,editors.Where(c=>c is TextBox or NumericUpDown)
                                .Max(c=>c.GetPreferredSize(Size.Empty).Height));
            int button=editors.SelectMany(c=>c.Controls.OfType<Button>())
                .Max(c=>c.GetPreferredSize(Size.Empty).Height);
            int pick=Math.Max(natural,button);
            if(compact) {
                pick=natural;
                foreach(var btn in editors.SelectMany(c=>c.Controls.OfType<Button>())) {
                    string original=btn.Text;
                    btn.Text=original switch {
                        "另存为…"=>"另存", "重命名…"=>"改名", "删除方案"=>"删除",
                        "选择目录…"=>"目录", "选择文件…"=>"文件","自定义…"=>"自定义", _=>original
                    };
                    if(btn.Text!=original) { btn.AccessibleName=original; tips.SetToolTip(btn,original); }
                    btn.Padding=Padding.Empty;
                    btn.AutoSize=false;
                    btn.Size=new Size(Math.Max(btn.MinimumSize.Width,TextRenderer.MeasureText(btn.Text,btn.Font).Width+Px(15)),natural);
                }
            }
            int heading=titles.Max(t=>t.Controls[0].GetPreferredSize(Size.Empty).Height)+Px(compact?1:3);
            foreach(var table in editors.OfType<TableLayoutPanel>()){
                table.Height=table is PickerPanel ? pick : natural;
            }
            // Select the largest spacing that fits the actual non-client area, tabs and taskbar.
            MinimumSize=Size.Empty;
            Width=Math.Min(work.Width,Px(1320));
            PerformLayout();
            tabs.PerformLayout();
            int chrome=Height-settings.ClientSize.Height;
            int rows=top.RowCount+13;
            int field=compact ? gpu.PreferredHeight : natural;
            int baseHeight=2*edge+(top.RowCount+2)*pick+7*field+2*natural+2*heading;
            bool omitTopHeading=compact && work.Height-chrome<baseHeight;
            if(omitTopHeading) {
                foreach(var title in titles.Take(3)) title.Visible=false;
                baseHeight-=heading;
            }
            int spacing=Math.Clamp((work.Height-chrome-baseHeight-Px(8))/rows,0,Px(8));
            int topHeight=top.RowCount*(pick+spacing);
            top.Height=topHeight;
            foreach(RowStyle style in top.RowStyles) style.Height=pick+spacing;
            for(int i=0;i<13;i++) {
                int h=i switch {
                    0 when omitTopHeading=>0, 0 or 8=>heading, 1 or 11=>pick,
                    10 or 12=>natural, _=>field
                };
                body.RowStyles[i].Height=h+spacing;
            }
            int content=baseHeight+rows*spacing;
            panel.Height=content;
            MinimumSize=new Size(Math.Min(work.Width,Px(990)),Math.Min(work.Height,Px(500)));
            Height=Math.Min(work.Height,chrome+content+Px(5));
            Location=new Point(work.Left+(work.Width-Width)/2,work.Top+(work.Height-Height)/2);
            settings.AutoScrollMinSize=new Size(0,content);
            settings.AutoScrollPosition=Point.Empty;
        };
    }
}
