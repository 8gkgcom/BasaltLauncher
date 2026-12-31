using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// Limits include the primary GPU. The model adapters, not a model's file name, determine which flags are valid.
internal sealed record BasaltFamily(string Arch,string Name,string[] Kv,int PeerCards,int SplitCards,
                                   string Draft,int Window,bool OneSlot=false)
{
    internal bool Qwen => Arch=="qwen4exp";
    internal bool Muse => Arch=="museglimmer";
    internal bool Mix => Arch=="deepseek41";
    internal bool Ple => Qwen || Mix || Arch=="hy4flash";
    internal bool AutoSpec => !Muse && !Mix && !Qwen;
    internal bool PromptPeer => Arch is "qwen35" or "qwen35moe";
    internal bool HasExperts => !Muse && Arch!="qwen35";
    internal string PeerText => PromptPeer ? "预填充协作" : "专家协作";
    internal static readonly BasaltFamily[] All = {
        new("qwen4exp","Qwen4 / Flash-Next",["int8","fp16","k8v4","q4_0","nvfp4","nvfp4_stream"],4,8,"自动",8),
        new("deepseek41","DeepSeek V4.1",["fp8","fp16"],5,2,"DSpark",8),
        new("museglimmer","Muse Glimmer",["int8","nvfp4","fp8","fp16"],0,8,"DFlash 2",16),
        new("qwen35","Qwen 3.5",["fp16","int8","nvfp4"],2,8,"模型内置",16),
        new("qwen35moe","Qwen 3.5 MoE",["fp16","int8","nvfp4"],2,8,"模型内置",16),
        new("hy4flash","HY V4 Flash",["fp16","fp8","f32"],4,2,"DFLY",8),
        new("inkling2","Inkling 2",["fp16","fp8","int8","nvfp4"],2,2,"DSpark",16),
        new("ernie55","ERNIE 5.5",["fp8","fp16"],6,2,"DSpark",8,true),
        new("gemma4","Gemma 4",["fp16","fp8","nvfp4"],0,0,"模型内置",16),
        new("glm5next","GLM 5.3 Flash",["auto"],2,0,"Next-N",2,true),
        new("mistral5","Mistral 5",["fp8","int8"],6,0,"MTP",16)
    };
    internal static BasaltFamily For(string path)
    {
        string arch=ModelHost.PackArchitecture(path);
        var match=All.FirstOrDefault(f=>f.Arch==arch);
        if(match!=null) return match;
        // The launcher's old presets may be viewed before their disk is connected.
        if(arch=="" && (Path.GetFileName(path) ?? "").StartsWith("DeepSeek-V4.1",StringComparison.OrdinalIgnoreCase))
            return All[1];
        return All[0];
    }
    internal static void ValidatePack(string path)
    {
        string arch=ModelHost.PackArchitecture(path);
        if(arch.Length!=0 && !All.Any(f=>f.Arch==arch))
            throw new ArgumentException("内置引擎尚不支持模型架构 "+arch+"。请选择兼容的 .basalt 模型或对应的外部引擎。");
    }
    internal void Defaults(Dictionary<string,string> v)
    {
        v["gpu"]=v["gpu_id"]="";
        v["gpu_share"]=v["dual_workers"]=v["peer_reserve"]=v["ram_reserve"]="auto";
        v["resident"]=v["peer_exclusive"]="off";
        v["context"]="32768"; v["concurrency"]="1"; v["kv"]=Kv[0]; v["reserve"]="512";
        v["spec"]=v["drafter"]="auto"; v["ple"]="direct"; v["vision"]="off";
        v["conversation_mib"]="0"; v["max_reply"]="0"; v["api_model"]=ModelHost.DefaultApiModel;
        v["effort"]="high"; v["temperature"]="0.70"; v["top_p"]="0.95"; v["top_k"]="20";
    }
}
