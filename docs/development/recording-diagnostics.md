---
title: Modern 帧录制诊断
---

# Modern 帧录制诊断

启动进程前将环境变量 `MDA_RECORDING_DIAGNOSTICS` 设为 `1`。进程只读取一次，缺省关闭。诊断会增加采样、分配和事件开销，比较时保持相同设置。

完成录制并取得本次提交结果后读取 `D3D12FrameStatistics.RecordingSamples` 或 `ViewViewportFrameStatistics.RecordingSamples`。不要在失败或取消后把上次的统计复用于本帧。每份样本使用所在统计的 FrameId，ElapsedTicks 按 Stopwatch.Frequency 换算，AllocatedBytes 只计录制线程的托管分配。Detail 用分号分隔固定字段。重建设备后帧号可能重复。

编辑器需同时开启交互诊断。按同一会话中的 RelatedId 连接 capture.snapshot、render.record、下列样本和回调。CorrelationId 是输入编号，可能为零。新事件的 Value 是设备帧号。交互环有覆盖和竞争丢样，检查 OverwrittenEvents、ContendedEvents 及每帧实际阶段。缺样和未开启均记未知，不插零。事件时间戳对应写入时刻，不能据此还原阶段起点。

| 阶段 | 范围 |
| --- | --- |
| render.cpu.geometry | 既有几何缓存查找与缓冲绑定，空场景跳过查找 |
| render.cpu.scene | 场景录制，含其内各采样。sceneDraws 沿用渲染器口径。sortedDraws、gatherDraws、stencilDraws、resolveDraws 分列透明排序绘制、逐块收集、模板和逐块解析绘制，不能再加到总数上 |
| render.cpu.editor-depth | 编辑器辅助线可见性深度，calls 表示是否请求，draws 为不透明、透明及描边深度绘制之和 |
| render.cpu.transparent-plan | 场景内透明规划尝试。boundsIndices 为变形范围回退扫描索引数，projectedTriangles 为逐三角投影数，coverage 为非空覆盖数。tileVisits 含递归中间节点及空节点，coverageTests 含达到预算提前停止的那次求交，tiles 为输出块数 |
| render.cpu.transparent-sort | 场景内排序准备，包括生成连续段与必要的索引重排。triangles 为参与准备的三角数 |
| render.cpu.editor-depth-sort | 同上，仅计编辑器深度阶段内部排序准备 |
| render.gc-pause | 槽等待结束后到录制结束的进程累计 GC 暂停差，分配不适用记 -1。可能与任一阶段或其他线程重叠 |
| render.ui-queue | 编辑器投递到 UI 回调开始，含执行时已过期的回调。与 render.ui-presented 的等待重叠，后者只记录仍有效的回调 |

规划和排序的 calls 为本帧调用次数，零次表示未进入，重复采样累计实际工作量。规划可能在范围测试后退出并转入排序。计时包含抢占和驱动阻塞，父子阶段不可相加，也不要扣减进程暂停来推算纯 CPU 时间。GPU 执行时间未知，围栏、提交和呈现等待都不能替代设备时间戳。回调也不能证明画面已经上屏。
