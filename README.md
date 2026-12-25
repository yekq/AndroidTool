# Android Tool

下载 [Windows 便携版](release/AndroidTool-Windows.zip) 后完整解压，保留 scripts 目录。需要构建或修改程序时，请下载 [完整工程包](release/AndroidTool.zip)。两个包的 SHA-256 见[校验文件](release/SHA256SUMS.txt)。

在 Windows 下双击 [AndroidTool.exe](AndroidTool.exe)。把一个或多个 APK 拖到窗口、程序图标或 [scripts](scripts) 下的脚本上。窗口内也可以按 **Ctrl+O** 选择文件、按 **Ctrl+V** 粘贴文件或路径。

![Android Tool 窗口预览](preview.png)

## 日常操作

- 直接打开程序或把 APK 拖到程序图标，默认显示应用概览。把新文件拖入已打开的窗口，会沿用当前工具。一次选择多个 APK 时，用文件名右边的「文件 1 / N」切换，也可按 **Ctrl+Tab** 逐个查看。每次只处理当前文件。
- 点击左侧工具自动读取当前 APK。可复制全部结果、选择单个字段、导出 UTF-8 文本。在较长的文本结果中按 **Ctrl+F** 查找、**Enter** 跳到下一处、**Esc** 收起。**F5** 刷新当前页面，安装页只刷新设备。
- 在窗口内安装时，选择「安装到设备」，核对文件和设备后点击「安装 APK」。设备列表只允许选择在线且已授权的设备。旧版安装选项适用于带有 testOnly 标记的包。
- **直接拖到安装脚本会发起安装。** 当只有一个 APK 和一台已授权的在线设备时，新旧两个安装脚本都自动执行。多设备或多文件时请手动确认。没有在线设备时会显示包信息和验签结果，可以连接设备后刷新。
- 安装前会复查目标序列号。若发生降级或同名包冲突，程序会尝试对比版本和签名，过程中可能将目标设备已安装的基础 APK 拉到临时目录，比对完删除。工具不执行卸载，不变更 Windows 的 APK 文件关联。

## 拖放脚本

脚本与窗口使用同一份实现。请保持脚本位于程序同级的 `scripts` 子目录。也可直接执行 `AndroidTool.exe --verify ".\samples\sample.apk"`。文件路径含空格时请加双引号。

| 脚本 | 启动参数 | 功能 |
| --- | --- | --- |
| Adb Install.bat | --install | 覆盖安装，沿用原安装器的 -r 和 --bypass-low-target-sdk-block，设备明确不支持后一个选项时回退到 -r |
| Adb Install-old.bat | --install-old | 执行 adb install -r -t，允许安装测试包 |
| ApksignerVerify.bat | --verify | 验签、查看签名方案、证书指纹和工具原始输出 |
| KeytooPrintCert.bat | --cert | 用 keytool 查看 JAR 证书，未发现 v1 签名时改用 apksigner 验证 |
| ApkInfo.bat | --info | 应用名称、包名、版本、SDK、调试标记、启动入口、支持架构 |
| ApkPermissions.bat | --permissions | 查看申请的权限和声明 |
| ApkManifest.bat | --manifest | 查看 AndroidManifest.xml 的 aapt2 解析树 |
| ApkContents.bat | --contents | 查看 DEX、不同 ABI 的 SO、资源、assets 的占用和较大文件 |
| ApkHash.bat | --hash | 计算整个文件的 SHA-256、SHA-1 和 MD5，区别于签名证书指纹 |
| ApkZipalignCheck.bat | --align | 以 zipalign -c 4 检查 4 字节对齐，不改写 APK |

## 环境

程序使用 Windows 的 .NET Framework 4.8。文件摘要与体积分析可独立使用。左下角「工具环境」显示实际选中的路径，缺少单个工具只影响对应功能。

- Android SDK 按 ANDROID_HOME、ANDROID_SDK_ROOT、用户目录下的 Android SDK 依次查找，最后查 PATH。使用 platform-tools 中的 adb，按版本从高到低查找正式版 Build Tools 中的 aapt2、zipalign 和 lib\apksigner.jar。
- Java 优先查 JAVA_HOME，再查 PATH。验签需要 java，查看 JAR 签名需要 keytool。修改系统环境变量后请重新启动程序。
- 只需为当前终端指定 SDK 时，在 PowerShell 中运行下列两行。

```powershell
$env:ANDROID_HOME = Join-Path $env:LOCALAPPDATA "Android\Sdk"
.\AndroidTool.exe
```

## 构建和验证

源码在 [src](src)，构建需有 .NET Framework 4.8 目标包。运行 [build.bat](build.bat) 会调用 Windows 的 MSBuild 并在工程根目录生成程序。发布时复制 AndroidTool.exe、scripts 和本说明即可。

在工程根目录用 Windows PowerShell 5.1 分别执行下列命令。窗口测试需要一个签名有效、通过 4 字节对齐检查的样例包。请自行提供样例，默认读取 samples 目录的 debug.apk 和 unsigned.apk，缺少未签名的对照包时跳过该项。安装测试使用模拟数据，两项测试都不会向设备安装 APK。

```powershell
powershell.exe -NoProfile -STA -File .\tests\smoke.ps1 -Apk '.\samples\debug.apk' -UnsignedApk '.\samples\unsigned.apk'
powershell.exe -NoProfile -File .\tests\installer.ps1
```
