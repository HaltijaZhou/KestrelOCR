# Kestrel OCR

面向普通核显 / CPU Windows 笔记本的 `.NET 10 + WPF` 离线 OCR 桌面工具，专注**常规增值税发票**（含一图多票与《销货清单》续页）与**通用表格**的结构化识别、左右对照校对与 Excel/CSV 导出。

## 架构概览

- `src/Kestrel.Core` (`net10.0`)：领域模型、本地设置持久化、模型清单与国内镜像断点续传/SHA256 校验、发票切分/解析/续页归并/校验、Excel/CSV/剪贴板导出。
- `src/Kestrel.Ocr` (`net10.0`)：`SkiaSharp` EXIF 方向纠偏与图像变换、`PDFtoImage` 线程安全 PDF 渲染、`RapidOcrNet` 文本识别、纯 C# `SLANetTableEngine` ONNX 表格推理与异步识别调度管线。
- `src/Kestrel.App` (`net10.0-windows`)：工业风极简三栏 WPF 工作台、双独立工作区（发票模式 / 表格模式）、首次启动模型下载向导、设置窗口。
- `tests/Kestrel.Tests` (`net10.0-windows`)：xUnit 单元测试套件。

## 开发构建与测试

前置要求：Windows 10/11 (x64)、`.NET 10 SDK`（或更高版本包含 `net10.0` 目标包）。

```powershell
# 还原并运行 Debug 测试
dotnet test Kestrel.slnx -c Debug

# 运行 Release 全量测试
dotnet test Kestrel.slnx -c Release
```

## 轻量化发布与打包

主程序采用 **Framework-Dependent** 模式发布，**不包含任何 `.onnx` 模型权重**。首次启动时会自动校验 `%LocalAppData%\KestrelOCR\models\`，缺失时弹出国内镜像一键下载向导。

```powershell
# 生成轻量发布目录 publish/win-x64 并验证零 .onnx 残留
pwsh -File scripts/publish-framework-dependent.ps1
```

若本机已安装 Inno Setup 6 或 7，可一键发布并生成安装包（产物位于 `publish/installer/`）。脚本会自动选用已安装的最新版本：

```powershell
pwsh -File scripts/build-installer.ps1
```

复用已有发布目录、跳过重新发布：

```powershell
pwsh -File scripts/build-installer.ps1 -SkipPublish
```

也可以手动分步执行：

```powershell
iscc installer/KestrelOcr.iss
```

## 模型清单维护 (`models-manifest.json`)

清单位于 [src/Kestrel.App/Resources/models-manifest.json](src/Kestrel.App/Resources/models-manifest.json)，记录了每个必备文件的 `role`、`relativePath`、`expectedBytes`、`sha256` 与多镜像 `mirrorUrls`（默认 `modelscope`，备用 `hf-mirror` 与 `github`）。更新模型版本时需同步更新字节数与小写十六进制 SHA256 校验值。
