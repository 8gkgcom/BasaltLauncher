# 上游项目与第三方声明

BasaltLauncher 是 Windows 桌面启动器。下列项目分别保留各自的版权和许可。表中的版本对应首次发布的内置引擎。

| 组件 | 版本与来源 |
| --- | --- |
| Basalt | [v0.12.0](https://github.com/jesdga95/basalt/releases/tag/v0.12.0) |
| Basalt-Ampere | [v0.12.0-ampere.2](https://github.com/dunkman/Basalt-Ampere/releases/tag/v0.12.0-ampere.2) |
| Basalt-Ada | [0.12.0-ada.1](https://github.com/KurrynDev13/Basalt-Ada) |
| Strata | [Niko1221/Strata](https://github.com/Niko1221/Strata)，详见引擎的第三方声明 |

内置引擎使用适配过的构建，涉及显存预留、内存管理和 Muse 分层等。各引擎压缩包保留了 `LICENSE`、`THIRD_PARTY_LICENSES` 和相应的 `launcher-native.patch` 或 `LOCAL_CHANGES.patch`。SM75 副卡工作来自 jackhax 的贡献。项目使用 Basalt 的网页资源和图标。

发布文件中的 .NET、Microsoft Edge WebView2 SDK、Visual C++ 运行库、NVIDIA CUDA 组件、CPython、Pillow 和 liblzma 等分别遵循各自的许可。构建脚本会将 .NET、WebView2 和 liblzma 的许可及声明还原到 `.runtime`。Python 及其依赖的许可随对应组件保存。模型权重需自行取得。

## Basalt 上游许可

```text
MIT License

Copyright (c) 2026 Jesús Gulfo

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
