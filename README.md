# DiskClean

面向 Windows / macOS 的磁盘空间分析与安全清理工具。**扫描阶段全程只读**，清理必须经过逐项核对与二次确认。

## 特性

- **只读扫描**：并行遍历、体积 / 类型 / 目录聚合、重复文件（体积分组 → SHA256 校验）、陈旧文件、自动识别候选（构建缓存、临时与日志文件）
- **可视化**：目录占用 Top 150、类型分布 Top 40、大文件 / 候选 / 陈旧文件列表、概览指标、CSV + HTML 报告导出
- **安全边界**：桌面 / 文档 / 下载 / 图片、AppData、`~/Library`、配置凭据目录、系统文件、符号链接、近期活跃文件禁止清理。保护规则同时校验**绝对路径每一段**，因此把受保护目录本身设为扫描根也绕不过去
- **两种清理模式**
  - 移入回收区（默认）：Windows 回收站 / macOS `~/.Trash` / Linux XDG Trash，可还原，**不立即释放磁盘空间**
  - 直接删除（不进回收区）：立即释放空间、不可恢复；默认关闭，需显式勾选并输入专用确认词「永久删除」
- **清空系统回收站 / 废纸篓**：底部提供独立操作，确认后先统计条目；统计时显示已扫描数量，删除时显示已处理数量、百分比和近期速度估算的 ETA。Windows 仅直接清理每个就绪卷上当前用户 SID 的 `$Recycle.Bin` 子目录，不提权且不可取消；macOS/Linux 清理当前用户在主目录与当前可访问挂载卷上的标准废纸篓，可在条目间取消。清理从卷根/文件系统根起逐组件不跟随符号链接或重解析点，并使用句柄相对原生操作；不会跨越废纸篓内部的嵌套挂载点。无法安全打开时失败关闭，不回退到路径式清理。home 或 `XDG_DATA_HOME` 路径含符号链接组件时，相应废纸篓位置不会被清理。预统计不完整或清理期间条目发生变化时，百分比/ETA可能不可用或不准确。
- **执行保障**：二次确认对话框、逐文件二次校验、每批最多 10 个、失败原因可读、清理结果逐条回显、界面即时同步、可选额外备份

## 技术栈

.NET 10 · Avalonia 12 · AtomUI 6.2.12 · 编译绑定（Compiled Bindings）· NativeAOT（Windows）

`global.json` 锁定 SDK 版本，建议使用匹配的 .NET 10 SDK。

## 构建

```bash
dotnet restore
dotnet build
dotnet run --project src/DiskClean/DiskClean.csproj
```

## 发布

配置文件位于 `src/DiskClean/Properties/PublishProfiles/`：

| Profile | 目标 | 说明 |
| --- | --- | --- |
| `NativeAOT` | win-x64 | 原生 exe，需 `-p:PublishAot=true` |
| `macOS-arm64` / `macOS-x64` | osx-arm64 / osx-x64 | self-contained，可在 Windows 上交叉发布 |
| `NativeAOT-macOS` | osx-arm64 | **必须在 Mac 主机编译**，NativeAOT 不支持跨平台编译 |

```bash
dotnet publish src/DiskClean/DiskClean.csproj -r win-x64  -c Release -p:PublishAot=true       -o publish/aot
dotnet publish src/DiskClean/DiskClean.csproj -r osx-arm64 -c Release --self-contained true    -o publish/osx-arm64
dotnet publish src/DiskClean/DiskClean.csproj -r osx-x64   -c Release --self-contained true    -o publish/osx-x64
```

Windows 上编译 NativeAOT 需要 MSVC 链接器与 Windows SDK 导入库；若环境没有独立 Windows SDK，可显式设置 `LIB` 指向 Visual Studio 自带的 `ScopeCppSDK/vc15/SDK/lib` 与 `vc15/VC/lib`。

**分发说明**

- NativeAOT 产物必须整目录分发：`libSkiaSharp`、`libHarfBuzzSharp`、`av_libglesv2` 等原生渲染库无法嵌入 exe
- macOS 需组织为 `.app` bundle（`Contents/Info.plist` + `Contents/MacOS/`）并保留可执行权限；未签名应用首次启动需先执行 `xattr -dr com.apple.quarantine DiskClean.app`

## 跨平台差异

| | Windows | macOS | Linux |
| --- | --- | --- | --- |
| 移入回收区 | Shell 回收站 API | `~/.Trash` | XDG Trash |
| 清空回收区 | 当前 SID 的 `$Recycle.Bin` 子目录 | `~/.Trash` | XDG Trash |
| 应用图标 | `.ico` | PNG | PNG |
| Win32 manifest | 仅 win-* RID 注入 | 不注入 | 不注入 |
| 打开目录 | `explorer.exe` | `open` | `xdg-open` |

平台差异统一收敛在 `src/DiskClean/Services/PlatformInfo.cs`；清理执行器按模式分派到 `RecycleBin`（可恢复）或 `PermanentDelete`（永久删除）。

## 目录结构

- `src/DiskClean/` — 应用源码、资源、平台适配和发布配置
- `src/DiskClean.Tests/` — 自动化测试

## 运行日志

关键操作会写入 `reports/diskclean.log`（已被 `.gitignore` 忽略）：命令是否触发、构造了多少清理目标、二次确认返回值、每个文件的处理结果。排查「点了删除但没反应」时先看这个文件。

## 安全提示

- 扫描报告与运行日志包含**本机真实路径与目录结构**，请勿提交到公开仓库
- 「直接删除」不可恢复，请确认已备份或确实不再需要
- 「清空回收站」同样不可恢复：Windows 仅清理就绪卷上当前用户 SID 的回收站目录；macOS/Linux 仅清理当前用户可访问的标准废纸篓位置。路径组件遇到符号链接/重解析点或无法安全打开时会失败关闭，不会使用路径式 fallback；因此 home 或 `XDG_DATA_HOME` 含符号链接组件时相关位置无法清理。权限错误、预统计不完整或条目变化可能使进度百分比/ETA不可用或产生估算偏差
- 移入回收区后仍需手动清空回收区才会释放空间；若开启了额外备份，还需删除 `backups/` 下的副本

## 许可证

Apache License 2.0，详见 [LICENSE](LICENSE)。
