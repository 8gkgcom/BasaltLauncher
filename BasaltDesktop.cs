using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

// Shared desktop controls for both Basalt launchers.
internal sealed partial class Launcher
{
    readonly ComboBox chatEffort = Combo();
    readonly Button clearChat = ActionButton("清空");
    CancellationTokenSource chatTurn;
    readonly NotifyIcon trayIcon = new NotifyIcon();
    readonly Stopwatch modelUptime = new Stopwatch();
    readonly Timer uptimeTimer = new Timer { Interval = 1000 };
    string runningCaption;
    FormWindowState lastWindowState = FormWindowState.Normal;
    bool restoringWindow, minimizePending;

    void PaintUptime()
    {
        var elapsed = modelUptime.Elapsed;
        status.Text = string.Format(ModelHost.Invariant, "{0} · {1:00}:{2:00}:{3:00}",
            runningCaption, (long)elapsed.TotalHours, elapsed.Minutes, elapsed.Seconds);
    }

    void UpdateBasaltStatus(string text)
    {
        if (server == null || stopping || !ready) {
            uptimeTimer.Stop();
            modelUptime.Reset();
            status.Text = text;
            return;
        }
        if (!modelUptime.IsRunning) {
            modelUptime.Start();
            uptimeTimer.Start();
        }
        runningCaption = text;
        PaintUptime();
    }

    void InstallTrayIcon()
    {
        uptimeTimer.Tick += (s,e) => { if (modelUptime.IsRunning) PaintUptime(); };
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开 Basalt", null, (s,e) => RestoreFromTray());
        menu.Items.Add("清理旧版缓存…", null, async (s,e) => {
            RestoreFromTray();
            await CleanOldBundles();
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出启动器并停止模型", null, (s,e) => Close());
        trayIcon.Icon = Icon;
        trayIcon.Text = Text;
        trayIcon.ContextMenuStrip = menu;
        trayIcon.MouseClick += (s,e) => {
            if (e.Button == MouseButtons.Left) RestoreFromTray();
        };
        trayIcon.MouseDoubleClick += (s,e) => {
            if (e.Button == MouseButtons.Left) RestoreFromTray();
        };
        Resize += (s,e) => {
            if (restoringWindow || closing || !Visible || !IsHandleCreated || Disposing) return;
            if (WindowState != FormWindowState.Minimized) {
                lastWindowState = WindowState;
                return;
            }
            if (minimizePending) return;
            minimizePending = true;
            // Let Windows finish the minimize transition before hiding the existing HWND.
            BeginInvoke((Action)(() => {
                minimizePending = false;
                if (IsDisposed || Disposing || closing || !Visible || WindowState != FormWindowState.Minimized) return;
                trayIcon.Visible = true;
                ListenForRestore();
                Hide();
            }));
        };
        Disposed += (s,e) => {
            StopListening();
            uptimeTimer.Dispose();
            trayIcon.Visible = false;
            trayIcon.Dispose();
            menu.Dispose();
        };
    }

    void RestoreFromTray()
    {
        if (restoringWindow || IsDisposed || Disposing || closing) return;
        restoringWindow = true;
        try {
            // Do not change ShowInTaskbar, which would recreate the form handle.
            StopListening();
            WindowState = FormWindowState.Normal;
            Show();
            WindowState = FormWindowState.Normal;
            var caption=new System.Drawing.Rectangle(Left,Top,Width,SystemInformation.CaptionHeight);
            if(!Screen.AllScreens.Any(screen=>screen.WorkingArea.IntersectsWith(caption)))
                CenterToScreen();
            WindowState = lastWindowState;
            BringToFront();
            Activate();
            if (Visible && WindowState != FormWindowState.Minimized) trayIcon.Visible = false;
        } finally { restoringWindow = false; }
    }

    void AddChatEffort(TableLayoutPanel body)
    {
        var defaults = settings.Controls.Find("effort",true).OfType<ComboBox>().Single();
        chatEffort.Name = "chat_effort";
        chatEffort.AccessibleName = "思考深度";
        chatEffort.Dock = DockStyle.None;
        chatEffort.Anchor = AnchorStyles.Left;
        chatEffort.Width = 168;
        chatEffort.Margin = new Padding(0,5,10,0);
        chatEffort.Items.Add(new Option("", "跟随方案"));
        foreach (Option level in defaults.Items) chatEffort.Items.Add(level);
        EventHandler follow = (s,e) => {
            chatEffort.Items[0] = new Option("", "跟随方案 · " + defaults.SelectedItem);
            chatEffort.SelectedIndex = 0;
        };
        defaults.SelectedIndexChanged += follow;
        follow(null,EventArgs.Empty);
        body.ColumnCount = 5;
        body.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        body.Controls.Add(new Label { Text="思考深度", AutoSize=true,
            Anchor=AnchorStyles.Left, Margin=new Padding(4,5,6,0) },1,1);
        body.Controls.Add(chatEffort,2,1);
        clearChat.Name = "clearChat";
        clearChat.AccessibleName = "清空当前对话";
        clearChat.Margin = new Padding(0,5,8,0);
        clearChat.Click += (s,e) => ClearCurrentChat();
        body.Controls.Add(clearChat,3,1);
    }

    void ClearCurrentChat()
    {
        // Detach the turn before cancelling it. A pending read may complete
        // after the user has already started the next conversation.
        var turn = chatTurn;
        chatTurn = null;
        if (turn != null) turn.Cancel();
        history.Clear();
        messages.Clear();
        question.Clear();
        sending = false;
        if (ready && !stopping) SetState("运行中");
        question.Focus();
    }

    void ApplyChatEffort(Dictionary<string,object> request)
    {
        var selected = chatEffort.SelectedItem as Option;
        if (selected == null || selected.Value.Length == 0) return;
        request["reasoning_effort"] = selected.Value;
        if (selected.Value == "none") request["enable_thinking"] = false;
    }
}
