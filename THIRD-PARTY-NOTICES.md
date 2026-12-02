# 第三方组件与模型许可声明

Kestrel OCR 本身以 **GNU Affero General Public License v3.0 或更高版本（AGPL-3.0-or-later）** 发布，完整条款见根目录 [LICENSE.txt](LICENSE.txt)。

Copyright (C) 2026 HaltijaZhou。

本文件列出随安装包分发或由程序在运行时下载的第三方组件、模型及其许可证。各组件的完整许可证全文位于 [`licenses/`](licenses/) 目录。

## 运行时组件

| 组件 | 版本 | 许可证 | 版权 / 上游 |
|---|---|---|---|
| RapidOcrNet | 4.2.0 | Apache-2.0 | Copyright BobLd · https://github.com/BobLd/RapidOcrNet |
| SkiaSharp | 3.119.1 | MIT | Copyright (c) 2015-2016 Xamarin, Inc.；2017-2018 Microsoft Corporation · https://github.com/mono/SkiaSharp |
| SkiaSharp.NativeAssets.Win32 | 3.119.1 | MIT（原生 Skia 为 BSD-3-Clause） | Microsoft Corporation；原生 Skia Copyright Google LLC |
| PDFtoImage | 5.1.1 | MIT | Copyright sungaila · https://github.com/sungaila/PDFtoImage |
| bblanchon.PDFium.Win32 | 139.0.7215 | Apache-2.0（NuGet 包装）；PDFium 本体 BSD-3-Clause | Copyright The PDFium Authors · https://pdfium.googlesource.com/pdfium/ |
| Microsoft.ML.OnnxRuntime | 1.29.0 | MIT | Copyright (c) Microsoft Corporation · https://github.com/microsoft/onnxruntime |
| Microsoft.ML.OnnxRuntime.Managed | 1.29.0 | MIT | Copyright (c) Microsoft Corporation |
| ClosedXML | 0.105.1 | MIT | Copyright ClosedXML Project · https://github.com/ClosedXML/ClosedXML |
| ClosedXML.Parser | 2.0.0 | MIT | Copyright ClosedXML Project |
| DocumentFormat.OpenXml | 3.1.1 | MIT | Copyright (c) Microsoft Corporation |
| DocumentFormat.OpenXml.Framework | 3.1.1 | MIT | Copyright (c) Microsoft Corporation |
| ExcelNumberFormat | 1.1.0 | MIT | Copyright ExcelNumberFormat contributors · https://github.com/andersnm/ExcelNumberFormat |
| SixLabors.Fonts | 1.0.0 | Apache-2.0 | Copyright Six Labors · https://github.com/SixLabors/Fonts |
| CommunityToolkit.Mvvm | 8.3.2 | MIT | Copyright (c) .NET Foundation and Contributors · https://github.com/CommunityToolkit/dotnet |
| Serilog | 4.1.0 | Apache-2.0 | Copyright Serilog Contributors · https://github.com/serilog/serilog |
| Serilog.Sinks.File | 6.0.0 | Apache-2.0 | Copyright Serilog Contributors · https://github.com/serilog/serilog-sinks-file |
| Clipper2 | 2.0.0 | BSL-1.0 | Copyright Angus Johnson · https://github.com/AngusJohnson/Clipper2 |
| RBush.Signed | 4.0.0 | MIT | Copyright RBush contributors · https://github.com/rawrunprotected/RBush |
| System.Numerics.Tensors | 9.0.0 | MIT | Copyright (c) .NET Foundation and Contributors |

说明：

- 上表中声明为 Apache-2.0 的 NuGet 包未附带独立的 `NOTICE` 文件；其许可证全文见 [`licenses/Apache-2.0.txt`](licenses/Apache-2.0.txt)。
- ONNX Runtime 原生库的完整第三方声明见 [`licenses/ONNX-Runtime-ThirdPartyNotices.txt`](licenses/ONNX-Runtime-ThirdPartyNotices.txt)。
- SkiaSharp 原生库（Skia）的完整第三方声明见 [`licenses/SkiaSharp-NativeAssets-ThirdPartyNotices.txt`](licenses/SkiaSharp-NativeAssets-ThirdPartyNotices.txt)。
- .NET 10 Desktop Runtime 由最终用户按微软的 MIT 许可自行安装，本安装包不包含该运行时。
- 安装包由 Inno Setup 生成；Inno Setup 的许可允许分发其生成的安装程序，Inno Setup 本身不包含在本项目的源码许可范围内。

## 模型权重

以下模型**不随安装包分发**，由程序在首次启动时根据 `models-manifest.json` 从 ModelScope / HF-Mirror / Hugging Face 下载到用户本地：

| 模型 | 用途 | 许可证 | 来源 |
|---|---|---|---|
| PP-OCRv4 det / cls / rec + `ppocr_keys_v1.txt` | 文本检测、方向分类、文字识别 | Apache-2.0 | PaddleOCR（Copyright PaddlePaddle Authors），经 RapidAI/RapidOCR 转换 |
| SLANet-Plus | 表格结构识别 | Apache-2.0 | PaddleOCR SLANet（Copyright PaddlePaddle Authors），经 RapidAI/RapidTable 转换 |

模型文件的使用、再分发与修改应遵守其各自的 Apache-2.0 条款及上游模型卡说明。

## 构建与测试工具（不随产品分发）

| 组件 | 版本 | 许可证 |
|---|---|---|
| Microsoft.NET.Test.Sdk | 17.14.1 | MIT |
| xunit | 2.9.3 | Apache-2.0 |
| xunit.runner.visualstudio | 3.1.4 | Apache-2.0 |

## 许可证升级注意事项

`SixLabors.Fonts` 当前锁定在 **1.0.0（Apache-2.0）**。Six Labors 从 2.0 起改用 **Six Labors Split License**（按营收分级的商业许可），该许可证与 AGPL-3.0 不兼容。升级 `ClosedXML`、`SixLabors.Fonts` 或任何间接引入 Six Labors 组件的依赖前，必须重新评估许可证，避免在不知情的情况下引入不兼容条款。
