using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class Launcher
{
    static void SelectGpuChoice(ComboBox box,string raw)
    {
        var item=box.Items.OfType<Option>().FirstOrDefault(o=>o.Value==raw);
        if(item==null) {
            if(box.Name=="gpu_share") {
                if(!ModelHost.ValidShare(raw)) { box.SelectedIndex=0; return; }
                item=new Option(raw,raw.Replace(","," ∶ "));
            } else {
                if(!int.TryParse(raw,NumberStyles.None,ModelHost.Invariant,out int mib)) return;
                item=new Option(raw,mib+" MiB");
            }
            box.Items.Add(item);
        }
        box.SelectedItem=item;
    }

    static void SetGpuShares(ComboBox box,bool split)
    {
        string current=(box.SelectedItem as Option)?.Value ?? "auto";
        box.BeginUpdate();
        try {
            box.Items.Clear();
            foreach(string ratio in split ? ModelHost.SplitShares : ModelHost.HotShares)
                box.Items.Add(new Option(ratio,ratio=="auto" ? (split ? "自动 · 按显存" : "自动 · 主卡优先") :
                    ratio.Replace(","," ∶ ")));
            SelectGpuChoice(box,current);
        } finally { box.EndUpdate(); }
    }

    void EditGpuSettings(ComboBox main,ComboBox peer,ComboBox ratio,bool focusRatio)
    {
        var mode=gpu.SelectedItem as GpuMode;
        using var dialog=new Form { Text="自定义显存与双卡分配",Font=Font,ShowInTaskbar=false,
            StartPosition=FormStartPosition.CenterParent,AutoScaleMode=AutoScaleMode.Dpi,
            AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,FormBorderStyle=FormBorderStyle.FixedDialog,
            MinimizeBox=false,MaximizeBox=false,BackColor=Color.White,ForeColor=Ink };
        var grid=new TableLayoutPanel { AutoSize=true,ColumnCount=3,Padding=new Padding(15),Dock=DockStyle.Fill };
        dialog.Controls.Add(grid);
        void Line(int row,string text,Color color) {
            var label=new Label {Text=text,UseMnemonic=false,AutoSize=true,MaximumSize=new Size(480,0),ForeColor=color,
                Margin=new Padding(3,6,3,9)};
            grid.Controls.Add(label,0,row);
            grid.SetColumnSpan(label,3);
        }
        NumericUpDown Input(int row,string text,long n,int min,int step) {
            var input=new NumericUpDown { Minimum=min,Maximum=int.MaxValue,Value=n,Increment=step,
                Width=138,AccessibleName=text,Anchor=AnchorStyles.Left|AnchorStyles.Right,Margin=new Padding(6) };
            grid.Controls.Add(new Label {Text=text,AutoSize=true,Anchor=AnchorStyles.Left},0,row);
            grid.Controls.Add(input,1,row);
            return input;
        }
        CheckBox Automatic(int row,bool enabled,bool auto) {
            var check=new CheckBox {Text="自动",AutoSize=true,Enabled=enabled,Checked=auto,Anchor=AnchorStyles.Left};
            grid.Controls.Add(check,2,row);
            return check;
        }
        Line(0,mode?.Name.Replace("NVIDIA ","") ?? "未选择显卡，可预设主卡显存预留。",Green);
        var a=Input(1,"主卡预留（MiB）",int.Parse(values["reserve"]()),0,64);
        string reserve=values["peer_reserve"]();
        var b=Input(2,"副卡预留（MiB）",reserve=="auto" ? (museModel ? mode?.MuseMargin ?? 512 : 600) : int.Parse(reserve),0,64);
        var autoPeer=Automatic(2,peer.Enabled,reserve=="auto");
        string share=values["gpu_share"]();
        var parts=(share=="auto" ? "1,1" : share).Split(',');
        var left=Input(3,"主卡权重",int.Parse(parts[0]),1,1);
        var right=Input(4,"副卡权重",int.Parse(parts[1]),1,1);
        var autoRatio=Automatic(3,ratio.Enabled,share=="auto");
        void UpdateFields() {
            b.Enabled=peer.Enabled && !autoPeer.Checked;
            left.Enabled=right.Enabled=ratio.Enabled && !autoRatio.Checked;
        }
        autoPeer.CheckedChanged+=(s,e)=>UpdateFields();
        autoRatio.CheckedChanged+=(s,e)=>UpdateFields();
        UpdateFields();
        string help=!ratio.Enabled ? "选择两张显卡后可设置主副卡比例。" :
            mode.Split ? "按目标占用比例分层，例如主卡 6、副卡 5。若模型无法装入，请改用自动分层。" :
            "权重决定热门专家的分配比例，例如主卡 7、副卡 3。实际负载随请求变化。";
        if(mode?.HasPeer==true && !peer.Enabled) help+=" 当前分层内核自行管理副卡预留。";
        Line(5,help,Color.DimGray);
        var buttons=new FlowLayoutPanel {AutoSize=true,Anchor=AnchorStyles.Right,WrapContents=false};
        var ok=SmallButton("确定");
        var cancel=SmallButton("取消");
        ok.DialogResult=DialogResult.OK;
        cancel.DialogResult=DialogResult.Cancel;
        buttons.Controls.AddRange(new Control[]{ok,cancel});
        grid.Controls.Add(buttons,0,6);
        grid.SetColumnSpan(buttons,3);
        dialog.AcceptButton=ok; dialog.CancelButton=cancel;
        dialog.Shown+=(s,e)=>{ if(focusRatio) { if(autoRatio.Checked) autoRatio.Focus(); else left.Focus(); } };
        if(dialog.ShowDialog(this)!=DialogResult.OK) return;
        string Value(NumericUpDown n)=>((int)n.Value).ToString(ModelHost.Invariant);
        SelectGpuChoice(main,Value(a));
        if(peer.Enabled) SelectGpuChoice(peer,autoPeer.Checked ? "auto" : Value(b));
        if(ratio.Enabled) SelectGpuChoice(ratio,autoRatio.Checked ? "auto" : Value(left)+","+Value(right));
    }
}
