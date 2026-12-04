# PhotoTime

本地图片时间批量管理应用，使用 C# / .NET MAUI。当前 Android 测试版支持选择本地文件夹、递归扫描 JPG/JPEG、按文件名预览日期、筛选修改时间差异大于一天的图片，以及带备份、写后验证和撤销的批量修正。iOS 适配尚未完成。

## 0.1.5 备份空间统计优化

- 普通批量修改、单独备份和完整压力测试复用批内备份占用统计；下一批重新扫描，异常或取消的复制会使统计失效。
- 每张仍检查实际可用空间，完整字节备份、SHA-256 回读、冲突检查、串行写回及撤销保留。
- 性能报告新增备份配额检查、目录统计、复制、备份回读和源文件复核的细分计时；旧阶段编号与数据库结构兼容。
- 三阶段对照入口分别测扫描清单、原始时间读取及筛选、图片修改；只接受已授权的合成测试目录，每轮修改后均撤销恢复。它不测滚动缩略图或界面渲染。
- `scripts/performance/run_workflow_comparison.py` 采集原始报告，`compare_workflows.py` 校验同设备/测试集/数量及三轮成功后生成 Markdown、JSON 和 CSV 对照表。
- 构建脚本的 `-DisableBackupBatching -AppVersion 0.1.4 -VersionCode 5` 仅用于保留旧算法的对照测量包；默认构建启用优化。

实测结果见 [0.1.4 与 0.1.5 三阶段对比](docs/performance-optimization-comparison.md)。原始受干扰轮次保留在报告包中，补测与样本纳入规则单独记录。

## 项目结构

- src/PhotoTime.Core：不依赖 UI 或平台的领域模型和日期规则。
- src/PhotoTime.Application：用例与平台接口；依赖 Core。
- src/PhotoTime.Infrastructure：SQLite、备份及日志实现；依赖 Application。
- src/PhotoTime.App：MAUI 界面、ViewModel、依赖注入和平台适配。

依赖方向：App → Application / Infrastructure → Core。平台接口定义在 Application，原生实现放在 App/Platforms。当前采用轻量 INotifyPropertyChanged 基类，后续随命令需求引入 MVVM Toolkit。

## 当前范围

- Android 10+（API 29），首页 / 操作记录 / 设置三个标签页。
- 各页面通过构造函数注入 ViewModel，XAML 使用编译绑定。
- 原生 iOS 模板保留，但尚未启用 iOS 目标、构建或验证。
- 图片访问通过用户授予的文件夹权限进行，实际字段结果写入历史。
- 当前仅支持本地存储中的 JPG/JPEG；自定义规则及中断恢复界面仍待完善。
- Android 禁止系统自动备份；后续原图备份采用独立本地机制。
- 应用 ID com.phototime.app 为开发标识，发布前确认所有权与唯一性。

## 环境与构建

当前使用 .NET SDK 10.0.404、MAUI 10.0.110、Android API 36 / Build Tools 36.0.0、JDK 21。开发工具链单独安装于 D:\PhotoTimeTools，不覆盖原有 Visual Studio 环境。
global.json 锁定 SDK 系列；应用依赖使用 packages.lock.json。
当前为开发签名测试版，商店发布仍需单独验证和正式签名。

在项目根目录执行：

    ./scripts/build-android.ps1 -AndroidSdkDirectory 'D:\Android\android-sdk' -JavaSdkDirectory 'D:\PhotoTimeTools\jdk21\jdk-21.0.13.1+2' -DotnetPath 'D:\PhotoTimeTools\dotnet10\dotnet.exe'

脚本生成包含程序集的 Debug APK，复制至 artifacts/android/PhotoTime-debug.apk。
它使用开发签名，不是商店发布包。构建需要联网恢复 NuGet 包，但应用图片处理设计为本地执行。
SDK 路径通过参数传入，不写入共享项目；未设置 JAVA_HOME 不妨碍脚本构建。
Visual Studio 可打开 PhotoTime.sln；需在 IDE 的 Android 设置中指向同一 SDK/JDK。本机 Android 资源工具在中文路径出现 APT2000，构建脚本通过临时空闲盘符映射规避，退出时解除映射，不移动源码。直接从中文路径在 IDE 构建仍可能遇到该限制，当前以脚本为验收入口。

## 验收边界

编译通过只能证明项目、依赖、XAML 和 Android 打包链路可用。
首次启动、标签导航、字体缩放、深浅主题仍须模拟器或真机验收。
文件权限、相册行为和性能后续必须真机验证。

## 后续阶段

2. 日期解析与边界测试。
3. 文件夹授权、递归扫描、缩略图和多选。
4. 修改预览与字段能力探测。
5. 单张备份、修改、验证和撤销；SQLite 历史。
6. 批量任务、取消和性能测试。
7. Android 异常恢复、规则配置和体验完善。
8. iOS 适配；之后扩展图片格式。

## 阶段 1 验证结果（2026-12-03）

- Android Debug 构建通过：0 警告，0 错误。
- apksigner 验证通过，APK Signature Scheme v3。
- aapt 读取包信息通过：com.phototime.app，0.1.0，minSdk 29，targetSdk 35。
- 架构：arm64-v8a / x86_64。
- 输出：artifacts/android/PhotoTime-debug.apk，111941749 字节（约 107 MiB）。Debug 包包含运行库和调试内容，非最终发布体积。
- SHA256：64187B88A5836DA6E7E5C05060071A613F8F08BA8A76C4843695C1AFACDCF2EC。
- Git 暂存差异格式检查通过。
- 尚未进行设备启动、导航交互或视觉验收；没有性能实测结果。

## 阶段 2：文件名日期识别

已实现 Core 中独立的 FilenameDateParser，以及首页文件名输入、识别命令与结果展示。
支持 yyyyMMdd、yyyyMMddHHmmss、yyyyMMdd_HHmmss（也支持空格/短横线连接），以及 yyyy-MM-dd、yyyy_MM_dd；分隔日期可附加 T/空格/下划线连接的 HH:mm:ss 或 HH-mm-ss。
通过实际日历解析验证日期、闰年与时间范围。日期精度和匹配原文、位置保留；日期值为 Unspecified，不隐式推断时区。只有日期时补午夜并在界面提示。
多个候选（包含重复日期或无效候选）一律返回歧义；没有候选、无效日期、输入过长分别返回明确状态。只检查路径最后的文件名，输入限制为 4096 字符，正则设置超时。
当前为内置规则，自定义规则编辑器、时区选择和手动消歧留待后续阶段。不会读取或修改图片。

测试命令：

    dotnet test tests/PhotoTime.Core.Tests/PhotoTime.Core.Tests.csproj

28 个自动化用例通过，覆盖常见格式、补午夜、闰年、非法日期时间、多个候选、路径隔离和输入长度。Android 界面仍需设备交互验证。

阶段 2 Android Debug 构建通过：0 警告、0 错误；APK 签名验证通过。最新输出覆盖 artifacts/android/PhotoTime-debug.apk（111954037 字节）；阶段 1 的哈希仅用于旧包。

## 阶段 3：Android 图片目录扫描（实现中）

新增独立 IPhotoSource 平台接口和 Android SAF 实现。图片标签页支持目录选择、递归 JPG/JPEG 扫描、按需缩略图、单选/全选有效日期、取消扫描、目录错误提示。
只展示提供方返回的文件修改时间和文件名目标时间，尚未读取 EXIF 或 MediaStore 原始时间；不会修改资源。
目录持久化授权由系统保存，目前未实现重启恢复上次目录。当前只允许系统本地存储提供方（设备存储和 SD 卡），其他提供方明确提示不支持，不自动触发云端下载。
测试仍需真机：取消选择、拒绝/撤销授权、含嵌套子目录、无日期/非法日期/多日期、损坏 JPEG、取消扫描、大目录与缩略图回收。
当前 adb 无设备且本机无模拟器，运行验证尚未完成。

后续优先级：

1. EXIF 原始时间读取、MediaStore 可靠关联、各字段能力预检，补齐完整修改预览。
2. SQLite 操作历史、用户配置和备份索引；备份字节完整性校验及空间预检。
3. 单张 JPEG 修改、逐字段回读验证、失败恢复和撤销；再做批量和性能优化。
4. 真机授权/取消/缩略图与大目录验证；iOS 适配需 Mac/iPhone 环境。

这份阶段记录不表示完整项目已完成，也不表示设备权限或处理速度已通过测试。

本次验证：33 个 Core 测试通过；最终 Android Debug 构建 0 警告、0 错误；apksigner 验证通过。已生成更新后的 artifacts/android/PhotoTime-debug.apk。当前四个标签页：首页、图片、操作记录、设置。第三阶段为实现完成、设备验收待做，完整修改能力尚未实现。

## 阶段 4：原始字段预览（实现中）

图片页可对所选资源读取原始时间和能力。AndroidX ExifInterface 读取 DateTimeOriginal、OffsetTimeOriginal、SubSecTimeOriginal，保留原始标签文本；JPEG 魔数不符时明确返回不可读取。文件修改时间重新查询，不沿用扫描缓存。
MediaStore.getMediaUri 只使用系统资源映射，不按同名文件推测。相册 datetaken 采用毫秒转换，读取失败和无记录分别展示。
写入能力模型独立于读取结果：Unsupported / NotAuthorized / RequiresVerification。提供方 SupportsWrite 标志加当前 URI 写授权仅说明可尝试，不能宣称已成功。当前 SAF 路径未实现文件创建/修改时间设置，明确显示不支持。所有操作仍为只读，没有以 rw 模式探测或执行写入。
任务支持取消与单张失败继续；37 个测试覆盖日期、格式过滤、预览状态保留、单张失败继续、取消停止调度。原生 EXIF 读取、相册关联、权限和界面需设备验证。
官方参考：
- https://developer.android.com/reference/android/provider/MediaStore
- https://developer.android.com/reference/androidx/exifinterface/media/ExifInterface
- https://developer.android.com/reference/android/provider/DocumentsContract.Document

本次最终验证：37 个自动化测试通过；Android Debug 构建 0 警告、0 错误；APK 签名验证通过。输出已更新（112015477 字节）。原始时间预览尚未进行设备交互测试。下一步：SQLite 历史、原始备份和恢复基础设施，然后接入单张写入及回读验证。

## SQLite / 备份与真实样本验证（2026-12-03）

- 增加 SQLite schema v1：Operations、OperationEvents、Settings；操作状态与日志在同一事务提交，禁止降级打开更新版本数据库。
- 原图备份使用私有目录与随机标识，不用源文件名构造备份路径。支持总配额、可用空间保留、复制 SHA256、落盘回读校验和源文件再读取比对。
- 已接入图片页备份按钮、历史记录与备份校验按钮、SQLite 配额设置。备份完成不表示已修改原图。
- 51 个自动化用例通过，包括 SQLite 重开、配额/空间不足、备份损坏、源图片同长度变化、JPEG 大小端原位修改。
- Windows 样本测试在副本上进行，原始 images 不写入、不纳入 Git。最新样本快照见 artifacts/sample-check-04/report.json，7 张 JPG；视频与未下载完成文件跳过。Windows 文件创建/修改时间设置成功；字节恢复校验与独立 Pillow 像素校验通过。
- 已安装 Android 15 API35 x86_64 模拟器（PhotoTime_API35，AVD 在 D:/Android/avd），通过真实系统选择器授权、扫描 5 张、读取 EXIF/MediaStore 拍摄时间、备份 5 张和显示历史记录。过程 XML/截图见 artifacts/android-runtime。
- 首次 AndroidX SaveAttributes 实验保留像素/GPS，但丢失样本的厂商私有标签 0xA40B，且重排其他 EXIF 字段；记录保留于 artifacts/native-androidx-rewrite-check。这不是全部元数据保留成功。
- 因上述实测，现有时间标签采用 Core/JpegExifTimePatcher 的 C# 原位补丁并由 AndroidX 原生回读确认。只改已有 DateTimeOriginal、相关亚秒/已有时区标签，不重排 TIFF，也不补造缺失时区。没有既存标签或结构不支持时明确失败，不静默退回有损元数据重写。
- AndroidSampleValidator 是 DEBUG 专用集成入口，只操作 app 私有 sample-validation 副本，不是 SAF/MediaStore 原图修改按钮。验证源在 adb run-as 下复制；通过 --ez phototime_selftest true 启动。
- SAF 原图写回、相册更新、原图撤销 UI、崩溃恢复及 iOS 尚未完成，目标保持进行中。

复现实验：

    dotnet run --project tools/PhotoTime.SampleCheck -- images artifacts/new-sample-check
    python scripts/verify-android-samples.py D:/Android/android-sdk/platform-tools/adb.exe

SampleCheck 输出目录必须为新目录；它是 Windows 样本验证工具，不是 Android EXIF 库的替代。Pillow 仅用于独立测试，不是 App 的运行依赖。

最终样本复测结果：7/7 JPG 的 Android 私有修改副本与独立桌面补丁逐字节一致；像素、GPS、非目标主 IFD / EXIF / Interop 值均一致；只改变目标拍摄时间及相关亚秒。Android SQLite 写入重读、备份回读、恢复字节校验和私有文件 mtime 均通过。原生接口负责回读，不再执行会丢失样本私有标签的整段 EXIF 重写。
最新证据：artifacts/native-android-check/result.json、independent-check.json、metadata-detail.json；旧原生重写实验保留于 native-androidx-rewrite-check。
本次最终 Android Debug 构建 0 警告 / 0 错误，APK 签名验证通过，已安装并在 Android 15 模拟器运行，logcat 未见 AndroidRuntime 崩溃。
输入 images 中的源文件未修改；Windows 修改副本、备份与恢复副本在 sample-check-04，Android 修改副本在 native-android-check。后续新增样本未自动纳入此次 7 张固定快照。

## 0.1.1：缺失 EXIF / 拍摄时间标签修复

支持完全没有 EXIF、缺少 ExifIFD 子目录、存在 EXIF 但缺少 DateTimeOriginal。通过追加 TIFF 目录和时间数据保留原有数据偏移、厂商不透明数据和 JPEG 图像流；不通过重编码像素或丢弃私有标签腾出空间。新增 Original、OffsetTimeOriginal 和相关亚秒标签；APP1 超出 65535 字节时明确拒绝。
新增标签后重新读取文件大小，避免再次修改使用扫描旧大小导致备份校验失败。当前 68 个测试通过，含大小端、未知标签保留、无 EXIF 的 JFIF/XMP/ICC 段保持、APP1 上限和无需重新扫描再次修改。
Android 15 模拟器通过正式 SAF 修改界面验证三类缺失元数据图片：EXIF、文件修改时间和相册索引全部回读一致，文件创建时间仍明确不支持。独立 Pillow 校验像素、非 EXIF 字节和已有元数据保持一致。证据见 artifacts/exif-missing-test/validation-report.json。
最终 Debug APK 构建 0 警告、0 错误，签名校验通过，versionName=0.1.1 / versionCode=2。项目根目录 PhotoTime-安卓测试版.apk 已更新，与 artifacts/android/PhotoTime-debug.apk 的 SHA256 一致：73D3955CD297BE0DC85D2D34DBB91C87816766910D8E562AAD0D684E976E690E。

## 0.1.2：批量稳定性、一天差异筛选与读取优化

读取并筛选按设备当前时区解释文件名目标时间，仅保留与文件修改时间绝对差严格大于 24 小时的图片；正好 24 小时隐藏。无法解析日期、无法读取修改时间及夏令时歧义计入无法比较，不当作正确。
先读文件属性，只对待修正图片读取 EXIF / 相册详情，最多两个只读任务并发。批量修改仍逐张进行，保留备份、源文件指纹检查、写回验证和撤销，不通过去掉安全步骤换速度。
JPEG 编辑只把文件头 / EXIF 放入内存，压缩图像数据流式复制。Android Cursor 和 ParcelFileDescriptor 显式 Close 后释放 Java peer；压缩后的缩略图立即回收 Bitmap 像素。批量任务在后台执行，工作期间卸下列表源，避免数百行原始时间逐项更新导致原生列表重排。全选状态批量通知，取消和异常边界保留。
增加本地诊断日志：记录启动、批次与每十张进度的托管内存、PSS、文件描述符数量；设置页可主动导出。没有手机本次崩溃日志，不能断言已确定手机闪退的唯一根因。
79 个自动化测试通过，包括严格一天边界、双向差异、300 项正确图片跳过昂贵读取、最大两个读取任务、单项异常隔离、流式输出等价和取消后不覆盖输入。

0.1.2 Android 15 模拟器验证结果：302 张扫描后隐藏时间正确和恰好差一天的 2 张，保留 300 张。连续修正 300/300，失败 0，PID 始终 12463，无应用重启；输出逐字节匹配独立补丁，文件修改时间和相册索引全部回读一致，创建时间不支持按字段记录。两张隐藏图片字节与修改时间保持测试预设值，未产生修改历史。
约 0.6 MB/张的重复样本批次用时 223.70 秒（模拟器数据，不代表真机固定速度）。每十张采样托管内存约 9.4～25 MiB，FD 136～142，没有随 300 张累计增长。证据：artifacts/batch300/validation.json、final.log、completed.png、final-history.db、output.tar。
最终构建 0 警告、0 错误，APK 签名通过，根目录 PhotoTime-安卓测试版.apk 已更新为 0.1.2，与构建产物一致。SHA256：4BC25631368B9EA9856E30546939047668CCDD931099C99F69FCC6557C984110。手机上若仍出现闪退，应从设置导出本地诊断，以确认设备上的具体原因；模拟器未复现同一手机崩溃堆栈。


## 0.1.4：性能基准与压力测试

新增独立 PerformanceMonitor、performance.db、开发者工具、报告对比和 JSON/CSV 系统分享。默认自动记录普通批处理，支持只读 1/2/4 任务上限及专用副本目录的多轮修改/撤销测试。现有图像处理规则、串行写入与校验不变。

统计口径、隐私边界、设备验收脚本和操作步骤见 [性能基准说明](docs/performance-baseline.md)。真机结果只以实际报告与验收记录为准，不将构建通过视为批量测试通过。
