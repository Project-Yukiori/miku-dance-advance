---
title: PMA 命令行工具
---

# 用脚本准备与检查 PMA 工程

外部编舞程序可以用 `inspect-pmx` 读取骨架，按模型的骨名生成标准 VMD，再用配方把素材装进一个新的 PMA 工程。请把 ZIP 布局、内部 JSON、资源摘要与版本迁移交给官方工程存储器。自己拼装压缩包可能遗漏资源引用和兼容性检查。操控已打开的工程请参阅[命令宿主与 MCP](mcp-command-host.md)。

## 从源码运行

在 Windows x64 上安装仓库指定的 .NET 10 SDK，在仓库根目录运行 PowerShell。命令行工具无需启动编辑器或创建设备。实际使用 Bullet 或软体求解器的工程仍需[构建相应原生桥](build.md)。

```powershell
$project = 'tools/Yukiori.PmaCli/Yukiori.PmaCli.csproj'
dotnet build $project -c Release
$cli = dotnet msbuild $project -nologo -getProperty:TargetPath -p:Configuration=Release
dotnet $cli inspect-pmx actor.pmx
dotnet $cli pack scene.json first.pma --verify
dotnet $cli inspect first.pma
dotnet $cli validate first.pma
dotnet $cli import-pmm old.pmm copy.pma --physics Bullet --style mmd --verify
```

仅处理可信来源的本地文件。配方可以指向本机文件，PMM 也可能引用绝对路径。两个写入命令都要求目标父目录已存在、目标名以 `.pma` 结尾且尚不存在。每次转换请换新文件名。加 `--verify` 会在发布前完整回读暂存副本。批量任务每份工程调用一次，检查 `$LASTEXITCODE` 再继续。

| 退出码 | 调用方处理 |
| --- | --- |
| 0 | 从标准输出读取一份 JSON。写入命令的检查结果在 `report`，另看 `diagnostics`。 |
| 1 | 检查标准错误中的数据、路径或运行时错误。重试前核实目标状态。 |
| 2 | 命令或选项不正确，查看标准错误的用法。 |

## 模型坐标和配方

`inspect-pmx` 返回模型空间的原始静止坐标。骨、表情、材质和纹理各自从 0 编号，重名时按索引区分。从 `parentIndex` 逐级找到 -1 即可得到父链。IK 列出控制骨、目标和链骨，刚体列出形状与操作模式，软体列出类型和材质。姿态提示只看两侧的「腕」至「ひじ」或「肘」方向。上下偏差在水平跨度的 18% 内记 T，向下 27% 至 174% 记 A，两侧不一致、缺名、重名或证据不足记 unknown。请以实际骨骼数据为准。

从下面的 UTF-8 JSON 开始。路径相对配方所在目录解析。模型内部的纹理路径则以每个模型各自所在的目录为界。只需要角色时，保留 `version` 和第一个模型的 `id`、`path`、`role` 即可。

```json
{
  "version": 1,
  "style": "star-rail",
  "models": [
    {"id":"actor","path":"actor.pmx","role":"Character","motion":"dance.vmd","position":[0,0,0]},
    {"id":"stage","path":"stage.pmx","role":"Environment","physicalStage":true}
  ],
  "sceneMotion": "camera-light.vmd",
  "settings": {"width":1280,"height":720,"physics":{"backend":"BepuMmd"}},
  "audio": "song.wav",
  "groups": [{"id":"00000000-0000-0000-0000-000000000001","name":"key"}],
  "lights": [
    {"name":"left","kind":"Point","position":[-4,12,2],"groupId":"00000000-0000-0000-0000-000000000001"},
    {"name":"fill","kind":"Directional","intensity":0.5}
  ]
}
```

- 模型 ID 在本配方内唯一。可选 `rotation` 为单位四元数 [x,y,z,w]，`scale` 为统一缩放，`initialFrame` 为工程初始帧，MMD 时钟每秒 30 帧。模型动作默认按代码页 932 读取，可设模型的 `ansiCodePage`。`sceneMotion` 负责相机、主光与自阴影。
- `role` 可选 `Character`、`Environment`、`Prop`、`Unspecified`。物理舞台只用于 Environment。传统室内外选择 `environmentIndoor` 与 `physicalStage:true` 互斥。需要外部亲时加 `"outsideParents":[{"model":"actor","boneIndex":0,"parentModel":"stage","parentBoneIndex":0}]`，先核实两侧骨号。可附加平移与旋转偏移。
- `settings.physics` 使用工程物理设置。未指定后端的新工程继承 BepuMmd。模型的 `physicsEnabled` 控制单独启停。PMM 转换必须明确传 `--physics Bullet` 保留传统选择，或传 `BepuMmd`、`Bepu` 主动切换。转换时，模型自阴影开关关闭会清除工程内编辑副本的自阴影投射与接收标志，开启时沿用各材质原值。转换沿用 PMM 有效重力和地面设置，切换求解器可能改变结果。旧工程继承规则由读取器处理。转换只支持至少有一个模型的 PMM 0002。普通附件、背景图片或视频的非零偏移和非默认缩放（0、1 以外）会阻止写出。已识别的 MME 辅助附件按编辑器规则提示，不保证复现 Classic 或 MME 效果。
- 如果模型名无法写入 VMD 的 20 字节头，按报错中的 PMM 模型编号显式指定短名，例如 `--model-header 0=hero`。多个模型分别传入该选项，每个编号只能指定一次。短名只用于动作头，不改原模型名，也不截断动作轨道名。
- 全局和单模型均可设 `style`，内置稳定 ID 为 `mmd`、`star-rail`、`wuthering-waves`、`endfield`。单模型覆盖优先。自定义 ID 需要目标宿主支持。灯类型有 Directional、Point、Spot 和 Area，可设 `color` 三分量、`rotation`、`range`、`enabled` 和 `castShadows`。音频用整数 PCM WAV，偏移 `audioOffsetTicks` 以 100 纳秒为单位。
- `sky` 形如 `{"enabled":true,"environmentId":"my-sky"}`，`postProcess` 形如 `{"entries":[{"effectId":"my-effect","enabled":true}]}`。请换成宿主已安装的 ID。`styleParameters.styles` 以画风 ID 为键，值使用 `PmaPluginParameterBag` 的 camelCase 字段，例如 `{"styleId":"my-style","modeId":"default","numberValues":{"gain":1}}`。这些描述只保存参数，不打包插件。

## 交付检查

默认拒绝缺失或越出模型目录的纹理。只有明确接受留空时才加 `--allow-missing-dependencies`。越界文件不会被收进副本。查看 `skippedTextures` 中的模型序号、纹理槽和原因，无法对应槽时槽号为空。报告记录本次导入，旧包若没有这份报告，不能从空槽推断原图是否缺失。此开关不会放宽模型、VMD、音频或工程完整性要求。

`inspect` 只核清单并列出格式、版本、工程 schema 与可选扩展，不验证全部资源摘要。`validate` 还通过工程存储器完整加载并构建会话。交付前将副本移到独立目录，在输入素材不再可用时执行验证。通过只说明支持范围内的工程可读取，不证明每张图都能解码、所有插件都已安装或渲染结果一致。

用仓库自带的小样本验收时，在上面的构建环境中运行以下命令，最后一个参数应是从未使用过的新目录。探针保留生成件和移走的输入，便于逐项核查。

```powershell
dotnet run --project tools/PmaCliProbe -c Release -- $cli (Join-Path $env:TEMP ([guid]::NewGuid().ToString('N')))
```
