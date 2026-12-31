using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using JavaScriptSerializer = PortableJson;
using System.Windows.Forms;

internal sealed class Option
{
    internal readonly string Value, Label;
    internal Option(string value, string label) { Value = value; Label = label; }
    public override string ToString() { return Label; }
}

internal sealed partial class Launcher : Form
{
    static readonly Color Green = Color.FromArgb(22, 103, 82);
    static readonly Color Ink = Color.FromArgb(27, 45, 57);
    readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
    readonly HttpClient http = new HttpClient(new HttpClientHandler { UseProxy = false });
    readonly Dictionary<string,Func<string>> values = new Dictionary<string,Func<string>>();
    readonly List<Dictionary<string,string>> history = new List<Dictionary<string,string>>();
    Dictionary<string,string> saved;
    readonly ComboBox gpu = Combo();
    readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
    readonly TabPage settings = new TabPage("启动参数"), chat = new TabPage("对话"), logs = new TabPage("运行日志");
    readonly RichTextBox messages = Output(), log = Output();
    readonly TextBox question = new TextBox { Dock = DockStyle.Fill };
    readonly Button start = ActionButton("启动模型"), stop = ActionButton("停止"), send = ActionButton("发送");
    readonly Label status = new Label { AutoSize = true, ForeColor = Color.White };
    readonly Label endpoint = new Label { AutoSize = true, ForeColor = Ink };
    Process server;
    CancellationTokenSource lifetime;
    string url, apiModel, apiKey;
    bool ready, stopping, closing, sending, preparing;

    static ComboBox Combo()
    {
        // Use one native renderer for the border and arrow, including DPI and hover changes.
        return new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.System,
            Dock = DockStyle.Fill, IntegralHeight = false, DropDownHeight = 300 };
    }
    static RichTextBox Output()
    {
        return new RichTextBox { ReadOnly = true, Dock = DockStyle.Fill, BackColor = Color.White,
            BorderStyle = BorderStyle.None, DetectUrls = false, HideSelection = false };
    }
    static Button ActionButton(string text)
    {
        var button = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Color.White, ForeColor = Ink, FlatStyle = FlatStyle.Flat,
            Padding = new Padding(9, 1, 9, 1), Margin = new Padding(0, 0, 8, 0), Cursor = Cursors.Hand };
        button.FlatAppearance.BorderColor = Color.FromArgb(187, 201, 207);
        return button;
    }
    string Stored(string key, string fallback)
    {
        string value;
        return saved.TryGetValue(key, out value) && !string.IsNullOrWhiteSpace(value) ? value : fallback;
    }
    static void Write(RichTextBox box, string text)
    {
        if (box.TextLength > 400000)
        {
            box.Select(0, 80000);
            box.SelectedText = "";
        }
        box.AppendText(text);
        box.SelectionStart = box.TextLength;
        box.ScrollToCaret();
    }

    internal Launcher()
    {
        Text = "Basalt · 模型启动器";
        LoadDesktopAppearance();
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(880, 662);
        MinimumSize = new Size(710, 565);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        SizeGripStyle = SizeGripStyle.Show;
        StartPosition = FormStartPosition.CenterScreen;
        string loadError = null;
        try { saved = ModelHost.ReadSettings(); }
        catch (Exception e) {
            saved = new Dictionary<string,string>();
            ModelHost.ProtectOriginalSettings();
            BasaltStartup.Note("读取设置失败",e);
            loadError = "已保留原配置，关闭窗口不会覆盖它。";
        }
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1,
            Margin = Padding.Empty, BackColor = Color.White };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(page);
        var head = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Ink,
            Padding = new Padding(20, 7, 20, 7), AutoSize = true, Margin = Padding.Empty, ColumnCount = 4 };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var title = new Label { Text = "Basalt", AutoSize = true, ForeColor = Color.White,
            Font = new Font("Segoe UI", 19, FontStyle.Bold), Anchor = AnchorStyles.Left };
        status.Anchor = AnchorStyles.Right;
        endpoint.Anchor = AnchorStyles.Right;
        endpoint.ForeColor = Color.FromArgb(199,218,217);
        endpoint.Margin = new Padding(5,0,12,0);
        var mark = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom,
            Size = new Size(30,30), Anchor = AnchorStyles.Left, Margin = new Padding(0,0,7,0) };
        LoadHeader(mark);
        head.Controls.Add(mark,0,0); head.Controls.Add(title,1,0);
        head.Controls.Add(endpoint,2,0); head.Controls.Add(status,3,0);
        page.Controls.Add(head,0,0);
        var buttons = new FlowLayoutPanel { Name = "modelActions", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false, Margin = Padding.Empty };
        start.BackColor = Green; start.ForeColor = Color.White; start.FlatAppearance.BorderColor = Green;
        buttons.Controls.AddRange(new Control[] { start, stop });
        AddSaveButton(buttons);
        foreach (Control action in buttons.Controls) action.Margin = new Padding(6,0,0,0);
        tabs.Padding = new Point(13,9);
        tabs.TabPages.AddRange(new[]{settings,chat});
        tabs.TabPages.AddRange(adaPages);
        tabs.TabPages.Add(logs);
        AddMonitorTab();
        var workspace = new Panel { Dock = DockStyle.Fill, Margin = new Padding(16,8,16,15) };
        head.Name="launcherHeader";
        title.Name="launcherTitle";
        start.EnabledChanged+=(s,e)=>{
            start.BackColor=start.Enabled ? Green : Color.FromArgb(206,224,219);
            start.FlatAppearance.BorderColor=start.BackColor;
        };
        head.Padding=new Padding(15,5,15,5);
        tabs.Padding=new Point(12,6);
        workspace.Margin=new Padding(10,6,10,8);
        workspace.Controls.Add(tabs);
        head.ColumnCount=5;
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.Anchor=AnchorStyles.Right;
        head.Controls.Add(buttons,4,0);
        page.Controls.Add(workspace,0,1);
        BasaltStartup.Note("加载启动参数");
        MakeSettings();
        MakeChat();
        InstallTrayIcon();
        logs.Padding = new Padding(12);
        log.BackColor = Color.FromArgb(23, 37, 36); log.ForeColor = Color.FromArgb(227, 241, 236);
        log.Font = new Font("Consolas", 10);
        logs.Controls.Add(log);
        if (loadError != null) Write(log, "读取旧设置失败，已采用默认值。" + loadError + "\n");
        if(!string.IsNullOrWhiteSpace(ModelHost.SettingsNotice)) Write(log,ModelHost.SettingsNotice+"\n");
        BasaltStartup.Note("加载模型方案");
        LoadProfiles();
        Shown+=(s,e)=>{
            BasaltStartup.Note("主窗口已显示");
            BeginInvoke((Action)ReadDesktopGpus);
        };
        start.Click += (s, e) => StartModel();
        stop.Click += async (s, e) => await StopModel();
        FormClosing += async (s, e) => {
            if (preparing) { e.Cancel = true; closing = true; return; }
            if (server == null) return;
            e.Cancel = true;
            closing = true;
            await StopModel();
        };
        http.Timeout = Timeout.InfiniteTimeSpan;
        SetState("正在检测显卡…");
    }

    static void Heading(TableLayoutPanel panel, int row, string text)
    {
        var section = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        section.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        section.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        var title = new Label { Text = text, ForeColor = Green, AutoSize = true, Anchor = AnchorStyles.Left,
            Font = new Font("Microsoft YaHei UI", 10, FontStyle.Bold), Margin = new Padding(0,2,10,2) };
        var rule = new Panel { Height = 1, BackColor = Color.FromArgb(211,224,226), Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty };
        section.Controls.Add(title,0,0); section.Controls.Add(rule,1,0);
        panel.Controls.Add(section, 0, row); panel.SetColumnSpan(section, 4);
    }
    static void Field(TableLayoutPanel panel, int row, int col, string name, Control control, int span = 1)
    {
        panel.Controls.Add(new Label { Text = name, AutoSize = true, Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 6, 10, 6) }, col, row);
        control.AccessibleName = name;
        control.Margin = new Padding(0, 5, 16, 5);
        panel.Controls.Add(control, col + 1, row); panel.SetColumnSpan(control, span);
    }
    ComboBox Choices(string key, string fallback, string[] options, string[] labels = null, int min = -1, int max = -1)
    {
        var box = Combo();
        box.Name = key;
        string selected = Stored(key, fallback);
        var opts = options.ToList();
        int custom;
        if (!opts.Contains(selected) && min >= 0 && int.TryParse(selected, out custom) && custom >= min && custom <= max)
            opts.Add(selected);
        for (int i = 0; i < opts.Count; i++)
        {
            string label = labels == null || i >= labels.Length ? opts[i] : labels[i];
            if ((key == "context" || key == "max_reply") && int.Parse(opts[i]) >= 1024)
                label = int.Parse(opts[i]).ToString("N0", ModelHost.Invariant) + " 个词元";
            box.Items.Add(new Option(opts[i], label));
        }
        box.SelectedIndex = opts.Contains(selected) ? opts.IndexOf(selected) : opts.IndexOf(fallback);
        values[key] = () => ((Option)box.SelectedItem).Value;
        return box;
    }
    Control Slider(string key, decimal fallback, int min, int max)
    {
        decimal val;
        if (!decimal.TryParse(Stored(key,""), System.Globalization.NumberStyles.Float, ModelHost.Invariant, out val)
            || val < min / 100M || val > 100M) val = fallback;
        var strip = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Fill, Height = 36, Margin = Padding.Empty };
        strip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        strip.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,49));
        var slider = new TrackBar { AutoSize = false, Height = 32, Name = key, AccessibleName = key,
            Dock = DockStyle.Fill, Minimum = min, Maximum = Math.Max(max, (int)Math.Ceiling(val * 100)),
            TickStyle = TickStyle.None, SmallChange = 1, LargeChange = 10, Margin = Padding.Empty };
        slider.Value = (int)Math.Round(val * 100);
        var label = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, Margin = Padding.Empty };
        values[key] = () => (slider.Value / 100M).ToString("0.00", ModelHost.Invariant);
        label.Text = values[key]();
        slider.ValueChanged += (s,e) => label.Text = values[key]();
        strip.Controls.Add(slider,0,0); strip.Controls.Add(label,1,0);
        return strip;
    }

    void MakeChat()
    {
        chat.Padding = new Padding(10);
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 2 };
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        body.Controls.Add(messages,0,0);
        AddChatEffort(body);
        body.SetColumnSpan(messages,body.ColumnCount);
        question.Margin = new Padding(0, 8, 8, 0); send.Margin = new Padding(0, 5, 0, 0);
        body.Controls.Add(question,0,1); body.Controls.Add(send,body.ColumnCount-1,1); chat.Controls.Add(body);
        send.Click += async (s,e) => await SendMessage();
        question.KeyDown += async (s,e) => {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await SendMessage(); }
        };
    }
    void SetState(string text)
    {
        UpdateBasaltStatus(text);
        start.Enabled = server == null && !preparing && gpu.SelectedItem is GpuMode;
        start.Enabled = start.Enabled && !readingInventory && !string.IsNullOrWhiteSpace(values["model_path"]());
        stop.Enabled = server != null && !stopping;
        UpdateMonitorTab();
        send.Enabled = ready && !sending;
        settings.Enabled = server == null && !preparing;
    }
    async void StartModel()
    {
        if (server != null || preparing || !(gpu.SelectedItem is GpuMode)) return;
        try
        {
            var config = BasaltSettings();
            var selected = (GpuMode)gpu.SelectedItem;
            config["gpu"] = selected.Name;
            config["gpu_id"] = selected.Id;
            ModelHost.Save(config);
            preparing = true;
            SetState("正在准备运行时…");
            var info = await Task.Run(() => ModelHost.Prepare(config, selected));
            preparing = false;
            if (closing) { Close(); return; }
            var proc = new Process { StartInfo = info };
            DataReceivedEventHandler relay = (s,e) => {
                if (e.Data == null || IsDisposed || !IsHandleCreated) return;
                try { BeginInvoke((Action)(() => {
                    Write(log, e.Data + "\n");
                })); }
                catch (InvalidOperationException) { }
            };
            proc.OutputDataReceived += relay; proc.ErrorDataReceived += relay;
            proc.Start();
            server = proc;
            lifetime = new CancellationTokenSource();
            stopping = ready = sending = false;
            url = "http://127.0.0.1:" + config["port"];
            apiModel = config["api_model"];
            apiKey = config["api_key"];
            endpoint.Text = url + "/v1";
            if (config["listen"] == "0.0.0.0") endpoint.Text = "局域网监听    0.0.0.0:" + config["port"];
            history.Clear();
            Write(messages, "── 新会话 ──\n");
            if(selected.Ampere)
                Write(log, "内置 Basalt-Ampere v0.12.0-ampere.2 · "+selected.Name+"\n");
            Write(log, info.Arguments + "\n");
            SetState("正在加载模型…");
            proc.BeginOutputReadLine(); proc.BeginErrorReadLine();
            Observe(proc, lifetime);
        }
        catch (Exception e) {
            preparing = false;
            if (closing) { Close(); return; }
            SetState("启动失败");
            MessageBox.Show(this,e.Message,"无法启动", MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
    }
    async void Observe(Process proc, CancellationTokenSource session)
    {
        string address = url;
        while (!proc.HasExited)
        {
            if (!stopping)
            {
                try
                {
                    using (var limit = CancellationTokenSource.CreateLinkedTokenSource(session.Token))
                    {
                        limit.CancelAfter(1800);
                        using (var request = ApiRequest(HttpMethod.Get, address + "/health"))
                        using (var response = await http.SendAsync(request, limit.Token))
                        {
                            if (response.IsSuccessStatusCode && !stopping)
                            {
                                var h = json.Deserialize<Dictionary<string,object>>(await response.Content.ReadAsStringAsync());
                                // The console can already report loading progress before inference is ready.
                                if (!stopping && Str(h,"service")=="basalt" && Str(h,"model")==apiModel)
                                    monitorService=proc;
                                ready = !stopping && Str(h,"model") == apiModel && Str(h,"service") == "basalt" && Equals(h["loaded"],true);
                                if (!stopping) SetState(ready ? (sending ? "正在生成…" : "运行中") : "正在加载模型…");
                            }
                        }
                    }
                }
                catch (HttpRequestException) { }
                catch (OperationCanceledException) { }
            }
            await Task.Delay(500);
        }
        proc.WaitForExit();
        int exitCode = proc.ExitCode;
        bool failed = !stopping && exitCode != 0;
        session.Cancel();
        proc.Dispose(); session.Dispose(); server = null;
        ready = stopping = sending = false;
        endpoint.Text = "";
        SetState(failed ? "引擎退出 · " + exitCode : "已停止");
        if (failed) tabs.SelectedTab = logs;
        if (closing) Close();
    }
    async Task StopModel()
    {
        var proc = server;
        if (proc == null || stopping) return;
        stopping = true; ready = false;
        SetState("正在停止…");
        lifetime.Cancel();
        try { proc.StandardInput.Close(); } catch (IOException) { }
        await Task.Delay(12000);
        if (server == proc && !proc.HasExited) {
            proc.Kill();
        }
    }
    static string Str(Dictionary<string,object> obj, string key)
    {
        object val;
        return obj.TryGetValue(key,out val) && val != null ? val.ToString() : "";
    }
    HttpRequestMessage ApiRequest(HttpMethod method, string address)
    {
        var request = new HttpRequestMessage(method, address);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
        return request;
    }
    async Task SendMessage()
    {
        string prompt = question.Text.Trim();
        if (!ready || sending || prompt == "") return;
        var proc = server;
        var turn = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        chatTurn = turn;
        var token = turn.Token;
        var user = new Dictionary<string,string> { {"role","user"}, {"content",prompt} };
        var turns = new List<Dictionary<string,string>>(history) { user };
        var answer = new StringBuilder();
        var reasoning = new StringBuilder();
        var pendingText = new StringBuilder();
        var painted = Stopwatch.StartNew();
        Action flushText = () => {
            if (token.IsCancellationRequested || pendingText.Length == 0) return;
            Write(messages,pendingText.ToString());
            pendingText.Clear();
            painted.Restart();
        };
        sending = true; question.Clear(); SetState("正在生成…");
        Write(messages, "你　" + prompt + "\n");
        try
        {
            var body = new Dictionary<string,object> { {"model",apiModel}, {"messages",turns}, {"stream",true},
                {"max_tokens",int.Parse(values["max_reply"]())} };
            ApplyChatEffort(body);
            using (var request = ApiRequest(HttpMethod.Post, url + "/v1/chat/completions"))
            {
                request.Content = new StringContent(json.Serialize(body), Encoding.UTF8, "application/json");
                using (var response = await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token))
                {
                    if (!response.IsSuccessStatusCode) throw new IOException(await response.Content.ReadAsStringAsync());
                    using (var reader = new StreamReader(await response.Content.ReadAsStreamAsync(),Encoding.UTF8))
                    using (token.Register(reader.Dispose))
                    {
                        string line, finish = "";
                        while ((line = await reader.ReadLineAsync()) != null)
                        {
                            token.ThrowIfCancellationRequested();
                            if (!line.StartsWith("data:")) continue;
                            string data = line.Substring(5).TrimStart();
                            if (data == "[DONE]") break;
                            var chunk = json.Deserialize<Dictionary<string,object>>(data);
                            if (chunk.ContainsKey("error")) throw new IOException(json.Serialize(chunk["error"]));
                            var choices = (System.Collections.IList)chunk["choices"];
                            if (choices.Count == 0) continue;
                            var choice = (Dictionary<string,object>)choices[0];
                            var delta = (Dictionary<string,object>)choice["delta"];
                            reasoning.Append(Str(delta,"reasoning_content"));
                            string piece = Str(delta,"content");
                            if (piece.Length > 0)
                            {
                                bool first = answer.Length == 0;
                                if (first) pendingText.Append("模型　");
                                answer.Append(piece); pendingText.Append(piece);
                                if (first || painted.ElapsedMilliseconds >= 55) flushText();
                            }
                            if (Str(choice,"finish_reason") != "") finish = Str(choice,"finish_reason");
                        }
                        token.ThrowIfCancellationRequested();
                        flushText();
                        if (finish == "") throw new IOException("回复连接提前结束。");
                        if (answer.Length > 0)
                        {
                            history.Add(user);
                            var reply = new Dictionary<string,string> { {"role","assistant"}, {"content",answer.ToString()} };
                            if (reasoning.Length > 0) reply["reasoning_content"] = reasoning.ToString();
                            history.Add(reply);
                        }
                        if (finish == "length") Write(messages,"\n已达到回复上限。");
                        else if (answer.Length == 0) Write(messages,"模型未返回正文。");
                        Write(messages,"\n\n");
                    }
                }
            }
        }
        catch (Exception e) {
            flushText();
            if (!token.IsCancellationRequested) Write(messages,"\n请求失败：" + e.Message + "\n");
        }
        finally
        {
            bool currentTurn = chatTurn == turn;
            if (currentTurn) chatTurn = null;
            turn.Dispose();
            if (currentTurn && server == proc)
            {
                sending = false;
                if (ready) SetState("运行中");
            }
        }
    }

}
