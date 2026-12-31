using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// Keep the entry point independent of the form, its embedded browser and the GPU driver.
internal static class BasaltStartup
{
    static readonly object LogLock = new object();
    static string logPath;
    static int reporting;
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int MessageBoxW(IntPtr owner,string message,string title,int flags);

    internal static string InstallId
    {
        get {
            var path=AppDomain.CurrentDomain.BaseDirectory.ToUpperInvariant();
            using(var hash=System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(path)),0,12).Replace("-","");
        }
    }

    static string WriteLog(string directory,string record)
    {
        try {
            if(string.IsNullOrWhiteSpace(directory) || !Path.IsPathRooted(directory)) return null;
            string folder=Path.Combine(directory,"BasaltLauncher");
            Directory.CreateDirectory(folder);
            string file=Path.Combine(folder,"startup.log");
            bool append=!File.Exists(file) || new FileInfo(file).Length<512*1024;
            using(var writer=new StreamWriter(file,append,new UTF8Encoding(false))) writer.WriteLine(record);
            return file;
        } catch(Exception) { return null; }
    }

    internal static void Note(string stage,Exception ex=null)
    {
        // Never record settings, command lines or exception messages that might contain a key.
        try {
            lock(LogLock) {
                string record=DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff",CultureInfo.InvariantCulture)+"  "+stage;
                if(ex!=null) {
                    Exception cause=ex.GetBaseException();
                    record+="  "+cause.GetType().FullName+"  0x"+cause.HResult.ToString("X8")+
                        Environment.NewLine+cause.StackTrace;
                }
                logPath=WriteLog(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),record)
                    ?? WriteLog(Path.GetTempPath(),record);
            }
        } catch(Exception) { }
    }

    static void Report(string stage,Exception ex)
    {
        if(Interlocked.Exchange(ref reporting,1)!=0) return;
        try {
            Note(stage,ex);
            var cause=ex.GetBaseException();
            string text=stage+"。\r\n"+cause.GetType().Name+"  0x"+cause.HResult.ToString("X8");
            if(!string.IsNullOrWhiteSpace(logPath)) text+="\r\n\r\n诊断日志保存在\r\n"+logPath;
            MessageBoxW(IntPtr.Zero,text,"Basalt 启动器",0x10010);
        } catch(Exception) { }
        finally { Interlocked.Exchange(ref reporting,0); }
    }

    [STAThread]
    static int Main()
    {
        try {
            AppDomain.CurrentDomain.UnhandledException+=(s,e)=>{
                Exception ex=e.ExceptionObject as Exception;
                if(ex!=null) Report("启动器意外退出",ex);
            };
            Note("启动 Basalt  "+Environment.OSVersion.Version+"  CLR "+Environment.Version);
            return StartDesktop();
        } catch(Exception ex) {
            Report("启动器未能打开",ex);
            return 1;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int StartDesktop()
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException+=(s,e)=>Report("界面操作失败",e.Exception);
        if(RestoreHiddenWindow()) return 0;
        RunDesktop();
        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RunDesktop()
    {
        Note("初始化窗口");
        using(var form=new Launcher()) Application.Run(form);
    }

    internal static string TrayName { get { return @"Local\BasaltLauncher.Tray."+InstallId; } }
    static bool RestoreHiddenWindow()
    {
        try {
            EventWaitHandle signal;
            if(!EventWaitHandle.TryOpenExisting(TrayName,out signal)) return false;
            using(signal) return signal.Set();
        } catch(Exception ex) { Note("无法唤醒托盘窗口",ex);return false; }
    }
}

internal sealed partial class Launcher
{
    EventWaitHandle trayWake;
    RegisteredWaitHandle trayWait;

    void ListenForRestore()
    {
        if(trayWake!=null) return;
        try {
            bool first;
            trayWake=new EventWaitHandle(false,EventResetMode.AutoReset,BasaltStartup.TrayName,out first);
            if(!first) { StopListening();return; }
            trayWait=ThreadPool.RegisterWaitForSingleObject(trayWake,(s,timeout)=>{
                try { BeginInvoke((Action)RestoreFromTray); }
                catch(InvalidOperationException) { }
            },null,Timeout.Infinite,false);
        } catch(Exception ex) { StopListening();BasaltStartup.Note("托盘唤醒不可用",ex); }
    }

    void StopListening()
    {
        if(trayWait!=null) { trayWait.Unregister(null);trayWait=null; }
        if(trayWake!=null) { trayWake.Dispose();trayWake=null; }
    }

    void LoadDesktopAppearance()
    {
        try {
            using(var stream=typeof(Launcher).Assembly.GetManifestResourceStream("launcher.ico"))
            using(var icon=new Icon(stream,32,32)) Icon=(Icon)icon.Clone();
        } catch(Exception ex) { Icon=SystemIcons.Application;BasaltStartup.Note("改用系统图标",ex); }
        try { Font=new Font("Microsoft YaHei UI",10); }
        catch(ArgumentException) { Font=SystemFonts.MessageBoxFont; }
    }

    void LoadHeader(PictureBox mark)
    {
        try {
            using(var stream=typeof(Launcher).Assembly.GetManifestResourceStream("header.png"))
            using(var image=Image.FromStream(stream)) mark.Image=new Bitmap(image);
        } catch(Exception ex) { BasaltStartup.Note("跳过标题图标",ex); }
    }
}
