using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class Launcher
{
    static ListView MonitorTable(int[] shares,params string[] columns)
    {
        if(shares.Length!=columns.Length || Array.Exists(shares,n=>n<=0))
            throw new ArgumentException("每列需要一个正的宽度权重。","shares");
        var list=new ListView {Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,HideSelection=false};
        foreach(string name in columns) list.Columns.Add(name,1);
        int total=0;
        foreach(int share in shares)total+=share;
        int fittedWidth=-1;
        bool pending=false;
        // Changing a column may toggle a scrollbar and synchronously raise Resize.
        // Reserve its space from the outer width so those events cannot change the target.
        Action fit=()=>{
            if(!list.IsHandleCreated || list.IsDisposed || list.Disposing)return;
            int width=list.Width-2*SystemInformation.Border3DSize.Width-SystemInformation.VerticalScrollBarWidth-4;
            if(width<total || width==fittedWidth)return;
            int boundary=0,used=0;
            var widths=new int[shares.Length];
            for(int i=0;i<shares.Length;i++){
                boundary+=shares[i];
                int edge=width*boundary/total;
                widths[i]=edge-used;
                used=edge;
            }
            list.BeginUpdate();
            try {
                // Shrink first so a wider column never pushes the row past the viewport.
                for(int i=0;i<widths.Length;i++)
                    if(list.Columns[i].Width>widths[i])list.Columns[i].Width=widths[i];
                for(int i=0;i<widths.Length;i++)
                    if(list.Columns[i].Width<widths[i])list.Columns[i].Width=widths[i];
                fittedWidth=width;
            } finally {list.EndUpdate();}
        };
        // Finish the native size change before fitting, including restore from maximized.
        EventHandler schedule=(s,e)=>{
            if(pending || !list.IsHandleCreated || list.IsDisposed || list.Disposing)return;
            pending=true;
            list.BeginInvoke((Action)(()=>{try{fit();}finally{pending=false;}}));
        };
        list.HandleCreated+=(s,e)=>{fittedWidth=-1;pending=false;schedule(s,e);};
        list.Resize+=schedule;
        return list;
    }
    static void AddMetric(ListView view,params string[] cells) { view.Items.Add(new ListViewItem(cells)); }

    static async Task<string[]> NvidiaRows(string query)
    {
        var info=new ProcessStartInfo("nvidia-smi.exe",query+" --format=csv,noheader,nounits") {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true };
        using(var p=Process.Start(info)) {
            var read=p.StandardOutput.ReadToEndAsync();
            if(await Task.WhenAny(read,Task.Delay(5000))!=read) {
                if(!p.HasExited) p.Kill();
                throw new TimeoutException("读取 NVIDIA 设备超时。");
            }
            string output=await read;
            if(!p.WaitForExit(1000) || p.ExitCode!=0) throw new IOException("NVIDIA 驱动未提供进程列表。");
            return output.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
        }
    }
}
