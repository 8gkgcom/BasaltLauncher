using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

internal static partial class ModelHost
{
    static readonly object packLock=new object();
    static readonly Dictionary<string,Tuple<long,DateTime,string>> packHeaders=
        new Dictionary<string,Tuple<long,DateTime,string>>(StringComparer.OrdinalIgnoreCase);
    internal static string PackArchitecture(string file)
    {
        if(string.IsNullOrWhiteSpace(file)) return "";
        try {
            var info=new FileInfo(file);
            long length=info.Length;
            var stamp=info.LastWriteTimeUtc;
            Tuple<long,DateTime,string> hit;
            lock(packLock)
                if(packHeaders.TryGetValue(info.FullName,out hit) && hit.Item1==length && hit.Item2==stamp) return hit.Item3;
            using(var r=new BinaryReader(File.Open(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))) {
                if(Encoding.ASCII.GetString(r.ReadBytes(8))!="BASALTMF") return "";
                r.ReadUInt32();
                uint count=r.ReadUInt32();
                for(int i=0;i<Math.Min(count,256u);i++) {
                    r.BaseStream.Position=64+128*i;
                    if(Encoding.ASCII.GetString(r.ReadBytes(64)).TrimEnd('\0')!="meta") continue;
                    long offset=r.ReadInt64(), size=r.ReadInt64();
                    if(offset<0 || size<=0 || offset>r.BaseStream.Length-size) break;
                    r.BaseStream.Position=offset;
                    // Tokenizer metadata may precede the architecture. Scan only meta, never the weight sections.
                    string tail="";
                    for(long left=Math.Min(size,4L*1024*1024);left>0;left-=65536) {
                        var bytes=r.ReadBytes((int)Math.Min(left,65536));
                        if(bytes.Length==0) break;
                        string meta=tail+Encoding.UTF8.GetString(bytes);
                        var match=Regex.Match(meta,"\"(?:arch|general\\.architecture)\"\\s*:\\s*\"([a-zA-Z0-9_.-]{1,80})\"");
                        if(match.Success) {
                            string arch=match.Groups[1].Value.ToLowerInvariant();
                            if(arch=="glm5-next") arch="glm5next";
                            if(arch=="hy_v4_flash") arch="hy4flash";
                            lock(packLock) packHeaders[info.FullName]=Tuple.Create(length,stamp,arch);
                            return arch;
                        }
                        tail=meta.Substring(Math.Max(0,meta.Length-160));
                    }
                    break;
                }
            }
        }
        catch(IOException) {}
        catch(UnauthorizedAccessException) {}
        catch(ArgumentException) {}
        catch(NotSupportedException) {}
        return Regex.IsMatch(Path.GetFileName(file)??"", @"^Muse[-_ ]?Glimmer",RegexOptions.IgnoreCase) ? "museglimmer" : "";
    }
    internal static bool IsMuse(string file) { return PackArchitecture(file)=="museglimmer"; }
}
