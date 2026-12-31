using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;

internal static class BasaltBundle
{
    internal static readonly string Cache = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BasaltLauncher");

    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    static extern bool CreateHardLinkW(string newName, string original, IntPtr reserved);

    static string[] Required(string kind) => kind switch {
        "support" => [@"python\python.exe", @"python\python313.dll", @"python\vcruntime140.dll",
                      @"python\Lib\site-packages\PIL\_imaging.cp313-win_amd64.pyd", "server_host.py"],
        "preview" => [@"serve\web\index.html", @"serve\web\app.js", @"serve\web\app.css"],
        "cuda" => [@"bin\cublas64_13.dll", @"bin\cublasLt64_13.dll", @"bin\msvcp140.dll",
                   @"bin\msvcp140_atomic_wait.dll", @"bin\vcruntime140.dll", @"bin\vcruntime140_1.dll"],
        "engine" or "ampere" or "ada" => [@"bin\basalt.exe", @"bin\basalt-device.exe",
                   @"bin\basalt-vision.exe", @"data\flags.toml", @"serve\server.py", @"serve\models\museglimmer.py",
                   kind == "engine" ? @"bin\basalt-peer.exe" : @"bin\cudart64_13.dll"],
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    static Stream OpenHost() => typeof(BasaltBundle).Assembly.GetManifestResourceStream("server_host.py")
        ?? throw new InvalidDataException("缺少 API 服务入口。");

    internal static string CacheKey(string name)
    {
        string key = name[..^7];
        if (!key.StartsWith("support-", StringComparison.Ordinal)) return key;
        // A source change to the launcher bridge must invalidate an extracted copy.
        using var host = OpenHost();
        return key + "-" + Convert.ToHexStringLower(SHA256.HashData(host))[..12];
    }

    static void Extract(string name, string root)
    {
        using var stream = typeof(BasaltBundle).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidDataException("内置资源不存在。");
        using Stream data = name.EndsWith(".tar.xz", StringComparison.Ordinal)
            ? new XzReadStream(stream) : new BrotliStream(stream, CompressionMode.Decompress);
        using var tar = new TarReader(data, leaveOpen:true);
        TarEntry entry;
        while ((entry = tar.GetNextEntry()) != null) {
            if (entry.EntryType != TarEntryType.RegularFile || Path.IsPathRooted(entry.Name) || entry.Name.Contains(':'))
                throw new InvalidDataException("内置运行时条目无效。");
            string file = Path.GetFullPath(entry.Name, root);
            if (!file.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("内置运行时路径无效。");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            entry.DataStream?.CopyTo(output);
            if (output.Length != entry.Length) throw new InvalidDataException("内置运行时文件不完整。");
        }
        // Read through the tar padding and XZ checksum before marking a folder ready.
        data.CopyTo(Stream.Null);
        if (name.StartsWith("support-", StringComparison.Ordinal)) {
            using var host = OpenHost();
            using var output = File.Create(Path.Combine(root, "server_host.py"));
            host.CopyTo(output);
        }
    }

    static void LinkOrCopy(string source, string destination)
    {
        if (!CreateHardLinkW(destination, source, IntPtr.Zero)) File.Copy(source, destination);
    }

    internal static string Ensure(string kind, string common = null)
    {
        string[] required = Required(kind);
        string name = typeof(BasaltBundle).Assembly.GetManifestResourceNames()
            .Single(n => n.StartsWith(kind + "-", StringComparison.Ordinal) &&
                (n.EndsWith(".tar.br", StringComparison.Ordinal) || n.EndsWith(".tar.xz", StringComparison.Ordinal)));
        string key = CacheKey(name);
        // VC++ must be found beside the engine even on a PC with an older
        // system-wide redistributable. Keep the large cuBLAS files shared.
        string[] crt = common == null ? [] : Required("cuda").Where(p => !Path.GetFileName(p).StartsWith("cublas")).ToArray();
        if (common != null) {
            key += "-" + Path.GetFileName(common)[^12..];
            required = required.Concat(crt).ToArray();
        }
        string folder = Path.Combine(Cache, key);
        bool Complete(string root) => required.All(p => File.Exists(Path.Combine(root, p)));
        Directory.CreateDirectory(Cache);
        using var gate = new Mutex(false, @"Local\BasaltLauncher-" + key);
        try { gate.WaitOne(); } catch (AbandonedMutexException) { }
        try {
            if (File.Exists(Path.Combine(folder, ".ready")) && Complete(folder)) return folder;
            string stage = folder + "." + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(stage);
            try {
                BasaltStartup.Note("释放内置组件 " + kind);
                Extract(name, stage);
                foreach (string library in crt)
                    LinkOrCopy(Path.Combine(common, library), Path.Combine(stage, library));
                if (kind == "engine") {
                    string source = Path.Combine(stage, @"bin\basalt.exe");
                    string peer = Path.Combine(stage, @"bin\basalt-peer.exe");
                    LinkOrCopy(source, peer);
                }
                if (!Complete(stage)) throw new InvalidDataException("内置组件不完整，无法加载 " + kind);
                File.WriteAllText(Path.Combine(stage, ".ready"), key);
                if (Directory.Exists(folder)) Directory.Move(folder, stage + ".old");
                Directory.Move(stage, folder);
                return folder;
            } finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
        } finally { gate.ReleaseMutex(); }
    }
}
