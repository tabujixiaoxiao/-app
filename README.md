# PhotoTime

本地图片时间批量管理应用，使用 C# / .NET MAUI。当前完成阶段 1：分层工程、MVVM、三个基础页面与 Android 构建配置。图片扫描、时间修改、SQLite 持久化及撤销尚未实现。

## 项目结构

- src/PhotoTime.Core：不依赖 UI 或平台的领域模型和日期规则。
- src/PhotoTime.Application：用例与平台接口；依赖 Core。
- src/PhotoTime.Infrastructure：后续 SQLite、备份及日志实现；依赖 Application。
- src/PhotoTime.App：MAUI 界面、ViewModel、依赖注入和平台适配。

依赖方向：App → Application / Infrastructure → Core。平台接口定义在 Application，原生实现放在 App/Platforms。当前采用轻量 INotifyPropertyChanged 基类，后续随命令需求引入 MVVM Toolkit。

## 当前范围

- Android 10+（API 29），首页 / 操作记录 / 设置三个标签页。
- 各页面通过构造函数注入 ViewModel，XAML 使用编译绑定。
- 原生 iOS 模板保留，但尚未启用 iOS 目标、构建或验证。
- 没有图片访问和修改操作，也没有虚构历史记录。
- 未实现的模块仅保留程序集边界，不提供假实现。
- Android 禁止系统自动备份；后续原图备份采用独立本地机制。
- 应用 ID com.phototime.app 为开发标识，发布前确认所有权与唯一性。

## 环境与构建

首阶段使用本机现有 .NET SDK 9.0.102、MAUI 9.0.14、Android API 35 / Build Tools 35.0.0、JDK 17。
global.json 锁定 SDK 系列；应用依赖使用 packages.lock.json。
这是本机编译基线，不表示已验证为当前发布所需工具链。正式发布前需升级受支持工具链并复测。

在项目根目录执行：

    ./scripts/build-android.ps1 -AndroidSdkDirectory 'D:\Android\android-sdk' -JavaSdkDirectory 'E:\java'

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
