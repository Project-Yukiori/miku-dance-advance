# 独立角色宿主

在 Yukiori 源码根目录运行。宿主直接引用引擎工程，无需编辑器、用户配置或外部模型。示例生成一片三角形、一根骨、一个球形刚体和两帧动作键，分别演示采样、物理、插件、硬件离屏渲染与视频编码。各命令独立运行，成功输出 PASS，执行失败返回 1，参数不符返回 2。

## 从源码开始

已用根目录 build.py 构建的读者可直接跳到下方「回归验证」，使用那次构建的 DLL。单独构建宿主时，用根目录指定的 .NET SDK，在同一个 PowerShell 会话运行以下命令。纯托管模式可运行 animation、bepu 和 plugin。修改宿主、插件或引擎源码后，先重新构建，再用 --no-build 运行。

若要用 Bullet，先按根目录构建说明生成刚体桥，确保构建宿主时可找到 mmd_bullet.dll。也可以在构建前设置进程环境变量 BulletNativeLibrary，指向自己从相同源码构建的动态库绝对路径。

```powershell
$project = 'examples/EngineHost/EngineHost.csproj'
dotnet restore $project --locked-mode
dotnet build $project -c Release --no-restore
dotnet run --project $project -c Release --no-build -- animation
dotnet run --project $project -c Release --no-build -- bepu
dotnet run --project $project -c Release --no-build -- plugin
```

仅在对应的 Release 目录已有同源刚体桥时运行以下命令。

```powershell
dotnet run --project $project -c Release --no-build -- bullet
```

- `Ball.Load` 在内存中用 PmxWriter 和 VmdWriter 生成 PMX、VMD，再通过 PmxCharacterLoader.Load 读取两个流。动画命令按 0、4、0 帧采样，根骨 Y 为 8、12、8。接入自己的数据时，可从有权使用的文件打开只读流，替换这两个内存流。此示例没有纹理解析器。
- 两个物理命令分别新建角色，启用相应后端。在 120 Hz 下推进八步，逐步对照半隐式欧拉解与骨骼位置，Y 降至 7.4375，再复位。动态刚体接管根骨，这条路径与纯动画分开。没有刚体桥时可选 bepu，bullet 不会自动改用其他后端。
- Info 子工程只引用契约，构建后将程序集和清单放入输出目录的 plugins/Info。宿主只启用 example.info，执行命令并验证 API 3 回应和禁用后的撤销。请在干净输出目录中使用可信源码，插件进程内执行，没有安全沙箱。

## 离屏渲染与编码

Windows x64 需支持 D3D12 的硬件和 DXC。将同版本 dxcompiler.dll、dxil.dll 与 dxc.exe 放在一起。视频另需可信的外置 FFmpeg 和 FFprobe，FFmpeg 需支持 libx264。按各自许可获取，以下命令沿用本页单独构建的 $project。请确认工具版本与路径。仅渲染时省去 FFmpeg、FFprobe 变量和 video 命令，每次运行都使用新目录。

```powershell
$env:MMD_DXC_PATH = (Get-Command dxc.exe).Source
$ffmpeg = (Get-Command ffmpeg.exe).Source
$ffprobe = (Get-Command ffprobe.exe).Source
$frames = Join-Path $PWD ("frames-" + [guid]::NewGuid())
dotnet run --project $project -c Release --no-build -- render $frames
dotnet run --project $project -c Release --no-build -- video $frames $ffmpeg $ffprobe
```

render 用 CurrentSample 的形变顶点、固定索引和红色材质构造 Modern V2 场景。相机固定，三角形上移至画面之外。替换模型时需同步替换网格索引、材质与取景。输出 0.rgba 至 4.rgba，每帧 128 × 128，逐行 RGBA8，无文件头。每次使用新的私有目录。video 读取这五帧并输出每秒 30 帧的无声 motion.mp4，完成后验证解码。缺 GPU 或 DXC 时仍可运行前三条托管命令，缺编码器时可保留原始帧。不会将软件渲染当作硬件成功。

## 回归验证

用 Python 3 运行 check.py。默认只跑动画、Bepu 和插件。按可用能力追加参数，指定的能力失败会返回非零。完整模式还比较红色像素行、检查已有视频保持原字节，并以短一字节的首帧验证拒绝发布。两次预期异常的诊断会保留在输出中。

按实际构建方式二选一。另开终端时请重新设置对应的变量，切勿混用两次构建的输出。

**使用根目录 build.py 的输出**，将 $env:ModernCacheRoot 设为当时传给脚本的绝对目录，再运行

```powershell
$dll = Join-Path $env:ModernCacheRoot 'bin/EngineHost/Release/net10.0/EngineHost.dll'
```

**使用本页单独构建的输出**，在相同构建环境运行

```powershell
$project = 'examples/EngineHost/EngineHost.csproj'
$dll = dotnet msbuild $project -p:Configuration=Release -getProperty:TargetPath
```

先执行托管检查。

```powershell
python -B examples/EngineHost/check.py $dll
```

完整检查需要刚体桥、硬件渲染和编码器。按上节设置 $env:MMD_DXC_PATH、$ffmpeg 和 $ffprobe。无刚体桥时省去 --bullet，未配置编码器时省去 --video 及其两个参数。每次检查都重新生成目录名。

```powershell
$check = Join-Path $PWD ("check-" + [guid]::NewGuid())
python -B examples/EngineHost/check.py $dll --bullet --render $check --video $ffmpeg $ffprobe
```
