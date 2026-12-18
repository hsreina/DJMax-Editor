# DJMax Editor 代码审查报告

- **审查范围**：全仓库审查，覆盖 `DJMaxEditor.Core/`、`DJMaxEditor/`（含 `Files/`、`AudioPlayer/`、`DJMax/`、`Video/`、`Controls/`、`Preview/`、`UI/`、`Panels/`、`PropertyLayer/`、`Editor/`、`Diagnostics/`、`libs/`）、`DJMaxEditor.Tests/`、`fmod_load_test/` 及解决方案与工程配置（第三方 `libs/WinFormsUI` 与 FMOD 自动生成绑定除外）。
- **审查与修复时间**：2026-12-12
- **整改状态**：**全部 52 项（高危 21 / 中危 22 / 低危 9）已全部修复并通过验证**（Release & Debug 0 错误编译；`DJMaxEditor.Core.Tests` 3/3 通过、`DJMaxEditor.Tests` 205/205 通过含 20 项新增审计回归测试；`fmod_load_test/*.py` 语法通过；真实 BMS 谱面 `2nd Jewel_4K.bms` 109/109 采样加载与 FMOD Ex 播放端到端通过）。注：下方各条目中的原始行号为审查时定位快照。

---

## 总览统计

| 严重程度 | 发现数 | 已修复 | 主要涉及维度 |
| --- | :---: | :---: | --- |
| **高 (High)** | 21 | **21** | 路径穿越/SMB 凭据泄漏、命名管道无 ACL、XXE/XML DoS、非托管内存越界读、另存为/查找/加载弹窗崩溃、撤销链损坏、`.pt`/`.tech` 写入损坏、播尾重触与除零、FFmpeg 管道死锁、多处 GDI+/FMOD/内存泄漏、`app.config` 重定向错误与测试编译中断 |
| **中 (Medium)** | 22 | **22** | 关闭丢改、只读剪贴板越权修改、构造函数漏 `return` 抛 NRE、二进制/XML/BMS/TECH 解析边界漏洞、非单调时钟崩溃、FFmpeg 参数转义与 CWD 劫持、静默劫持 `.xml` 关联、FMOD/BGA 生命周期缺陷、渲染与预览逻辑/性能问题、辅助脚本缺陷 |
| **低 (Low)** | 9 | **9** | 导出元数据串扰、单例线程安全、`DEVMODE` 结构体截短、轻量级 GDI+ 泄漏、日志轮转、代码重复、巨型类/重复逻辑重构与大量死代码/临时私钥提交清理 |
| **合计** | **52** | **52** | **100% 完成修复与回归验证** |

---

## 高危问题（High）

### H-01 `[安全风险]` 加载谱面采样与 BGA 视频时存在路径穿越及 UNC/SMB 凭据泄漏
- **文件路径与行号**：
  - `DJMaxEditor/MainForm.cs:1421-1439` (`LoadDocumentSounds`)
  - `DJMaxEditor/Video/BgaPreviewForm.cs:348-375` (`DiscoverPath`)
  - `DJMaxEditor/Preview/GameplayPreviewControl.cs:466-493` (`DiscoverBgaPath`)
  - `DJMaxEditor/Files/tech/TechOpenFile.cs:80-89` (`ApplyBgmAudioTail`)
- **问题描述**：
  1. `LoadDocumentSounds` 直接用 `directory + "\\" + instrument.Name` 拼接来自不可信谱面（`.pt`/`.bms`/`.bytes`/`.xml`/`.tech`）的音频名并交给 FMOD `createSound` 与 `File.ReadAllBytes`（`OPENMEMORY` 回退）。
  2. `BgaPreviewForm.DiscoverPath` 与 `GameplayPreviewControl.DiscoverBgaPath` 直接对不可信 `.tech` JSON 中的 `tech.Bga` 执行 `Path.Combine(folder, tech.Bga)` + `File.Exists` 并立即传入 Media Foundation / `ffmpeg.exe`。
  3. `TechOpenFile.ApplyBgmAudioTail` 对所有 `"0-"` 开头的不可信乐器名执行 `Path.Combine(chartDirectory, name)` 并读取文件。
  - 在 .NET 中，若 `instrument.Name` 或 `tech.Bga` 为绝对路径、UNC 路径（如 `\\attacker\share\x.mp4`）或含 `..\` 穿越路径，打开谱面即自动越权访问目录外本地文件或发起外连 SMB 请求，在 Windows 上直接泄漏当前用户的 NTLMv2 认证哈希；含非法路径字符时还会在 `Path.Combine`/`File.OpenRead` 抛出未捕获异常。
- **修复建议**：
  - 抽取统一的安全相对路径解析方法：先拒绝 `Path.IsPathRooted(name)` 及含非法文件名/控制字符的输入，再用 `Path.GetFullPath(Path.Combine(baseDir, name))` 规范化，并强制校验结果以 `Path.GetFullPath(baseDir) + Path.DirectorySeparatorChar` 开头（`StringComparison.OrdinalIgnoreCase`）。
  - 顺手修正 `MainForm.cs:1433` 中 `i == 0 ? 1 : 0`（索引 0 是 `InsNum == 0` 的 `"none"` 已被 `continue` 跳过，该流式判断实际永不生效）。

### H-02 `[安全风险 / 挂起漏洞]` 单实例命名管道跨用户全局暴露、无 ACL 且同步读取可永久卡死
- **文件路径与行号**：
  - `DJMaxEditor/SingleInstance.cs:14-15, 121-140, 164-181`
  - 调用方：`DJMaxEditor/MainForm.cs:2193-2240`
- **问题描述**：
  1. `MutexName` 使用会话隔离的 `Local\`，但 `PipeName = "DJMaxEditor.SingleInstance.Pipe"` 位于全机共享的 `\Device\NamedPipe\`，且使用 `NamedPipeServerStream.MaxAllowedServerInstances` 且未配置 `PipeSecurity`。本机其他用户/会话或低权限进程可抢占或共享同名管道、窃取转发路径，或向已运行的编辑器注入任意路径（含 UNC 路径），触发强制置顶（`ForceForeground`）、`File.ReadAllBytes` 与模态弹窗。
  2. `ReadPayload`（L164-181）调用阻塞式 `pipe.Read(...)` 且无超时与 `_stop` 检查：恶意或异常客户端建连后不发 EOF 即可永久锁死唯一监听线程。
  3. 载荷超过 `MaxPayloadBytes` 时返回 `new string[0]`，仍会触发 `_onFiles(paths)` -> `ForceForeground()`。
- **修复建议**：
  - 将当前用户 SID 哈希（及会话 ID）纳入 `PipeName`；通过 `PipeSecurity` 仅授予 `WindowsIdentity.GetCurrent().User` 完全控制权，并将最大实例数限制为 `1`；改用带超时的 `ReadAsync` 与 `CancellationToken`；超长载荷直接丢弃不调用 `_onFiles`。

### H-03 `[安全风险]` `Serializer` 存在 XXE 漏洞；`CyclonXmlOpenFile` 未禁用 DTD 且存在无限循环 OOM DoS
- **文件路径与行号**：
  - `DJMaxEditor/libs/Serializer.cs:41-58`（已编译进主程序 `DJMaxEditor.csproj:314`）
  - `DJMaxEditor/Files/Cyclon/CyclonXmlOpenFile.cs:55-58, 111-118`
- **问题描述**：
  1. `Serializer.DeSerializeObject<T>` 先用 `XmlDocument.Load` 保留 `<!DOCTYPE>`，再交由 `new XmlTextReader(read)` 反序列化。在 .NET Framework 4.8 下 `XmlTextReader` 默认开启 `DtdProcessing.Parse` 与 `XmlUrlResolver`，存在 XXE（本地文件探测/SSRF）及实体膨胀 DoS 风险，且 `catch (Exception) {}` 吞掉了全部异常。
  2. `CyclonXmlOpenFile.DeserializeToObject` 直接将 `StreamReader` 传入 `XmlSerializer.Deserialize` 未禁用 DTD；更严重的是 L55 的 `for (ushort i = 0; i < songInfo.TrackCnt; i++)` 用 `ushort` 对比 `long`，畸形 XML 传入 `track_cnt="65536"` 时 `i` 回绕归零陷入死循环并耗尽内存。
- **修复建议**：
  - 移除无调用方的死代码 `libs/Serializer.cs`（若保留则改用 `XmlReader.Create(..., new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null })`）。
  - 在 `CyclonXmlOpenFile` 中为 `XmlSerializer` 包装禁用 DTD 的 `XmlReader`，校验 `songInfo.TrackCnt` 合理上限（如 `0..256`）并改用 `int` 计数器。

### H-04 `[安全风险 / 崩溃]` MediaFoundation 帧拷贝忽略原生缓冲长度（越界读）与尺寸乘法溢出
- **文件路径与行号**：
  - `DJMaxEditor/Video/MediaFoundationBgaSource.cs:607-668` (`CopyFrame`、`CopyRowsFromMemoryOrder`)
  - `DJMaxEditor/Video/IBgaSource.cs:67-84` (`BgaFrameBuffer.Resize`)
- **问题描述**：
  1. `IntPtr data = buffer.Lock(out maxLength, out currentLength);` 完全未检查 `currentLength`、`data == IntPtr.Zero`、`sample.BufferCount == 0`、`buffer == null` 或 `stride == int.MinValue`（`Math.Abs` 抛 `OverflowException`），直接向非托管内存拷贝 `destination.Stride * destination.Height` 或逐行拷贝。当视频解码返回截断/空/格式切换前缓冲时，会触发非托管内存越界读取（`AccessViolationException` 崩溃或堆内存泄露）。
  2. `BgaFrameBuffer.Resize` 未检查 `width * 4 * height` 的 32 位整数溢出，且在分配 `Pixels` **之前**就改写了 `Width`/`Height`/`Stride`；一旦分配失败，后续调用命中 `Width == width && Height == height` 会直接返回尺寸不匹配的旧数组。
- **修复建议**：
  - 在 `CopyFrame` 中校验 `sample.BufferCount > 0`、`buffer != null`、`data != IntPtr.Zero`、`stride != int.MinValue`，并强制校验 `(long)currentLength >= (long)(destination.Height - 1) * sourceStride + rowBytes` 后再 `Marshal.Copy`。
  - 在 `BgaFrameBuffer.Resize` 中限制最大宽高，使用 `checked(stride * height)` 先分配 `byte[] next`，成功后再提交 `Width`/`Height`/`Stride`/`Pixels`。

### H-05 `[安全风险 / 边界漏洞]` `PTOpenFile` 解析不可信 `.pt` 文件缺乏长度与流边界校验
- **文件路径与行号**：`DJMaxEditor/Files/pt/PTOpenFile.cs:79-110, 124-157, 161-208, 333`
- **问题描述**：
  - 未校验 `buff.Length >= 0x18` 即读取头部字段。
  - 循环读取最多 `ushort.MaxValue`（65535）条乐器表时未校验 `stream.Available`；L142 检查的是 `insNo > 1000` 而非 `insCnt > 1000`（与 `ChartFormatDetector.cs:23` 注释不符）。
  - 读取 76~78 字节的 `EZTR` 轨道头前仅检查了 `stream.Available < 4`。
  - 读取不可信 `int blockSize` 后直接计算 `eventsCount = blockSize / eventSize`，未校验 `blockSize >= 0`、`blockSize % eventSize == 0` 或 `blockSize <= stream.Available`，构造文件可触发越界异常或超大分配。
- **修复建议**：在所有定长/变长读取前显式校验 `stream.Available`，对 `insCnt`/`tracksCount`/`blockSize` 做合法上下界及整除校验，失败时统一抛出 `ChartLoadException`。

### H-06 `[Bug]` `SaveFileDialog.CheckFileExists = true` 导致“另存为”新文件完全不可用
- **文件路径与行号**：`DJMaxEditor/MainForm.Designer.cs:474-475`（使用处：`DJMaxEditor/MainForm.cs:2573-2610`）
- **问题描述**：`InitializeComponent()` 将 `saveFileDialog1.CheckFileExists` 设为 `true`（`OFN_FILEMUSTEXIST`）且 `ValidateNames` 设为 `false`，后续代码从未覆写。用户通过“Save As...”输入不存在的新文件名时会被 Windows 对话框直接拦截报错，而关闭 `ValidateNames` 又会放行含非法路径字符的文件名进入保存流程。
- **修复建议**：改为 `saveFileDialog1.CheckFileExists = false; saveFileDialog1.ValidateNames = true; saveFileDialog1.OverwritePrompt = true;`。

### H-07 `[Bug / 崩溃]` 复用的 `m_loadingForm` 被 `ShowLoadDiagnostic` 永久 Dispose 导致后续打开/保存全部崩溃
- **文件路径与行号**：`DJMaxEditor/MainForm.cs:1022, 1704-1705, 1999, 2006, 2033-2034, 2094, 2107-2108, 2113`
- **问题描述**：`m_loadingForm` 作为字段在全生命周期复用（且从未在主窗体关闭时释放）。只要打开过一次正常谱面（创建过 HWND），之后任意一次打开不支持或损坏文件走 `ShowLoadDiagnostic`（L1999/2006/2094）时，L2113 会对**非模态状态**的 `m_loadingForm` 调用 `Close()`——在 WinForms 中这会直接 Dispose 该窗体。之后每次调用打开/加密解密/保存都会在 `m_loadingForm.DisplayedMessage = ...` 或 `ShowDialog(this)` 抛出 `ObjectDisposedException`。此外若加载弹窗泵消息期间 `SingleInstance` 或拖放重入 `OpenFile`，二次 `ShowDialog` 也会抛 `InvalidOperationException`。
- **修复建议**：取消共享字段，每次打开/保存用局部 `using (var loading = new LoadingForm())`；删除 `ShowLoadDiagnostic` 中多余的 `m_loadingForm.Close()`；对并发重入的 `OpenFile`/`SaveFile` 加串行化保护。

### H-08 `[Bug / 崩溃]` 重复按 `Ctrl+F` 打开查找窗口必然抛出 `InvalidOperationException`
- **文件路径与行号**：`DJMaxEditor/MainForm.cs:2740-2758` (`findNotesToolStripMenuItem_Click`)
- **问题描述**：当 `m_findNotesForm` 已经可见时，再次触发 `Ctrl+F` 或菜单点击仍无条件执行 `m_findNotesForm.Show(this)`（L2755），.NET WinForms 对已可见窗体调用 `Show(owner)` 直接抛出 `InvalidOperationException`（同类 `ShowCommandPalette` 在 L701-711 已正确区分 `Show` 与 `Activate`）。
- **修复建议**：仅当 `!m_findNotesForm.Visible` 时调用 `Show(this)`，否则恢复 `WindowState` 并调用 `m_findNotesForm.Activate()`。

### H-09 `[Bug / 状态损坏]` 重命名轨道或采样后 `CanMerge` 恒真，吞掉之后全部撤销历史
- **文件路径与行号**：
  - `DJMaxEditor.Core/Undo/Action/RenameTrackAction.cs:23-30`
  - `DJMaxEditor.Core/Undo/Action/RenameInstrumentEventAction.cs:19-22`
  - `DJMaxEditor.Core/Undo/UndoManager.cs:64-67`
- **问题描述**：两者的 `CanMerge(UndoRedoAction action)` 完全忽略参数 `action`，仅检查 `m_trackData.TrackName == m_newTrackName` / `m_instrumentData.Name == m_newInstrumentName`。由于刚执行完 `Redo()`，该条件恒为 `true`。此后用户执行任何编辑（新增、删除、移动音符等），`UndoManager.ExecAction` 都会判定“可合并”并调用空实现 `Merge(action)`，**彻底不再入栈**，后续所有编辑全部无法撤销。
- **修复建议**：在 `CanMerge` 中校验 `action` 类型及目标对象引用相同，并在 `Merge` 中更新新名称；或直接删除这两处 `CanMerge` 重写。

### H-10 `[Bug / 数据损坏 & 性能瓶颈]` `PTSaveFile` 与 `ByteArrayStream` 存在二进制格式破坏、O(N²) 扩容写与加密保存失效
- **文件路径与行号**：
  - `DJMaxEditor/Files/pt/PTSaveFile.cs:33-250`
  - `DJMaxEditor/libs/ByteArrayStream.cs:11-29, 72-146, 153-244`
  - `DJMaxEditor/Files/pt/PTFile.cs:18, 28-38`
- **问题描述**：
  1. **二进制错位破坏**：`ByteArrayStream.WriteString(str, 0x40)` 调用 `str.PadRight(length, '\0')`，对 `null`（如默认 `TrackName`）抛 `NullReferenceException`，对超 64 字节字符串**不截断**，直接把后续 `EZTR` 轨道偏移全部挤歪；`PTSaveFile.cs:50` 写 `Instruments.Count - 1` 会在空表下溢或与实际写入条数不符；L82/89 按全部事件算 `blockSize`，但 L106-223 遇到未知 `EventType` 时漏写负载字节导致块长错位；v0 分支 `(byte)ins.InsNum` 静默截断 `>255` 的采样编号。
  2. **O(N²) 写性能**：`ByteArrayStream.Write` 每次写入都按精确长度 `Array.Resize`（且 `WriteUShort`/`writeInt` 逐字节 `new byte[1]` 调用），保存普通谱面触发数万次全数组拷贝，且 `stream` 未释放；`Seek`/`Read` 在负偏移和 EOF 处也存在越界/无符号回绕 bug。
  3. **加密保存恒失败**：勾选 Encrypt 保存 `.pt` 时调用 `EncryptDataOnline`，但 `PTFile.OnlineEnabled` 写死为 `false`，导致每次加密保存都静默返回 `false` 而未调用本地已实现的 `PtCodec.Encrypt`。
- **修复建议**：用 `using (var ms = new MemoryStream())` + `BinaryWriter` 替换 `ByteArrayStream`；精确统计实际写入的乐器与事件条数，定长字符串先判空、按 ASCII 截断至 `0x40` 再补零；加密保存改用离线 `PtCodec.Encrypt(ptffData)`。

### H-11 `[Bug / 静默丢数据]` `.tech` 谱面保存时静默丢失对初始（tick 0）BPM 的修改
- **文件路径与行号**：
  - `DJMaxEditor/Files/tech/TechmaniaChartWriter.cs:217, 363, 447-450`
  - `DJMaxEditor/Files/tech/TechmaniaChartSerializer.cs:594-607`
- **问题描述**：读取 `.tech` 时若 pulse 0 无 `bpmEvent`，解析器会合成一条 `Attribute = InitBpmTempoAttribute (1)` 的 tick 0 `Tempo` 事件供用户编辑。但保存时 `TechmaniaChartWriter` 仅用 `player.Tempo` 写 `patternMetadata.initBpm`（L217），同时 `CollectBpmEvents` 跳过带 `InitBpmTempoAttribute` 的事件（L447-450）；而在编辑器里修改该事件只更新 `evt.Tempo` 不更新 `player.Tempo`，保存后 BPM 修改被静默丢弃。
- **修复建议**：在 `TechmaniaChartWriter.Serialize` 中优先读取带 `InitBpmTempoAttribute` 的有效 `Tempo` 事件写入 `initBpm`，不存在时再回退 `player.Tempo`。

### H-12 `[Bug / 状态机 & 除零]` 播放结束瞬间重触 tick 0 音符；`Tempo <= 0` 导致 `Infinity` 卡死或崩溃
- **文件路径与行号**：`DJMaxEditor/DJMax/Player.cs:77-78, 124-138, 141-145, 232-237, 371-373`
- **问题描述**：
  1. **播尾重触**：`Update()` 先调用 `UpdateTimer()` 再调用 `UpdateAutoPlayEvents()`。当 `m_curTick > m_playerData.MaxTick` 时，`UpdateTimer()` 置 `IsStopped = true`、触发一次 `OnStatusChange`，再调 `Reset()` 将 `m_curTick` 与 `m_curEventIdx` 归零并二次触发 `OnStatusChange`；返回 `Update()` 后未检查 `IsStopped`，立即执行 `UpdateAutoPlayEvents()`，导致谱面播完瞬间**重新播放所有 tick 0 音符**（同时最后一帧恰好在 `MaxTick` 的音符反而被跳过）。
  2. **除零 / 负速**：`SetTempo(float tempo)` 未校验 `tempo > 0` 与有限性。空/异常 `PlayerData` 默认 `Tempo = 0.0f` 时 `m_period = +Infinity`，`Play(tick > 0)` 导致 `m_curMsTime` 溢出为 `long.MinValue`，随后 `MainForm` 的 `TimeSpan.FromMilliseconds` 抛 `OverflowException`；`HandlePlayEvent`（L372）也缺少 `eventData.Tempo > 0` 校验，负 BPM 会让 `m_curTick` 倒退。
- **修复建议**：在 `Update()` 中先派发至 `Math.Min(m_curTick, m_playerData.MaxTick)` 的事件再判定结束停播，且 `UpdateAutoPlayEvents()` 前检查 `if (IsStopped || IsPaused) return;`；在 `SetTempo` 入口拦截 `<= 0` / `NaN` / `Infinity` 并在 `Play`/`Reset` 回退 `120.0f`。

### H-13 `[Bug / 空指针 & 排序不变量破坏]` `TracksList` 空表崩溃/事件错发/清理残留；`TrackData.Events` 缓存排序键与校验键不一致
- **文件路径与行号**：
  - `DJMaxEditor.Core/Domain/TracksList.cs:11-17, 49-52, 83, 91-95`
  - `DJMaxEditor.Core/Domain/TrackData.cs:33-51, 161-171`
  - `DJMaxEditor.Core/Editing/SoundNoteSearch.cs:26`
- **问题描述**：
  1. `TracksList.MaxTick` 对空 `m_trackData` 调 `.Max(...)` 抛 `InvalidOperationException`；`NoteRemoved`（L91-95）错调 `TriggerEventAdded` 导致 `EventRemoved` 永不触发；`Clear()` 未解绑旧轨道事件且未清空 `Events` 数组（初始为 `null`、清空后残留旧谱面事件，`SoundNoteSearch.cs:26` 直接遍历可能抛 `ArgumentNullException` 或搜出旧谱面音符）。
  2. `TrackData.Events` 用 `IsOrderedByVirtualTick`（比较 `VirtualTick`）检查缓存有序性，但重建时却按整除后的 `Tick`（`VirtualTick / 6`）排序。只要同 `Tick` 内存在子拍逆序音符（BMS/TECHMANIA 常见），缓存就**每次访问都判定失效并重新分配排序**，且破坏 `TracksRenderer` 依赖 `VirtualTick` 递增的提前退出裁剪逻辑。
- **修复建议**：`TracksList.MaxTick` 判空返回 `0`；`NoteRemoved` 改调 `TriggerEventRemoved`；`Events` 初始化为空数组并在 `Clear()` 中解绑旧轨与重置；`TrackData.Events` 改为 `OrderBy(x => x.VirtualTick)`。

### H-14 `[Bug / 越界丢音符]` `MoveEventAction` 多步越界移动可致部分移动错乱与音符永久丢失
- **文件路径与行号**：`DJMaxEditor.Core/Undo/Action/MoveEventAction.cs:11-23, 93-127`
- **问题描述**：`MoveEvents` 边遍历边修改，遇到边界直接 `return` 导致前面已移、后面未移而 Undo 却记录全量位移；边界检查仅判断 `== 0` / `== Count - 1`，当 `|delta| > 1`（如 `TrackId=1` 且 `trackDelta=-2`）时绕过检查，无符号转换回绕为 `uint.MaxValue`，L123 已先从原轨移除该音符，随后 L124 `GetTrackAtIndex` 返回 `null` 抛出 `NullReferenceException`，音符彻底丢失。
- **修复建议**：像 `MoveEventsAction` 一样在修改任何事件前用 `long` 预校验全部目标轨道和 tick，或彻底淘汰 `MoveEventAction`。

### H-15 `[Bug / 死锁 & 竞态]` `BgaSourceResolver` 转码管道死锁、超时失效、并发写 `.part` 冲突及 `PATH` 引号崩溃
- **文件路径与行号**：`DJMaxEditor/Video/BgaSourceResolver.cs:29-47, 206-291, 343-412`
- **问题描述**：
  1. **超时失效与管道死锁（L249-258）**：同时重定向 `StandardError` 和 `StandardOutput`，并在 `WaitForExit(timeout)` **之前**同步串行调用 `StandardError.ReadToEnd()` + `StandardOutput.ReadToEnd()`。若 `ffmpeg` 挂起，程序永不到达 `WaitForExit`，5 分钟超时形同虚设；若 stdout 写满系统管道缓冲也会产生经典双端死锁；无 `CancellationToken`，切歌或退出后 `ffmpeg.exe` 成为孤儿进程。
  2. **并发转码竞态（L206-291）**：`GameplayPreviewControl` 与 `BgaPreviewForm` 同时打开同一 `.bik` 时会并发触发两次 `TryResolve`，共享同一个固定临时路径 `destination + ".part"`，两个 `ffmpeg -y` 同时写同一文件并互相删除/重命名；且缓存目录无大小上限、`SanitiseStem` 无长度截断（易超 260 字符）。
  3. **FFmpeg 探测竞态与引号崩溃（L345-352, L379）**：未加锁且先设 `_ffmpegProbeDone = true` 再调 `ProbeFfmpeg()`，并发线程会误读 `_ffmpegProbed == null`；`Path.Combine(directory.Trim(), "ffmpeg.exe")` 未去引号也无 `try/catch`，只要用户环境变量 `PATH` 中含带引号条目即抛 `ArgumentException`，使本次运行永久无法检测 FFmpeg。
- **修复建议**：仅重定向 stderr 并异步读取（或双流异步限长读取），先执行带超时/取消的 `WaitForExit` 再收尾并杀死超时/取消子进程（可用 Windows Job Object 兜底）；按 `destination` 加 `SemaphoreSlim` 合并并发转码并改用 `Guid` 唯一临时文件；对 `FindFfmpeg` 加锁、去除 `PATH` 引号、跳过非绝对路径并仅在成功后标记完成。

### H-16 `[Bug / 资源泄漏]` BGA 异步转码回调未拦截 `Dispose`，造成 MediaFoundation COM 与 `Bitmap` 永久泄漏
- **文件路径与行号**：
  - `DJMaxEditor/Video/BgaPreviewForm.cs:153, 280-346, 399-407`
  - `DJMaxEditor/Video/BgaPreviewControl.cs:87-107`
  - `DJMaxEditor/Preview/GameplayPreviewControl.cs:283-336, 348-361`
- **问题描述**：`BgaPreviewForm.Dispose` 与 `GameplayPreviewControl.Dispose` 均未递增 `_attachGeneration` / `_bgaAttachGeneration`。当异步 `Task.Run(BgaSourceResolver.TryResolve)` 在控件释放后完成，回调看到 generation 仍匹配且未检查 `IsDisposed`，会在已释放对象上重新打开 `MediaFoundationBgaSource`（增加 `MFStartup` 引用计数 + 原生 `SourceReader`）并创建新 `Bitmap`，随后访问已释放子控件抛异常，COM 与 GDI+ 资源永久泄漏。
- **修复建议**：在两处 `Dispose(bool)` 中递增 generation；`await` 后立刻检查 `if (IsDisposed || generation != ...)`；在 `BgaPreviewControl.TryOpen`、`BgaPlayer.TryOpen`、`MediaFoundationBgaSource.Open` 入口增加 `if (_disposed) return false;`。

### H-17 `[Bug / 泄漏]` 播放头残影、Technika 精灵缓存键碰撞、`StudioDropdown` 点击失效与 HWND 泄漏
- **文件路径与行号**：
  - `DJMaxEditor/Controls/Editor/EditorControl.cs:96-199` (`RepaintPlayheadStrip`)
  - `DJMaxEditor/Controls/TimelineV2/Renderers/TechnikaNoteArt.cs:29-31, 103-117, 157-172`
  - `DJMaxEditor/UI/StudioDropdown.cs:91-104, 471-540, 589-601`
- **问题描述**：
  1. **播放头残影**：`RepaintPlayheadStrip` 在 `!PlaybackPaintGateOpen()` 跳过重绘时仍调用 `RememberPlayheadStrip` 覆盖 `_playheadStripLastVirtualX`，导致下次允许重绘时按“未真正画过的位置”算脏区域，非跟随滚动播放时在时间轴上留下无法擦除的残影竖线。
  2. **精灵图碰撞**：`TechnikaNoteArt.ScaledImageFor` 用 `(AssetIdFor(kind) * 64) + size` 作为字典键，但 `TryDrawPlayfieldHead` 传入的 `size` 无 `< 64` 上限（预览常见 `64..140+ px`），例如 `Basic(1)@110px` 与 `ChainHead(2)@46px` 同为 `174`，直接画错音符且字典无限增长不释放。
  3. **下拉框失效与泄漏**：`StudioDropdown.OpenDropdown` 在 `Editable` 筛选模式下未给建议项挂载 `item.Click` 导致点击无反应；每次打开都新建 `ToolStripDropDown` 但关闭和 `Dispose` 时从未释放，连续按键泄漏大量 Win32 HWND；`Editable = false` 也不隐藏 `_editor`。
- **修复建议**：被节流跳过时不更新 `_playheadStripLastVirtualX`（视口变更时置 `_playheadStripValid = false`）；`ScaledImages` 改用 `(int assetId, int size)` 复合值类型键并设容量上限与释放；`StudioDropdown` 统一绑定 `Click`、在关闭/销毁时释放 `ToolStripDropDown` 并在 `Editable` setter 中同步 `_editor.Visible`。

### H-18 `[性能瓶颈]` `TracksList` 逐条增删触发 O(N² log N) 全谱面重排与 GC 抖动
- **文件路径与行号**：
  - `DJMaxEditor.Core/Domain/TracksList.cs:73-95`
  - `DJMaxEditor.Core/Domain/TrackData.cs:117-124, 143-149, 190-201`
  - `DJMaxEditor/Files/pt/PTOpenFile.cs:197-437`、`Files/bytes/TrailerChartReader.cs:104-177`、`Files/Cyclon/CyclonXmlOpenFile.cs:55-106`
  - `DJMaxEditor.Core/Undo/Action/AddEventAction.cs:23-48`、`RemoveEventAction.cs:25-42`、`MoveEventsAction.cs:111-126`
- **问题描述**：每次 `TrackData.AddEvent` / `RemoveEvent` 都会全量 `m_events.Max(...)` 并触发 `TracksList.NoteAdded/NoteRemoved`，后者立刻执行 `m_trackData.SelectMany(x => x.Events).OrderBy(x => x.Tick).ToArray()` 重排整张谱面。三个加载器都是先把轨道加入 `TracksList` 再逐条 `AddEvent`，Undo 批量操作也逐条增删，万级音符谱面加载/撤销会产生数千次全谱排序与巨量临时数组分配。
- **修复建议**：将 `TracksList.Events` 改为脏标记按需重建；`TrackData.AddEvent` 按 O(1) 增量更新 `_maxTick`；加载器改为先收集列表再批量 `AddEvents`（或先填事件再 `AddTrack`），并给 `TrackData` 增加批量 `RemoveEvents`。

### H-19 `[资源泄漏]` 标签页关闭、FMOD 音频引擎、GDI+ 渲染与 UI 控件存在系统性泄漏
- **文件路径与行号**：
  - `DJMaxEditor/MainForm.cs:1278-1295, 1345-1372, 1513-1553, 1691-1699`
  - `DJMaxEditor/AudioPlayer/AudioPlayerFmodEx.cs:14-25, 49-99, 381-458` & `AudioPlayer.cs:3-36`
  - `DJMaxEditor/Controls/Editor/EditorControl.cs:302-328, 554-622`、`EventSelectMode.cs:54-57, 348-350`、`TracksRenderer.cs:24-34`、`Renderer.cs:53`、`EventRenderer.cs:86`、`NullEventRenderer.cs:140-142`
  - `DJMaxEditor/UI/StudioCommandPaletteForm.cs:480-517`、`StudioStatusRail.cs:43-88`、`StudioDocumentRail.cs:32-57, 109`
  - `DJMaxEditor/Preview/TechnikaPlayfieldRenderer.cs:60, 72, 1452-1463`、`TechnikaNoteSprites.cs:473-503, 1049-1053, 1276-1285`、`GameplayPreviewForm.cs:230, 459-497`
- **问题描述**：
  1. **标签页与 FMOD 原生句柄泄漏**：`DocumentForm_FormClosed` 未从 `_wiredEditorForms` 移除已关窗体也未解绑 8 个事件，`SetActiveDocument(null)` 未解绑 `PropertiesForm`/`GameplayPreview`/`BgaPreview`，每关一个标签页整份 `EditorForm` + `PlayerData` 永久常驻内存；“另存为”修改 `SourcePath` 未同步迁移 `m_audioPlayer` 的 context key，导致旧 FMOD `Sound` 表永久泄漏且切回标签页时从错误目录重载音频。
  2. **FMOD 引擎未释放**：`IAudioPlayer` / `AudioPlayerFmodEx` 未实现 `IDisposable`，10ms `Timer`、全部 `FMODEX.Sound`、`ChannelGroup`、`FMODEX.System` 退出时从未释放。
  3. **GDI+ 句柄高频/逐页泄漏**：
     - `StudioCommandPaletteForm.RefreshEntries` 每次搜索按键为**每一行**新建 2 个 `Font` 且不释放；
     - `StudioStatusRail.OnPaint` 与 `TechnikaPlayfieldRenderer.DrawCountdown` **每帧**新建不释放的 `StringFormat`；
     - `EditorControl` 未在 `Dispose` 中解绑文档/单例 `UndoManager` 与释放 `_selectMode`/`TracksRenderer`/`Renderer`（每开闭标签页漏 ~25+ GDI+ 句柄）；
     - `TechnikaNoteSprites.LoadLocal` 切片克隆后未释放整张源图，样式切换/异步覆盖/关闭预览时所有切片图、`_chrome`、`ToolTip`、`StudioDocumentRail` 菜单与缩放位图均未释放。
- **修复建议**：
  - 在 `DocumentForm_FormClosed` 与 `SetActiveDocument(null)` 完整解绑并移除引用；为 `ChartDocument` 独立保存音色上下文键（或在 `IAudioPlayer` 增加 `RenameSoundContext`）。
  - 让 `IAudioPlayer : IDisposable` 并在 `MainForm.OnFormClosed` 释放；为 `EditorControl`、各 Renderer、`TechnikaNoteSprites`、`StudioDocumentRail`、`GameplayPreviewForm` 补齐 `Dispose(bool)`，复用 `Font`/`StringFormat` 或用 `using` 包裹。

### H-20 `[Bug / 资源泄漏]` `UnpackMe.SDK.Standard` 异步流提前释放必崩且重复添加 `StreamContent`
- **文件路径与行号**：
  - `DJMaxEditor/libs/UnpackMe.SDK.Standard/Extensions/HttpContentExtensions.cs:9-16`
  - `DJMaxEditor/libs/UnpackMe.SDK.Standard/Request/RequestHandler.cs:36-128`
- **问题描述**：`ReadAsFileAsync` 非 `async` 方法，在 `CopyToAsync(fileStream)` 尚未完成时退出 `using` 块立即释放 `fileStream`，必然触发 `ObjectDisposedException`；`PostStream`（L50-51）将同一个 `StreamContent` 连续 `multipart.Add` 两次破坏请求体；所有 `HttpResponseMessage`/`HttpContent` 均未 `Dispose`，且用 `.Result`/`.Wait()` 易死锁，`GuardAgainstInvalidStatus` 遇非 JSON 错误响应抛异常。
- **修复建议**：由于本地离线 `PtCodec` 已完全取代该失效线上服务，建议直接移除 `UnpackMe.SDK.Standard` 依赖；若保留则改 `async/await`、删重复 `Add`、用 `using` 管理 HTTP 对象并防御非 JSON 响应。

### H-21 `[构建与运行风险 / 工程规范]` `app.config` 程序集重定向错误、测试工程无法编译与解决方案构建配置失配
- **文件路径与行号**：
  - `DJMaxEditor/app.config:8-35`（对比 `DJMaxEditor/DJMaxEditor.csproj:80-127`）
  - `DJMaxEditor.Tests/UI/StudioShellFoundationTests.cs:238-265, 284-302`（对比 `DJMaxEditor/UI/StudioDocumentRail.cs:169-196`）
  - `DJMaxEditor.sln:6-67`、`DJMaxEditor.Tests/DJMaxEditor.Tests.csproj:16-31`
- **问题描述**：
  1. **`app.config` 重定向失效**：全部 7 个 `<bindingRedirect>` 均指向已不存在的旧版本（例如 `System.Text.Json` 写 `8.0.0.5` 而实际交付 `10.0.0.12`，`System.Buffers` 写 `4.0.3.0` 实际 `4.0.5.0`），且 `System.Runtime.CompilerServices.Unsafe` 的 `publicKeyToken` 错写为 `cc7b13ffcd2ddd51`（实际为 `b03f5f7f11d50a3a`），缺少 `System.Numerics.Vectors`/`System.IO.Pipelines` 重定向，运行 `.tech` JSON 解析/序列化时存在 `FileLoadException` 风险。
  2. **测试编译中断与陈旧断言**：`StudioShellFoundationTests` 仍调用旧 5 参数 `ShowDocument` 及已删除的 `CapabilityText`/`IsLocked` 属性导致 `DJMaxEditor.Tests` 编译失败；`StudioDocumentRail_OffersAllTransientWorkspacePresets` 也与当前仅返回 `{ Editing, Compact }` 不一致。
  3. **解决方案与引用错配**：根 `DJMaxEditor.sln` 未纳入 `DJMaxEditor.Tests`，在 `Any CPU`/`x64` 配置下缺少 `DJMaxEditor` 的 `.Build.0`（默认构建静默跳过主程序），且 `UnpackMe.SDK.Standard` GUID 不一致；`DJMaxEditor.Tests.csproj` 通过 `<HintPath>` 优先引用 `bin\Release\DJMaxEditor.exe` 而非 `<ProjectReference>`，Debug 开发时静默测试旧 Release 产物。
- **修复建议**：同步更新 `app.config` 全部版本与 `PublicKeyToken`（或开启 `AutoGenerateBindingRedirects`）；修复 `StudioShellFoundationTests` 并将 `DJMaxEditor.Tests` 纳入根 `DJMaxEditor.sln` 改用 `<ProjectReference>`，补齐 `.Build.0` 配置。

---

## 中危问题（Medium）

### M-01 `[Bug / 数据丢失]` 关闭脏文档保存失败/取消后仍被标为干净；`File -> Exit` 绕过取消拦截
- **文件路径与行号**：`DJMaxEditor/MainForm.cs:1441-1511, 2841-2845`
- **问题描述**：`DocumentForm_FormClosing` 与 `ConfirmCloseDirtyDocuments` 点击“是”调用无返回值的 `SaveDocument` 后无条件设 `document.IsDirty = false`，即使用户取消另存为、谱面只读或写盘失败也会丢弃修改直接关闭；`exitToolStripMenuItem_Click` 在 `this.Close()` 后紧接 `Application.Exit()`，即使用户在关闭确认框点“取消”程序仍会被强制退出。
- **修复建议**：让 `SaveDocument`/`SaveFile` 返回 `bool`，保存未真正完成时保持 `IsDirty = true` 并取消关闭；删除 `exitToolStripMenuItem_Click` 中多余的 `Application.Exit()`。

### M-02 `[Bug / 泄漏]` `ChartClipboardService.PasteAt` 越权改写只读文档乐器表，且静态缓存强引用已关闭文档
- **文件路径与行号**：`DJMaxEditor.Core/Editing/ChartClipboardService.cs:14-21, 44, 82-142`
- **问题描述**：`PasteAt` 在检查 `Capabilities.CanEdit` 和校验目标坐标前就调用 `ResolveInstrument` 向 `Model.Instruments` 新增条目（绕过只读保护且无法随 Undo 回滚）；静态 `_shared.SourceDocument` 强引用最后一次复制的 `EditorDocumentContext`，关闭标签页后阻止整份文档被 GC 回收。
- **修复建议**：在 `PasteAt` 入口先通过 `DocumentMutationGuard.CanMutate` 校验并在预检所有目标后再添加乐器（纳入 Undo）；`SourceDocument` 改为 `WeakReference<EditorDocumentContext>`。

### M-03 `[Bug / 空指针]` 4 个 Undo Action 构造函数设 `Cancel = true` 后漏写 `return;` 立即抛 NRE
- **文件路径与行号**：
  - `DJMaxEditor.Core/Undo/Action/AddEventAction.cs:11-21`
  - `DJMaxEditor.Core/Undo/Action/RenameInstrumentEventAction.cs:7-17`
  - `DJMaxEditor.Core/Undo/Action/RenameTrackAction.cs:11-21`
  - `DJMaxEditor.Core/Undo/Action/SetSoundAction.cs:9-18`
- **问题描述**：入参为 `null` 时虽然设置了 `Cancel = true;`，但未 `return`，下一行立刻访问 `eventsList` / `instrumentData.Name` / `trackData.TrackName` / `m_eventData.Instrument` 抛出 `NullReferenceException`。
- **修复建议**：在每处 `Cancel = true;` 后立即 `return;`。

### M-04 `[Bug / 数据损坏]` `TQSaveFile.Save` 校验前截断目标文件，且存在 `insCount` 下溢与空名异常
- **文件路径与行号**：`DJMaxEditor/Files/bytes/TQSaveFile.cs:34, 41, 50-73`
- **问题描述**：先以 `FileMode.Create` 打开目标文件再校验乐器名长度 `<= 0x40`，校验失败返回 `false` 时已把原文件清空为 0 字节；L41 写 `Instruments.Count - 1` 存在空表下溢或数量错位；L60 对 `ins.Name` 缺少 null 检查。
- **修复建议**：先在内存完成全部校验与序列化再原子写入/替换目标文件；统计实际写入的乐器数量并对 `ins.Name` 判空。

### M-05 `[Bug / 崩溃]` `CyclonXmlOpenFile` 时长整除截断、除零溢出及多处未判空/重复 ID 崩溃
- **文件路径与行号**：`DJMaxEditor/Files/Cyclon/CyclonXmlOpenFile.cs:40-106`
- **问题描述**：L46 `songInfo.Ms / 1000` 为整数除法，截断最多 999 ms；`songInfo.Tpm == 0` 时 L41 产生 `Infinity` 导致 L45 `Convert.ToUInt32` 抛 `OverflowException`；反序列化节点及 `tracks.SingleOrDefault` 未判空；`Instruments.SingleOrDefault` 在 XML 含 `idx="0"` 或重复 `idx` 时抛 `InvalidOperationException`。
- **修复建议**：改为 `songInfo.Ms / 1000f`、校验 `Tpm > 0`、对 XML 节点和轨道查找判空，乐器索引改用 `Dictionary<ushort, InstrumentData>`。

### M-06 `[Bug / 崩溃]` `PTOpenFile` v1 与 `TrailerChartReader` 遇 `insNo == 0` 或重复乐器 ID 抛未捕获异常
- **文件路径与行号**：`DJMaxEditor/Files/pt/PTOpenFile.cs:244-245`、`DJMaxEditor/Files/bytes/TrailerChartReader.cs:129`
- **问题描述**：两者预添加 `InsNum = 0 ("none")` 后用 `Instruments.SingleOrDefault(ins => ins.InsNum == insNo)` 查找，文件若定义 `insNo == 0` 或重复 ID 会抛出 `InvalidOperationException`（破坏 `TrailerChartReader` 仅抛 `ChartLoadException` 的契约）。
- **修复建议**：在读取乐器表时构建 `Dictionary<ushort, InstrumentData>` 并以 `TryGetValue` 查找。

### M-07 `[Bug / 边界]` BMS/BMSON 序列化存在 999 小节越界、`NaN`/`Infinity` 穿透及 2P 轨道丢失
- **文件路径与行号**：
  - `DJMaxEditor/Files/bms/BmsChartSerializer.cs:54-61, 454-485, 640-653`
  - `DJMaxEditor/Files/bms/BmsonChartSerializer.cs:87-95, 107, 153-163, 170-173`
  - `DJMaxEditor.Core/Editing/ChartEditController.cs:200-226`
- **问题描述**：`BuildOutputMeasures` 先 `measure++` 再判断 `measure > 999`，含 `#999` 小节的合法 BMS 往返必抛异常；`#mmm02`、`ParseDouble`/`ParsePositiveDouble` 与 `SetSelectionTempo` 未拦截 `NaN`/`Infinity`，可致 tick 溢出或写出非法 JSON；`BmsonChartSerializer` 存在 `int` 脉冲溢出风险，且 `ChannelToLane` 将所有 2P 通道（`21..29`/`61..69`）归入 BGM 导致 2P 键位丢失。
- **修复建议**：将 `measure > 999` 移至写入新小节前；所有浮点解析与 BPM 编辑统一拦截 `IsNaN`/`IsInfinity`；改用 `long` 计算 `lastMeasure` 并支持 2P 映射。

### M-08 `[Bug]` `.tech` Drag 音符因 Pan 量化不往返被拉直；畸形 `.tech` JSON 形状触发未捕获异常
- **文件路径与行号**：
  - `DJMaxEditor/Files/tech/TechmaniaChartSerializer.cs:256, 295, 360, 809-810`
  - `DJMaxEditor/Files/tech/TechmaniaChartWriter.cs:167-178, 346-353, 558-638`
- **问题描述**：`-100..100` 的 Pan 压缩到 `0..127` 后约 36% 数值无法无损往返，`TechmaniaChartWriter.cs:170` 用原值对比反量化值导致未改动的 Drag 曲线匹配失败、保存时被压扁为直线；`ParsePattern` 未校验 `pattern.ValueKind == JsonValueKind.Object`，`PatchActivePattern`/`LoadVerbatimDrags` 直接调 `JsonNode.Parse(...).AsObject()` 遇 `"null"`/`"[]"` 抛 NRE/`InvalidOperationException`。
- **修复建议**：Drag 原样匹配改为比较双方量化后的模型 Pan；校验 `JsonValueKind.Object` 并使用 `as JsonObject` 判空。

### M-09 `[Bug / 边界]` `EventData.Duration` / `PlayerData` 结束 tick 溢出；`ChartFormatDetector` 遇 >1 MB 空白抛异常
- **文件路径与行号**：
  - `DJMaxEditor.Core/Domain/EventData.cs:38-48`
  - `DJMaxEditor.Core/Domain/PlayerData.cs:74, 144-179`
  - `DJMaxEditor/Files/FormatDetection/ChartFormatDetector.cs:127-146`
- **问题描述**：`EventData.Duration` setter 无钳位地 `(ushort)(value * 6)`，`Duration > 10922` 静默回绕；`ResolveEndTick()` / `EndTickFromTrackDuration()` / `VirtualMaxTick` 缺少向 `int.MaxValue / 6` 钳位；`ChartFormatDetector.LooksLikeTechmania` 扫描全文件空白后用 `limit - i` 传给 `GetString`，超过 1 MB 前导空白时 `limit - i < 0` 抛 `ArgumentOutOfRangeException`（违反检测器永不抛异常的契约）。
- **修复建议**：对 `VirtualDuration` 与最大 tick 做安全钳位；在 `LooksLikeTechmania` 中增加 `if (i >= limit) return false;`。

### M-10 `[Bug / 线程安全]` 后台打开/保存线程 `ShowOnUi`/`Logs_OnWrite` 缺少释放保护及共享状态竞态
- **文件路径与行号**：`DJMaxEditor/MainForm.cs:1121-1136, 1657-1706, 1894-1898, 2031-2034, 2098-2108`
- **问题描述**：`ShowOnUi` 与 `Logs_OnWrite` 调 `BeginInvoke` 前未判断 `IsDisposed || Disposing || !IsHandleCreated`（且 `Logs.OnLogWrite` 退出时从未退订），窗体关闭瞬间工作线程回写会抛出未处理异常终止进程；`OpenEncryptedPt` 直接改写单例 `PTOpenFile` 的 `SourceOverride`/`FromEncryptedSource` 存在竞态；`SaveFile` 在后台线程序列化 `PlayerData` 时前台播放定时器仍在读写同一模型。
- **修复建议**：增加窗体句柄与释放检查，在 `OnFormClosed` 解绑 `Logs.OnLogWrite`；解密字节以参数传递而非挂在单例上；保存前暂停播放或做只读快照。

### M-11 `[Bug / 时钟]` 非单调 `CustomTimer` 可致回拨崩溃；`Player` 播放期编辑错位与暂停/重置状态漏洞
- **文件路径与行号**：
  - `DJMaxEditor/libs/CustomTimer.cs:7-24`、`DJMaxEditor/MainForm.cs:3132-3141`
  - `DJMaxEditor/DJMax/Player.cs:45-60, 88-121, 215-231, 338-361`
- **问题描述**：
  1. `CustomTimer` 基于 `DateTime.Now`（约 15.6ms 粒度且非单调），系统校时/DST 回调会使 `m_curMsTime` 变负，导致 `MainForm` 的 `new DateTime(tm.Ticks)` 每 8ms 抛 `ArgumentOutOfRangeException`。
  2. `Player.Reset()` 未清零 `m_leftMsTime` 且对非 BMS 谱面把 `m_period` 置回 `1.0`；`Resume()` 清零 `m_leftMsTime` 每次暂停引入漂移；`Pause()` 未拦截 `IsStopped`；播放期间增删音符会导致 `m_curEventIdx` 与重建后的 `Tracks.Events` 错位；单帧跨越变速点时整帧按旧速度推进。
- **修复建议**：`CustomTimer` 改用单调高精度的 `Stopwatch` 并对负 delta 钳位，`PlayerTimer_Tick` 改用 `TimeSpan.ToString(@"hh\:mm\:ss")`；完善 `Reset`/`Pause`/`Resume` 状态机与 `Events` 数组变更重定位。

### M-12 `[安全风险]` `BgaSourceResolver` FFmpeg 命令行转义不完整、缺 `file:` 前缀及 `PATH` 劫持风险
- **文件路径与行号**：`DJMaxEditor/Video/BgaSourceResolver.cs:227-239, 293-300, 355-396`
- **问题描述**：`Quote` 未按 Windows `CommandLineToArgvW` 规范倍增反斜杠且未过滤 `\r`/`\n`/`\0`；`-i` 未加 `file:` 前缀，含冒号路径（如 NTFS ADS）会被 FFmpeg 误当协议；`ExplicitFfmpegPath` 未限定 `.exe` 扩展名（指向 `.bat`/`.cmd` 时 Windows 会隐式拉起 `cmd.exe` 导致元字符注入）；`ProbeFfmpeg` 优先搜索含相对目录 `.` 的 `PATH` 而不是程序自身目录。
- **修复建议**：实现完整的 `CommandLineToArgvW` 转义并拒绝控制字符；对输入路径先 `GetFullPath` 再加 `file:` 前缀；强制要求 `ffmpeg` 后缀为 `.exe`，优先查程序目录并跳过非绝对 `PATH` 项。

### M-13 `[安全风险 / 系统行为]` `FileAssociations` 每次启动未经确认静默劫持 `.xml` 与 `.bytes` 默认关联
- **文件路径与行号**：`DJMaxEditor/FileAssociations.cs:20-49, 91-120`（调用处：`Program.cs:68`）
- **问题描述**：每次启动自动覆盖 `HKCU\Software\Classes\.xml` 和 `.bytes` 的默认 ProgID，会劫持用户系统上通用 XML 文件的默认打开方式；且未检查 `exe` 为空或 `CreateSubKey` 返回 `null`。
- **修复建议**：取消启动时对通用扩展名 `.xml`/`.bytes` 的默认关联覆写（仅保留 `Applications\<exe>\SupportedTypes` 供右键“打开方式”发现，或改为显式设置项），并对注册表句柄判空。

### M-14 `[安全风险 / 死依赖]` `PTFile` 与 `UnpackMe.SDK.Standard` 含硬编码明文凭据与未转义 URL 拼接
- **文件路径与行号**：
  - `DJMaxEditor/Files/pt/PTFile.cs:56-98`
  - `DJMaxEditor/libs/UnpackMe.SDK.Standard/UnpackMeClient.cs:40-67`、`RequestHandler.cs:22-34, 110-114`
- **问题描述**：源码中硬编码 `djmaxeditor`/`djmaxeditor` 凭据并指向明文 `http://api.unpackme.shadosoft-tm.com/`，`commandId`/`taskId` 未经 `Uri.EscapeDataString` 直接拼进路径（虽当前 `OnlineEnabled = false` 未启用，但仍编译随包分发）。
- **修复建议**：移除已废弃的在线加解密逻辑及 `UnpackMe.SDK.Standard` 工程引用。

### M-15 `[Bug]` `AudioPlayerFmodEx` 初始化错误处理、上下文标记与试听通道管理隐患
- **文件路径与行号**：`DJMaxEditor/AudioPlayer/AudioPlayerFmodEx.cs:18-24, 79-82, 251-313, 401-457`
- **问题描述**：
  1. `Factory.System_Create` 返回值未检查（失败时下一行抛 NRE）；L438 对位标志枚举 `m_caps` 误用 `==` 而非位与 `&`，且 L444 无条件覆盖 L440 的 `setDSPBufferSize(1024, 10)`；构造函数失败直接调 `Environment.Exit(-1)` 强杀进程。
  2. `MarkSoundContextLoaded(string key)` 忽略入参 `key` 改写当前表。
  3. `PlaySound` 忽略 `setPosition` 返回值（超长偏移会从 0ms 误播）；连续 `audition: true` 播放会覆盖 `_channels[channelIndex]` 导致旧试听声道孤立且 `StopAllSounds()` 停不掉；每次发声还多做一次已注释掉内容的 `channel.isPlaying` P/Invoke。
- **修复建议**：检查 `System_Create` 并按位检测 `CAPS.HARDWARE_EMULATED`；初始化失败回退 `NOSOUND` 或抛异常；`MarkSoundContextLoaded` 按参数 `key` 查找；校验 `setPosition` 返回值、试听前先停旧试听通道并删除无效 `isPlaying` 调用。

### M-16 `[Bug / 泄漏]` BGA 解码器倒向 Seek 错误、释放后重开泄漏、`bgaOffset` 溢出与编辑不同步
- **文件路径与行号**：
  - `DJMaxEditor/Video/MediaFoundationBgaSource.cs:147-169, 434-478`
  - `DJMaxEditor/Video/BgaPlayer.cs:76-94, 145-158`、`BgaPreviewControl.cs:34-47, 91-94, 192-196`
  - `DJMaxEditor/Video/BgaPreviewForm.cs:131-155, 377-397`
- **问题描述**：
  1. `MediaFoundationBgaSource.SeekTo` 退回二分查找在倒向定位（`ticks < _heldTicks`）时令 `low = _heldTicks > high`，循环 0 次直接渲染错帧。
  2. `BgaPreviewControl.Source` 替换时未释放内部创建的旧 `MediaFoundationBgaSource`，`Dispose` 又无条件释放外部注入实例。
  3. `BgaPreviewForm.ResolveBgaOffset` 未校验极端 `bgaOffset` 超出 `TimeSpan.MaxValue.TotalSeconds`（抛 `OverflowException`）；`Bind` 后未监听 `EventAdded`/`EventRemoved`/`OnUndoRedo`，编辑 BPM 或 `VideoStart` 后 BGA 时钟过时。
- **修复建议**：倒向 Seek 时将 `low` 归零并支持回退 `TrySetPosition(0)`；跟踪 `_ownsSource` 精确管理生命周期；钳位 `bgaOffset` 并在 `BgaPreviewForm` 订阅谱面变更事件（释放时退订）。

### M-17 `[Bug / 空指针]` `MainForm` 与辅助面板多处未校验输入、空引用与已释放控件访问
- **文件路径与行号**：
  - `DJMaxEditor/MainForm.cs:1386, 2308, 2519, 2636, 2656, 2704-2715, 3171, 3220-3230`
  - `DJMaxEditor/Logs.cs:12-28`、`Panels/AudioListForm.cs:179`、`Panels/DebugOutput.cs:25-28`
- **问题描述**：
  - `currentProgress_Click` 直接 `int.Parse(t.SetTick)` 无校验且未 `using` 释放 `PlayTickDialog`（`AboutForm` 同理）；
  - `MainForm_FormClosing` 往程序目录写 `layout.config` 无 `try/catch`（只读安装目录退出抛 `UnauthorizedAccessException`）；
  - `LongIntervaleTimer_Tick`（L2308）、`SetActiveDocument`（L1386）、`PlayerTimer_Tick`（L3171）在访问 `m_fmod`/`m_preview` 前未检查 `IsDisposed`；
  - `MainForm_DragDrop` 未判空 `files`、`toolStripDropDownButton1_DropDownItemClicked` 未判空转换结果、`AudioListForm` 漏用 `?.Invoke`、`DebugOutput` 空选区调 `Clipboard.SetText` 抛 `ArgumentNullException`（且右键菜单未绑定）；
  - `Logs.Write` 无参数时仍调 `String.Format`，文件名含 `{` 或 `}` 时抛 `FormatException` 丢日志。
- **修复建议**：逐项补齐 `TryParse`/`using`/`try-catch`/`IsDisposed`/空值校验，并在 `Logs.Write` 中仅当 `args.Length > 0` 时格式化。

### M-18 `[Bug / 交互]` `EditorControl`、`EventSelectMode`、`EventsRenderer`、`TechnikaHdAssets` 交互与渲染缺陷
- **文件路径与行号**：
  - `DJMaxEditor/Controls/Editor/EditorControl.cs:287-293, 322-323, 419-443, 473, 629, 942, 969-994, 1087, 1423, 1540`、`TracksRenderer.cs:75-91`
  - `DJMaxEditor/Controls/Editor/EventSelect/EventSelectMode.cs:106-122, 286-305`
  - `DJMaxEditor/Controls/Editor/Renderers/EventsRenderer.cs:76-88, 166`、`TechnikaHdAssets.cs:23-30`
- **问题描述**：
  - 轨道改名按 Enter 先触发 `LostFocus` 再执行当前行，向 `UndoManager` 连塞两条重复 `RenameTrackAction`；`IsFollowing` 在 `_playerData == null` 判空前访问 `_playerData.CurrentTick`；`NoteValue <= 0` / `SetZoom <= 0` 触发除零；多处未判空 `_selectMode`；`MouseWheel` 同时挂父子控件且未置 `Handled = true` 导致滚轮触发两次。
  - `EventSelectMode.MouseDrag` 垂直跨轨被限死为 `±1` 且 `OnChangeEventPosition` 未判空；`InvertSelection` 使用 `List.Contains` 呈 O(N·M) 复杂度。
  - `EventsRenderer` 对 `as EventRenderer` 未判空且 `RenderEventData` 丢弃了 `trackY` 参数；`TechnikaHdAssets.Load` 在 `using (Stream)` 中直接返回流支撑的 `new Bitmap(stream)`，流关闭后 GDI+ 延迟解码易报错。
- **修复建议**：加 `_renamingTrack` 防重入标志；补齐空值与正数钳位、设置 `Handled = true`；改用 `yDelta / BlockSize.Y` 与 `HashSet`；修正 `EventsRenderer` 判空及 `trackY` 透传；`TechnikaHdAssets.Load` 克隆独立 `Bitmap` 后再关闭流。

### M-19 `[性能 / 泄漏]` `GraphicsWrapper`、`NoteSelectForm` 与 TimelineV2 渲染器存在 GDI+ 泄漏及热路径分配
- **文件路径与行号**：
  - `DJMaxEditor/Controls/Editor/GraphicsWrapper.cs:105-113, 139-212, 358-420`
  - `DJMaxEditor/Panels/NoteSelectForm.cs:29-48, 81-93, 123-126, 178-235`
  - `DJMaxEditor/Controls/TimelineV2/Renderers/ItemRenderer.cs:12-26, 130-223`、`GridRenderer.cs:16-45`、`RulerRenderer.cs:24-43`、`PlayheadRenderer.cs:10-20`、`TimelineItem.cs:26-33`
  - `DJMaxEditor/Controls/Editor/Renderers/Events/Technika/TechnikaEventRenderer.cs:289-424`
- **问题描述**：
  - `GraphicsWrapper` 在 `m_deviceSpace` 分支丢弃 `imageAttrs`、缓存拉伸长条时无最大宽度限制（2x 缩放超长条可致巨额位图分配/OOM）、`ScaledFontKey` 遗漏 `font.Unit`。
  - `NoteSelectForm` 每次缩放泄漏 `Graphics` 和全部 `NotePreview` `Bitmap`、`SelectEvent` 无越界检查、数据绑定 `DataGridView` 拖放调 `Rows.RemoveAt` 必抛 `InvalidOperationException`。
  - TimelineV2 的 `ItemRenderer` 未实现 `IDisposable`（且 `_labelImages` 无界），`GridRenderer`/`RulerRenderer`/`PlayheadRenderer` 每帧循环新建画笔/画刷、`TimelineItem.IsUnknown` 每帧调反射 `Enum.IsDefined`；`TechnikaThemeRenderer.RenderSeriesLinks` 每帧全谱无裁剪扫描并重新分配排序列表。
- **修复建议**：为 `GraphicsWrapper` 补齐 `imageAttrs` 绘制与缓存尺寸上限；修复 `NoteSelectForm` 释放与索引边界、移除或改写数据源重排；给 `ItemRenderer` 加 `Dispose` 与容量上限，把循环内画笔/画刷提到字段缓存，用 `switch` 替代 `Enum.IsDefined`，按视口/拓扑缓存连线。

### M-20 `[Bug / 性能]` Gameplay Preview 逻辑误报、跨扫描裁剪错误、UI 线程扫盘阻塞与热路径分配
- **文件路径与行号**：
  - `DJMaxEditor/Preview/GameplayPreviewProjector.cs:325-340, 365-370, 428-445, 781-843`
  - `DJMaxEditor/Preview/TechnikaSpriteStyles.cs:321-370`
  - `DJMaxEditor/Preview/TechnikaPlayfieldRenderer.cs:117-120, 1180-1195, 1250-1300, 1580-1629`
  - `DJMaxEditor/Preview/GameplayPreviewForm.cs:283-293`
- **问题描述**：
  - `ApplyRepeatFixups` 结束检查写 `if (openByLane[lane])` 而漏判 `!endSeenByLane[lane]`，正常闭合的末尾连打也会误报 `"Unclosed repeat series"`；`IsInRenderableWindow` 未计入 `ResolveThroughPulse` 与 `CoolBomb` 爆裂尾时，导致跨扫描 `RepeatHead` 和边界点击特效被提前裁掉。
  - `ProbeInstalledTechnika3` 在 UI 线程同步枚举所有逻辑盘符（离线网络盘/光驱会卡死 UI 数秒）；`DrawImage`/`DrawGlow` 每次绘制新建 `ImageAttributes` + `ColorMatrix`；`SetSpriteStyle` 先扫盘再判断是否相同；`DrawChainLink` 遇同拍 `ChainNode` 排在 `ChainHead` 前时漏算旋转角；`GameplayPreviewForm.Bind` 触发多次重复投影与 BGA Seek。
- **修复建议**：修复 L839 条件与 `tailFloatScan` 计算；仅扫描 `DriveType.Fixed` 并移至后台线程；复用 `ImageAttributes`/`ColorMatrix` 与排序列表；`DrawChainLink` 统一用 `members[0]` 作为链头；合并 `Bind` 内的投影刷新。

### M-21 `[Bug / 性能 / 泄漏]` 命令快捷键、视图适配、格式探测与 `.tech` 读写性能缺陷
- **文件路径与行号**：
  - `DJMaxEditor/Editor/Commands/StudioCommandRegistry.cs:133-153`
  - `DJMaxEditor/Editor/LegacyEditorSurfaceAdapter.cs:50-81`、`Controls/TimelineV2/TimelineV2Control.cs:166-181, 219-225`
  - `DJMaxEditor/Files/FormatDetection/ChartFormatDetector.cs:50-75, 84-115`
  - `DJMaxEditor.Core/Editing/ChartSelectionService.cs:34-46`
  - `DJMaxEditor/Files/tech/TechmaniaChartWriter.cs:377-431, 558-599`、`TechOpenFile.cs:65-100`
  - `DJMaxEditor/Files/pt/PTSaveFile.cs:252`、`Files/bytes/TQOpenFile.cs:26`
- **问题描述**：
  - `TryExecuteShortcut` 未拒绝 `Keys.None`；`LegacyEditorSurfaceAdapter.Bind` 比较 `Model` 而非 `EditorDocumentContext` 引用；`RevealPosition` 在分屏/TimelineV2 下忽略轨号；`TimelineV2Control.RenderSnapshot` 异常路径泄漏 `Bitmap`。
  - `ChartFormatDetector` 先分配 1 MB 文本字符串再检查 4 字节 `PTFF`/`00 00 00 00` 魔数；`ChartSelectionService.Replace` 用 `List.Contains` 呈 O(N²)；`TechmaniaChartWriter` 存在 O(markers × notes) 扫描与每个 Drag 三次 JSON 编解码；`TechOpenFile` 未按路径缓存 Ogg 时长；`PTSaveFile`/`TQOpenFile` 字段长期持有未释放 `Form`。
- **修复建议**：`TryExecuteShortcut` 拦截 `Keys.None`；按 `EditorDocumentContext` 引用比较并补全 `RevealPosition`；优先检查 4 字节二进制魔数；使用 `HashSet` 与路径缓存；按需创建并释放设置对话框。

### M-22 `[Bug / 风险]` `fmod_load_test` 辅助脚本与未删除旧面板存在数据损坏与跨线程崩溃风险
- **文件路径与行号**：
  - `fmod_load_test/pt_decrypt.py:42-43, 112, 157-160, 169, 181`
  - `fmod_load_test/scan_and_repair.py:27-59, 98-108`、`fmod_load_test/repair_ogg.py:8-23`、`fmod_load_test/Program.cs:10-11, 32-34, 68-70`
  - `DJMaxEditor/Panels/PerformancesForm.cs:26-48`（仍在 `DJMaxEditor.csproj:458` 编译）
- **问题描述**：
  - `pt_decrypt.py` 解析 v0 乐器名时偏移多加 1 字节（`off+3`/`0x43` 实应为 `off+2`/`0x42`），损坏第一条之后全部乐器名，且 `< 28` 字节输入抛 `IndexError`。
  - `scan_and_repair.py` 用系统默认编码写文件列表而 `FmodLoadTest.exe` 按 UTF-8 读取（破坏中文/日文名）；二次校验用 `line.split()[0]` 截断含空格文件名并误匹配 `"1 FAILURES"`；`repair_ogg.py`/`scan_and_repair.py` 跨盘 `shutil.move` 非原子覆盖原 `.ogg` 且无 `ffmpeg` 超时与路径前缀防护；`fmod_load_test/Program.cs` 不校验参数数量且播放中即释放 `sound`。
  - `PerformancesForm` 构造参数写错、在 `ThreadPool` 起死循环从后台线程直接改 UI 绑定属性（跨线程异常 + 永久泄漏计数器和线程）。
- **修复建议**：修正 `pt_decrypt.py` 偏移并校验最小长度；统一 UTF-8、复用 `FAIL_RE`、在同目录生成临时文件并用 `os.replace` 原子替换且为 `ffmpeg` 加超时与 `file:` 前缀；删除无用的 `PerformancesForm`。

---

## 低危问题（Low）

### L-01 `[Bug]` `BMESaveFile` 复用残留元数据覆盖后续导出；`TrailerChartReader` `.wav` 替换区分大小写
- **文件路径与行号**：`DJMaxEditor/Files/bms/BMESaveFile.cs:12-38`、`DJMaxEditor/Files/bytes/TrailerChartReader.cs:87-91`
- **问题描述**：`BMESaveFile` 实例被复用，调用一次 `SetSongDetails` 后 `_title`/`_artist`/`_genre` 永不清空，污染后续其他谱面的导出；`TrailerChartReader` 按不区分大小写检测 `.wav` 并计数，却仅替换 `".wav"` 与 `".WAV"`，漏掉混合大小写 `".Wav"`。
- **修复建议**：`BMESaveFile.Save` 应用后清空暂存字段；`TrailerChartReader` 按匹配下标做不区分大小写替换。

### L-02 `[可维护性 / 线程安全]` `UndoManager` 无 `Clear()` 与容量上限；`Singleton<T>` 非线程安全；只读校验口径不统一
- **文件路径与行号**：`DJMaxEditor.Core/Undo/UndoManager.cs:10-120`、`DJMaxEditor.Core/Infrastructure/Singleton.cs:8-22`、`DJMaxEditor.Core/Editing/ChartEditController.cs:76, 323, 351`
- **问题描述**：`UndoManager` 无上限、无 `Clear()`、无空参保护；`Singleton<T>` 未同步；`ChartEditController` 读取缓存的 `Capabilities.CanEdit` 而非实时调用 `DocumentMutationGuard.CanMutate`。
- **修复建议**：为 `UndoManager` 增加 `Clear()`、容量上限与空参校验；`Singleton<T>` 改用 `Lazy<T>`；统一经 `DocumentMutationGuard.CanMutate` 做写权限守卫。

### L-03 `[边界 / 互操作]` `DisplayRefreshRate` 的 Win32 `DEVMODE` 结构体缺少末尾 8 个字段
- **文件路径与行号**：`DJMaxEditor/Controls/Editor/DisplayRefreshRate.cs:19-48`
- **问题描述**：结构体大小仅 188 字节（标准 Win2000+ `DEVMODEW` 为 220 字节），虽已设置 `dmSize`，仍存在部分显卡驱动兼容性隐患。
- **修复建议**：补全末尾 8 个 `int` 字段（`dmICMMethod` 至 `dmPanningHeight`）。

### L-04 `[资源泄漏 / 轻量级 Bug]` 零散 GDI+ 句柄泄漏与窗体小瑕疵
- **文件路径与行号**：
  - `DJMaxEditor/Video/BgaPreviewForm.cs:55, 64, 74, 87, 399-407`（新建 4 个 `Font` 未缓存复用与释放）
  - `DJMaxEditor/ProgressBar.cs:19-25, 44, 49`（每个实例泄漏 `SolidBrush` 且含无用字段 `m__rect`）
  - `DJMaxEditor/DJMRessources.cs:8`（未使用的静态 `GNote_Basic` 泄漏未释放 `Bitmap` 与原生 `HBITMAP`）
  - `DJMaxEditor/FindSoundNotesForm.cs:159, 180-184, 208-219`（每次激活窗口重复执行两次 `RefreshMatches()` 并重置匹配游标）
  - `DJMaxEditor/Panels/FModForm.cs:19-27`（`DebugInfo.Key` setter 误通知 `"Value"`）
  - `DJMaxEditor/Panels/ToolWindow.cs:12-16`（`FormClosing` 不区分 `CloseReason` 一律取消关闭）
- **修复建议**：补齐 `Dispose` 与静态共享资源、删除 `GNote_Basic`、去重 `FindSoundNotesForm` 激活刷新、修正属性通知名并仅拦截 `CloseReason.UserClosing`。

### L-05 `[可维护性 / 边界]` `DiagnosticLog` 无轮转与回退路径；`AboutForm` `GetEntryAssembly()` 可空且 `Process.Start` 未保护
- **文件路径与行号**：`DJMaxEditor/Diagnostics/DiagnosticLog.cs:18-48`、`DJMaxEditor/AboutForm.cs:21, 29-30, 50`
- **问题描述**：`DiagnosticLog` 写往程序目录（只读目录静默失效、可写目录无限增长）且 `LogPath` 懒初始化未加锁；`AboutForm` 在非托管/测试宿主下 `GetEntryAssembly()` 可返回 `null`，`Process.Start(url)` 无 `try/catch` 且未释放进程对象。
- **修复建议**：日志回退至 `%LocalAppData%\DJMaxEditor\` 并按大小轮转；`AboutForm` 回退 `GetExecutingAssembly()` 并用 `try/catch` + `using` 包裹 `Process.Start`。

### L-06 `[边界 / 一致性]` `PropertyLayer` 乘法无溢出保护且多选/单选属性不一致
- **文件路径与行号**：`DJMaxEditor/PropertyLayer/PropertiesLayerBase.cs:27-41`、`DJMaxEditor/PropertyLayer/MultiNotePropertiesLayer.cs:93-101`
- **问题描述**：`PropertiesLayerBase` 中 `value * EventData.VirtualTickSize` 未做负数或乘法溢出校验；多选音符暴露了 `Volume` 属性而单选 `NoteEventPropertiesLayer` 仅暴露 `Vel`。
- **修复建议**：对 `Tick` 输入做合法范围钳位，统一单选与多选属性面板字段。

### L-07 `[一致性]` BGA 自动发现扩展名清单不一致；切换 TimelineV2 不同步其余已开标签页
- **文件路径与行号**：`DJMaxEditor/Video/BgaSourceResolver.cs:17-27`、`DJMaxEditor/MainForm.cs:865-871`
- **问题描述**：`AlwaysTranscode` 包含 `.bik2`/`.bk2`/`.smk` 但 `DiscoveryExtensions` 遗漏，导致这三类文件无法自动发现；`SetTimelineSurface` 改写全局 `FeatureFlags.UseTimelineV2` 但仅切换当前活跃标签页。
- **修复建议**：补全 `DiscoveryExtensions`；`SetTimelineSurface` 遍历所有已打开的 `EditorForm` 统一切换。

### L-08 `[可维护性]` 巨型类与大段跨类重复代码
- **文件路径与行号**：
  - `DJMaxEditor/MainForm.cs`（3,495 行，耦合窗口布局、文档管理、文件 IO、音频/播放调度、IPC 与 Win32 互操作）
  - `DJMaxEditor/Video/BgaPreviewControl.cs:16-326` vs `DJMaxEditor/Video/BgaPlayer.cs:15-266`（~200 行解码与帧位图管理逻辑逐行重复）
  - `DJMaxEditor/Video/BgaPreviewForm.cs:280-397` vs `DJMaxEditor/Preview/GameplayPreviewControl.cs:283-493`（BGA 发现/转码/偏移逻辑重复）
  - `DJMaxEditor/Controls/Editor/Renderers/Events/Cyclon/CyclonEventRenderer.cs:79-212` vs `Trilogy/TrilogyEventRenderer.cs:76-197`（~125 行音符绘制逻辑重复）
- **修复建议**：`BgaPreviewControl` 直接组合 `BgaPlayer` 并抽取共享的 BGA 发现/偏移辅助类；为 `Cyclon`/`Trilogy` 渲染器提取公共基类；按职责逐步拆分 `MainForm`。

### L-09 `[工程规范 / 清理]` 死代码、已提交临时私钥与构建测试配置遗留
- **文件路径与行号**：
  - **无引用/未实现死代码**：`DJMaxEditor/libs/FormUpload.cs`（含 MIME 头注入隐患）、`DJMaxEditor/libs/Serializer.cs`、`DJMaxEditor/libs/GDI.cs`（漏 `DeleteDC`/`DeleteObject`）、`DJMaxEditor/libs/WinApi.cs`、`DJMaxEditor/Panels/PerformancesForm.cs`、`DJMaxEditor/Panels/EventsListForm.cs`、`DJMaxEditor/PlayerEventsListProxy.cs`、`DJMaxEditor/Video/NullBgaSource.cs`、`DJMaxEditor/Controls/Editor/RenderTimer.cs`、`FrameRateLimiter.cs`、`RenderPacer.cs`、`DJMaxEditor/Preview/TechnikaPlayfieldRenderer.cs:451-466`、`DJMaxEditor.Core/Undo/Action/AddInstrumentEventAction.cs`、`RemoveInstrumentEventAction.cs`、`DJMaxEditor.Core/Domain/PlayerDataEvents.cs`、`DJMaxEditor/Files/bms/SaveSettingsDialog.cs`、`DJMaxEditor/Files/pt/PTOpenFile.cs:444-456`（无用后处理循环）。
  - **仓库与构建规范**：`DJMaxEditor/DJMaxEditor.csproj:18, 62, 638, 655, 758` 含硬编码开发者 `<PublishUrl>C:\Users\HSReina\...`、仓库提交了临时签名密钥 `DJMaxEditor_TemporaryKey.pfx`、预编译二进制 `fmod_load_test/FmodLoadTest.exe`、重复旧方案 `DJMaxEditor/DJMaxEditor.sln`；`fmod*.dll` 设为 `Always` 拷贝（建议改为 `PreserveNewest`）；`DJMaxEditor.Core.Tests.csproj` 仍停留在 `net461`；`BmsAudioPlaybackTests.FindReleaseFmodDirectory` 仅认 Release 目录；`EditorRenderPerfTests.RenderSweep` 漏测 `RenderTrackEvents`、`EditorHostedPerfTests` 缺少 `volatile` 与对象释放。
- **修复建议**：清理死代码与不该入库的临时私钥/旧 `.sln`/预编译 `.exe`；将 `DJMaxEditor.Core.Tests` 统一到 `net48` 并修正上述测试基准脚本。

---

## 优先整改建议顺序

1. **P0（安全与阻断崩溃，建议立即处理）**：`H-01`（路径穿越/UNC）、`H-02`（命名管道 ACL/超时）、`H-03`（XXE/XML 死循环）、`H-04`（MediaFoundation 缓冲边界）、`H-06`（SaveFileDialog）、`H-07`（`m_loadingForm` Dispose）、`H-08`（`Ctrl+F` 崩溃）、`H-21`（`app.config` 重定向 + 修复测试工程编译）。
2. **P1（核心功能与数据正确性）**：`H-09`（重命名吞撤销链）、`H-10`（`PTSaveFile`/`ByteArrayStream`）、`H-11`（`.tech` 初始 BPM 丢失）、`H-12`（`Player` 播尾重触与除零）、`H-13`（`TracksList`/`TrackData`）、`H-14`（`MoveEventAction`）、`H-15`（FFmpeg 死锁与竞态）、`H-16`（BGA 异步释放后复活）、`H-17`（播放头残影/精灵碰撞/下拉框）。
3. **P2（性能与长期运行稳定性）**：`H-18`（`TracksList` O(N² log N) 重排）、`H-19`（标签页/FMOD/GDI+ 泄漏）、`H-20`（清理 `UnpackMe.SDK.Standard`）及各中低危项。
