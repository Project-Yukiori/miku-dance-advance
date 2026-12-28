---
title: 按指定帧号预览 PMA 工程
---

# 按指定帧号预览 PMA 工程

在安装了硬件 D3D12、Shader Model 6.0 和 DXC 的 Windows x64 环境中，用与正式单张 PNG 导出相同的现代渲染路径检查动作和光照。准备含至少 30 帧动画的现代工程，选择仅由自己控制的本地输出目录。该目录应已存在，路径各级均不能是符号链接或重解析点。保持工程、依赖和输出目录在运行期间不被其他进程改动。

## 在 PowerShell 中运行

从已构建的 MDA 目录运行。示例使用 PowerShell 7.3 或更高版本的标准原生命令参数传递。指定开关时不显示编辑器窗口，不启动命令监听。

```powershell
$request = @{
    frames = @(0, 15, 30)
    width = 640
    height = 360
    physicsMode = 'preroll'
    preRollFrames = 10
    destination = 'walk'
} | ConvertTo-Json -Compress
dotnet ./Mda.App.dll --preview-frames ./dance.pma ./output $request
if ($LASTEXITCODE -ne 0) { throw '预览未完成，请检查错误输出。' }
```

成功时退出码为 0。标准输出的 JSON 回执中，`destination` 是输出目录名，`physicsMode` 是物理模式。`frames` 按升序列出去重后的帧号，`preRollFrames` 按相同顺序列出每个目标的实际预滚帧数。上例请求中的 `preRollFrames` 是整数 `10`，回执中则是数组 `[0, 10, 10]`。`simulationTicks` 是整批预览的模拟总步数。

示例生成 `output/preview-walk/frame-00000000.png`、`frame-00000015.png`、`frame-00000030.png`。不写回工程，不包含音轨，背景不透明。选择新名称重跑，已有目录不会被覆盖。

命令失败时，如果已请求取消，退出码为 130，否则为 1。即使返回 130，暂存目录也可能未清理完毕。请查看标准错误输出，按下文的暂存规则核对。缺少设备或编译器时检查硬件与 `MMD_DXC_PATH`，不会以软件渲染替代。

## 采样规则

- `frames` 为 1 至 64 个整数，重复项也计入输入上限。源时间轴为每秒 30 帧，从 0 至工程末帧，越界时拒绝整组。宽高各为 1 至 1920，去重后总像素不超过 67,108,864。
- `off` 要求 `preRollFrames` 为 0。关闭分离副本的物理求值，直接定位动作和镜头，保留原工程的物理设置。
- `preroll` 要求 `preRollFrames` 为 1 至 300。每一张独立按工程物理配置和正式单帧导出的初始化策略求值，起点为目标帧减去预滚帧数，最早从 0 开始。例中三张分别预滚 0、10、10 帧。按 120 Hz 推进，每个源帧走四步。未启用物理的角色保持关闭。独立起算的结果可能与从片头连续模拟不同。
- `destination` 只接受 1 至 64 位 ASCII 字母、数字、下划线或连字符。先在输出根下暂存，全部成功后才改名发布。运行中取消或失败时不会发布一组不完整的图片。遇到清理错误时请先核对诊断和目录归属。

## 命令宿主

独立宿主 `--command-pipe` 和 `--mcp-stdio` 可追加 `--preview-output-root <已有绝对目录>`，并在 `--scopes` 中加入 `export.preview`。只给目录不会授予权限，只给权限也不会启用目录。Python 客户端可在打开工程后调用 `client.preview_frames([12, 0, 12], 320, 180, "review", document_id=doc, expected_revision=rev)`，成功后检查根目录下的 `preview-review`。

在[命令宿主](mcp-command-host.md)中通过 `HostCommandIpcServiceOptions.PreviewOutputRoot` 指定可信的绝对输出根。默认未配置时拒绝写入。IPC 命令 `export.preview_frames` 和 MCP 工具 `mda.export.preview_frames` 取当前工程，载荷与示例的请求对象相同。宿主负责限定根目录，调用方只能指定子目录名。

单独授予 `export.preview`，并按宿主协议携带命令标识、文档标识和期望修订号。MCP 还需要本次敏感操作确认。仅有 `export.run` 不能调用抽帧，只有抽帧权限也不能运行正式导出。成功发布不推进工程修订号。
