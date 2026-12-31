# BasaltLauncher

在 Windows 上选择 `.basalt` 模型，配置一张或多张 NVIDIA 显卡，启动本地 API。启动器提供模型方案、对话、运行日志和监控页面。

**[下载 BasaltLauncher.exe](https://github.com/8gkgcom/BasaltLauncher/releases/latest/download/BasaltLauncher.exe)** · [版本与校验值](https://github.com/8gkgcom/BasaltLauncher/releases) · [构建说明](BUILD.md)

![BasaltLauncher 启动参数页，展示模型选择、双卡协作、显存预留、KV 缓存和 API 设置](startup.png)

*图中使用示例模型路径和模拟的显卡、内存数据。*

## 第一次使用

1. 将 EXE 保存到独立目录。准备兼容的 `.basalt` 模型文件，模型权重需另备。
2. 打开“启动参数”，点击“选择文件…”添加一个或多个模型。首次启动也会识别同目录下已支持的模型。
3. 选择内置引擎和主卡。先用单卡或自动分配。需要双卡时，在“卡 2 · 副卡设置”选择协作方式、显存预留和分配比例。
4. 点击“启动模型”。服务就绪后可直接对话，或在兼容 OpenAI 接口的客户端填写下表中的参数。

| 客户端选项 | 首次安装的默认值 |
| --- | --- |
| Base URL | `http://127.0.0.1:8080/v1` |
| 模型 ID | `basalt` |
| API 密钥 | `basalt` |

**默认密钥是公开示例值。** 程序默认仅监听本机。如需局域网访问，请先换成自己的密钥，再更改监听地址，并仅允许可信设备连接。升级时会保留已保存的设置。

## 环境与模型

- 建议使用 64 位 Windows 10 或 11，推理需要兼容所选显卡和 CUDA 13 的 NVIDIA 驱动。单文件包含 .NET 桌面运行时、Python、VC++ 和推理组件，首次使用时按需解压，建议系统盘至少留出 2 GiB 空间。
- 请求统计、硬件监控和 API 请求详情使用系统 WebView2。缺少它时仍可使用启动、对话、显卡进程和日志。
- 内置 Basalt、Basalt-Ampere 和 Basalt-Ada 引擎，按所选模型和显卡组合匹配。RTX 30 系可参与主副卡组合。CMP 50HX 仅用作 Muse NVFP4 双卡分层的副卡。
- “选择文件…”读取模型包的架构元数据。可用的量化、缓存、视觉、草稿及多卡选项取决于模型包和硬件。GGUF 和 safetensors 不能直接加载。

| 支持的模型系列 | 可选多卡方式 |
| --- | --- |
| Qwen4 / Flash-Next、DeepSeek V4.1、HY V4 Flash、Inkling 2、ERNIE 5.5 | 专家协作、分层 |
| Qwen 3.5、Qwen 3.5 MoE | 预填充协作、分层 |
| Muse Glimmer | 分层 |
| GLM 5.3 Flash、Mistral 5 | 专家协作 |
| Gemma 4 | 仅单卡 |

## 设置与排错

- 每个模型方案可独立保存显卡、上下文、缓存、采样和 API 模型 ID。密钥、监听地址和端口由各方案共用。对话回复上限设为 `0` 时自动按剩余上下文计算。
- 配置优先保存在 EXE 同目录的 `launcher-settings.json`，目录只读时使用 `%LOCALAPPDATA%\BasaltLauncher\Profiles`。**分享时只复制 EXE。** 配置可能包含明文密钥、完整路径及设备标识。
- 启动异常可查看 `%LOCALAPPDATA%\BasaltLauncher\startup.log` 或 `%TEMP%\BasaltLauncher\startup.log`。反馈前请检查日志，去掉密钥、对话内容、用户名和本机路径。
- 需要释放空间时，先停止模型并退出其他实例，再从托盘菜单选择“清理旧版缓存…”。

[构建 Windows 单文件](BUILD.md) · [上游项目与第三方声明](THIRD_PARTY_NOTICES.md)
