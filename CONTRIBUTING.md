# 参与贡献

感谢你愿意为 Kestrel OCR 提交改进。提交代码、文档或测试前，请先阅读以下约定。

## 许可

本项目以 **AGPL-3.0-or-later** 发布。你提交的贡献将以同一许可证授权给所有下游用户；提交即表示你确认自己有权这样做。

提交请使用 DCO 签名：

```powershell
git commit -s -m "fix: ..."
```

`-s` 会在提交信息末尾添加：

```text
Signed-off-by: Your Name <you@example.com>
```

## 如果项目计划提供商业授权

当前贡献流程使用 DCO。若维护者未来需要以非 AGPL 条款提供商业授权，DCO 本身不足以覆盖外部贡献。届时应先引入贡献者许可协议（CLA）或版权转让协议，并在接受新的外部贡献前完成签署。已经以 AGPL 授权的历史贡献不会因此改变其授权。

## 开发约定

- 前置要求：Windows 10/11 (x64)、.NET 10 SDK。
- 提交前运行：

```powershell
dotnet test Kestrel.slnx -c Debug
```

- 不要提交 `.onnx` 模型权重、`bin/`、`obj/`、`publish/`、日志或本地测试导出文件。
- 新增第三方依赖前，确认其许可证与 AGPL-3.0 兼容，并同步更新 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
- 特别注意 `SixLabors.Fonts` 必须保持在 1.x；2.x 起改为 Six Labors Split License，与 AGPL-3.0 不兼容。
- 涉及发票解析规则或表格算法的改动，请附上脱敏后的测试样本或说明测试覆盖方式。

## 提交信息

建议使用简洁的 Conventional Commits 前缀，例如 `feat:`、`fix:`、`docs:`、`test:`、`chore:`。
