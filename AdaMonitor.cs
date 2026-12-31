using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Net.Http;

internal sealed partial class Launcher
{
    readonly TabPage[] adaPages={new TabPage("请求统计"),new TabPage("硬件监控"),
        new TabPage("显卡进程"),new TabPage("API 请求详情")};
    readonly string[] adaSections={"req","hw",null,"api"};
    readonly Label adaNotice=new Label {AutoSize=true,Anchor=AnchorStyles.Left};
    MonitorWeb dashboardView;
    bool monitorOpening;
    readonly Panel adaMonitorPanel=new Panel {Dock=DockStyle.Fill};
    readonly ListView adaProcessList=MonitorTable(new[]{42,10,48},"显卡","PID","程序");
    readonly Label adaProcessNotice=new Label {AutoSize=true,Anchor=AnchorStyles.Left};
    readonly Button adaProcessRefresh=SmallButton("刷新");
    readonly Timer adaProcessTimer=new Timer {Interval=5000};
    bool readingAdaProcesses;

    // A second launcher can monitor a running local Basalt without owning it.
    // A health check never sends the launcher's API key or follows redirects.
    readonly HttpClient monitorHealth=new HttpClient(new HttpClientHandler {
        UseProxy=false, AllowAutoRedirect=false, UseCookies=false
    }) {Timeout=TimeSpan.FromSeconds(1.5), MaxResponseContentBufferSize=16384};
    readonly Timer monitorTimer=new Timer {Interval=4000};
    System.Diagnostics.Process monitorService;
    string externalMonitor;
    bool checkingMonitor;

    string LocalMonitorAddress()
    {
        int port;
        if(!int.TryParse(values["port"](),out port) || port<1 || port>65535)return null;
        return "http://127.0.0.1:"+port;
    }

    string MonitorAddress()
    {
        if(server!=null)return !stopping && (ready || monitorService==server) ? url : null;
        return !preparing && externalMonitor==LocalMonitorAddress() ? externalMonitor : null;
    }

    async Task FindLocalMonitor()
    {
        if(checkingMonitor || server!=null || preparing || IsDisposed || Disposing)return;
        string address=LocalMonitorAddress();
        if(address==null)return;
        checkingMonitor=true;
        bool found=false;
        try {
            string response=await monitorHealth.GetStringAsync(address+"/health");
            var state=json.Deserialize<Dictionary<string,object>>(response);
            found=state!=null && Str(state,"service")=="basalt";
        } catch(HttpRequestException){} catch(TaskCanceledException){} catch(ArgumentException){}
          catch(InvalidOperationException){}
        finally {checkingMonitor=false;}
        if(IsDisposed || Disposing || server!=null || preparing || address!=LocalMonitorAddress())return;
        externalMonitor=found ? address : null;
        UpdateMonitorTab();
    }

    void AddGpuProcessTab()
    {
        var layout=new TableLayoutPanel {Dock=DockStyle.Fill,RowCount=2,ColumnCount=1,Padding=new Padding(6)};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        var toolbar=new FlowLayoutPanel {Dock=DockStyle.Fill,AutoSize=true};
        toolbar.Controls.AddRange(new Control[]{adaProcessRefresh,adaProcessNotice});
        layout.Controls.Add(toolbar,0,0);
        layout.Controls.Add(adaProcessList,0,1);
        adaPages[2].Controls.Add(layout);
        adaProcessRefresh.Click+=async(s,e)=>await RefreshAdaProcesses();
        adaProcessTimer.Tick+=async(s,e)=>await RefreshAdaProcesses();
        FormClosed+=(s,e)=>adaProcessTimer.Dispose();
    }

    async Task RefreshAdaProcesses()
    {
        if(readingAdaProcesses || IsDisposed || Disposing)return;
        readingAdaProcesses=true;
        adaProcessRefresh.Enabled=false;
        adaProcessNotice.Text="正在读取显卡进程…";
        try {
            var rows=await Task.Run(()=>NvidiaMonitor.Processes());
            if(IsDisposed || Disposing)return;
            adaProcessList.BeginUpdate();
            try {
                adaProcessList.Items.Clear();
                foreach(var row in rows){
                    AddMetric(adaProcessList,row);
                }
            }finally{adaProcessList.EndUpdate();}
            adaProcessNotice.Text=(adaProcessList.Items.Count==0 ? "暂无计算进程" : "共 "+adaProcessList.Items.Count+" 条进程记录")+
                " · 每 5 秒自动刷新 · 更新于 "+DateTime.Now.ToString("HH:mm:ss");
        }catch(Exception ex){
            if(!IsDisposed && !Disposing)adaProcessNotice.Text="读取失败 · "+ex.GetBaseException().Message;
        }finally{
            readingAdaProcesses=false;
            if(!IsDisposed && !Disposing)adaProcessRefresh.Enabled=true;
        }
    }

    void AddMonitorTab()
    {
        AddGpuProcessTab();
        var layout=new TableLayoutPanel {Dock=DockStyle.Fill,RowCount=2,ColumnCount=1};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        var toolbar=new FlowLayoutPanel {Dock=DockStyle.Fill,AutoSize=true};
        toolbar.Controls.Add(adaNotice);
        layout.Controls.Add(toolbar,0,0);
        adaMonitorPanel.Controls.Add(layout);
        toolbar.Margin=Padding.Empty;
        monitorTimer.Tick+=async(s,e)=>await FindLocalMonitor();
        FormClosed+=(s,e)=>{monitorTimer.Dispose();monitorHealth.Dispose();};
        tabs.SelectedIndexChanged+=async(s,e)=>{
            monitorTimer.Stop();
            if(tabs.SelectedTab==adaPages[2]){
                adaProcessTimer.Start();
                await RefreshAdaProcesses();
                return;
            }
            adaProcessTimer.Stop();
            if(!adaPages.Contains(tabs.SelectedTab))return;
            tabs.SelectedTab.Controls.Add(adaMonitorPanel);
            monitorTimer.Start();
            if(server==null && !preparing){
                await FindLocalMonitor();
                if(IsDisposed || Disposing || !monitorTimer.Enabled)return;
            }
            if(dashboardView==null && !monitorOpening){
                monitorOpening=true;adaNotice.Text="正在打开监控…";
                MonitorWeb view=null;
                try {
                    if(MonitorAddress()==null){
                        string runtime=values["runtime_path"]();
                        await Task.Run(()=>ModelHost.MonitorFolder(runtime));
                    }
                    if(IsDisposed || Disposing)return;
                    view=new MonitorWeb();
                    layout.Controls.Add(view,0,1);
                    view.SectionChanged+=section=>{
                        int index=Array.IndexOf(adaSections,section);
                        if(index>=0 && !IsDisposed && !Disposing && monitorTimer.Enabled)
                            tabs.SelectedTab=adaPages[index];
                    };
                    await view.Initialize(()=>ModelHost.MonitorFolder(values["runtime_path"]()),
                        MonitorAddress,()=>server!=null && MonitorAddress()!=null ? apiKey : null);
                    if(IsDisposed)return;
                    dashboardView=view;
                } catch(Exception ex) {
                    if(view!=null) view.Dispose();
                    BasaltStartup.Note("加载网页监控失败",ex);
                    if(!IsDisposed) {
                        adaNotice.Visible=true;
                        adaNotice.Text=ex.GetType().Name=="WebView2RuntimeNotFoundException" ||
                            ex.GetBaseException().GetType().Name=="WebView2RuntimeNotFoundException"
                            ? "网页监控需要 Microsoft Edge WebView2 运行时。仍可使用启动参数、对话和显卡进程。"
                            : "监控加载失败 · "+ex.GetBaseException().Message;
                    }
                }
                finally{monitorOpening=false;}
            }
            UpdateMonitorTab();
        };
    }

    void UpdateMonitorTab()
    {
        if(server!=null || preparing)externalMonitor=null;
        if(server==null)monitorService=null;
        if(IsDisposed || Disposing || dashboardView==null)return;
        int index=Array.IndexOf(adaPages,tabs.SelectedTab);
        if(index<0 || index==2)return;
        bool connected=ready && server!=null;
        string address=MonitorAddress();
        connected=server!=null && address!=null;
        adaNotice.Visible=!connected;
        adaNotice.Text=connected ? "" : address!=null ? "已连接本机 Basalt · "+address :
            stopping ? "服务正在停止…" : server==null && !preparing ? "服务未启动 · 仅显示监控布局" : "模型加载中…";
        dashboardView.Display(index==3,connected ? server : null,adaSections[index]);
    }
}
