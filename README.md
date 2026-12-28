# 随声麦 · MicRelay

把 Android 手机变成 Windows 电脑的无线麦克风。电脑主动连接同一局域网中的手机，通过 VB-CABLE 把声音送给 Skydive、录音机或其他支持麦克风输入的应用。耳机继续播放电脑声音。

## 下载随声麦 1.7

**[Android 8.0 及以上 · 下载 APK](https://github.com/CN-JD/MicRelay/releases/download/v1.7/MicRelay-1.7.apk)** · **[Windows x64 · 下载接收器](https://github.com/CN-JD/MicRelay/releases/download/v1.7/MicRelay-1.7.exe)** · [两端合包与使用说明（ZIP）](https://github.com/CN-JD/MicRelay/releases/download/v1.7/MicRelay-1.7-bundle.zip)

请将手机和电脑一起更新到 1.7，以便自动重连已配对的设备并使用加密 UDP 传音。手机可直接覆盖安装本项目的 v1.1，电脑退出旧版后双击新版 EXE 即可。[更新说明与 SHA-256 校验值](https://github.com/CN-JD/MicRelay/releases/tag/v1.7)

## 快速开始

1. 两端接入同一局域网。首次使用电脑端先安装 [VB-CABLE](https://vb-audio.com/Cable/) 并重启，系统输入选 **CABLE Output**，输出保留耳机或扬声器。
2. 打开手机随声麦。电脑会查找手机，未找到时可手动输入手机显示的 Wi-Fi 地址。点「连接手机」，核对两端的三组配对码，确认一致后在两边同意配对并允许录音。仅在自己的电脑上接受配对。
3. 在 Skydive 或其他录音软件里使用 CABLE Output。看到「正在接收」即可讲话。连接后可以切到后台或锁屏。未录音时「智能待机」会关闭手机麦克风。
4. 新版记住最近配对的一台设备。下次打开两端应用可自动连接。结束当前连接请点「断开连接」，撤销授权请在手机点「忘记已配对的电脑」。

## 传音和省电

| 手机模式 | 适用场合 |
| --- | --- |
| 智能省电（首次使用默认） | 电脑用麦时收音，最后一个录音会话结束约 2 秒后关闭采集并释放 CPU 唤醒锁。适合间歇听写和长时间锁屏。 |
| 持续传音 | 麦克风保持开启，适合连续录音或按下听写键就要立即说话的场合。 |

手机保留用户选过的模式。手动静音优先，可信设备重连、锁屏和网络恢复都会保留静音状态。智能模式下如果电脑端无法检测录音状态，手机保持关麦。某些应用会一直占用虚拟麦克风，只有停止录音后才能进入待机。

开麦后，智能模式在安静约 300 ms 后降低发送频率，声音回来时补发最近最多 50 ms 已采集音频。开麦和恢复说话时，开头的音频还会通过加密 TCP 保护。**待机期间麦克风已关闭，无法补录开麦之前的声音。** 如果经常刚按下快捷键就讲话，建议先切到持续传音。

## 自动传输和锁屏重连

电脑取消质量档位，自动使用 16 kHz 单声道 PCM16，优先 10 ms 帧。TLS 负责控制和首帧，确认加密 UDP 可达后由 UDP 承载实时音频。UDP 无响应自动切回 TLS，无需手动切换。旧接收器和旧手机可通过原有协议通信，不支持快速输出时使用兼容帧长。Opus 仍保留给旧接收器及对照测试。

Windows 优先使用 IAudioClient3 事件驱动输出和动态时钟校正。电平条下方显示实际协议和音频速率。缓冲目标不等于端到端延迟。待机和手动静音时新版电脑约每 45 秒发送一次心跳，开麦请求单独即时发送。网络中断后手机停止采集，双方最多尝试 30 分钟恢复本次连接。系统限制后台网络时，可能要等网络恢复或亮屏。

[1.7 协议、兼容性和上游来源](docs/1.7协议.md)

## 红米与其他手机的顶部状态

点手机端右上角「顶部状态」可检查通知设置、预览「传音中」和「已静音」。预览不会打开麦克风或改变连接。正式传音时，点顶部提示或展开系统通知即可静音、返回应用或断开。恢复传音需要在应用内手动确认。

小米超级岛需要相应的系统支持和小米平台授权。**默认安装包未配置小米 App ID**。在允许 [Android 实时更新](https://developer.android.com/develop/ui/views/notifications/live-update) 的设备上，应用会请求系统显示顶部提示。其余设备使用普通麦克风通知。关闭通知时仍可在应用内操作。

[详细说明与故障排查](docs/使用说明.md) · [红米适配和验证方法](docs/小米超级岛.md) · [已发布版本](https://github.com/CN-JD/MicRelay/releases)

## 从源码构建

在 Windows x64 上使用 PowerShell 7，从仓库根目录运行。请替换示例中的 SDK 和 JDK 路径。

~~~powershell
./scripts/Build-Windows.ps1
./scripts/Build-Android.ps1 -Sdk 'D:\Android\Sdk' -Jdk 'D:\JDK\jdk-21'
~~~

Windows 端使用 .NET Framework 4.x 的 C# 编译器与 WPF，另需 x64 Rust 工具链（本次使用 1.89.0，Windows GNU）。构建脚本会编译并内嵌媒体 DLL，用户无需另装 Rust。可用 `-Rustc` 指定编译器，或用 `-TcpOnly` 构建仅支持 TCP 的兼容版。安卓端需要 JDK 21、Android SDK Platform 36 和 Build Tools 35.0.0，最低支持 Android 8.0，目标 SDK 为 35。构建生成 `build/MicRelay.apk`。首次构建 APK 时会生成本地签名密钥，请妥善备份 signing 目录并避免提交。自行签名的 APK 无法直接覆盖不同签名的版本。

如需沿用已有签名，可以给 Android 构建脚本传入 `-SigningDir`，指向包含 `app.p12` 和 `pass.dpapi` 的原目录。请使用创建密码文件的 Windows 账户。

上面的基础构建只含 PCM。完整构建需要 CMake 3.22 以上、Ninja、Android NDK 和 Windows x64 C 编译器。在 x64 开发者终端配置好 `JAVA_HOME`、`ANDROID_HOME`、`ANDROID_NDK_HOME`，运行以下命令。首次构建下载并校验 [libopus 1.6.1](https://www.opus-codec.org/release/stable/2026/01/14/libopus-1_6_1.html)。使用已解压的本地源码时可传入 `-OpusSource`。

~~~powershell
./scripts/Build-Codecs.ps1
./scripts/Build-Windows.ps1 -WithOpus
./scripts/Build-Android.ps1 -WithOpus
~~~

UDP 抖动缓冲直接复用 [WrenAudio v0.1.2](https://github.com/rubenssc/wrenaudio/blob/v0.1.2/windows/crates/wrenaudio-protocol/src/jitter.rs)，按 [MIT 授权](licenses/WrenAudio-MIT.txt)分发。Windows 播放时钟和 PCM 丢包处理也参考了该项目。语音编码采用 [Opus](licenses/Opus.txt)。两端随包分发相关声明。

## 检查后台传音与通知

对比随声麦和 WrenAudio 的整机耗电、音频延迟、识别字错率和锁屏恢复，请查看[真机对照测试指南](docs/对照测试.md)。`./scripts/Bench.ps1 Devices` 可列出本机可选的测试设备。

构建后，在一台可供测试的 Android 模拟器上打开 Wi-Fi、关闭锁屏密码，把 Android SDK 的 `platform-tools` 加入 PATH。运行 `py tests/background.py emulator-5554`，将最后一个参数替换为 `adb devices` 列出的模拟器编号。脚本只使用 Python 标准库。

脚本会在模拟器上安装并授权 `build/MicRelay.apk`，核对配对码，检查前后台切换、锁屏、静音和恢复是否共用同一条连接，并在断开后检查服务和唤醒锁。测试接收端只统计数据帧，不播放或保存音频。测试结束时会停止模拟器上的随声麦。

在干净的 AOSP 模拟器上运行 `py -B tests/notifications.py emulator-5554` 可验证预览、通知栏操作与断开清理。系统开放并允许实时更新时加 `--promoted`。用 `--installed` 跳过重装和授权，以便验证用户关闭实时更新后的行为。

设置好 `ANDROID_HOME` 和 `JAVA_HOME` 后，执行 `./tests/Run-TopStatusTests.ps1 -Serial emulator-5554`，独立测试包会校验小米模板、资源、按钮、展示时限和回退条件。它不访问麦克风，不验证小米系统授权。

运行 `./tests/Run-StreamTests.ps1` 验证模式状态、静音优先级、静音减传和首字缓冲。运行 `./tests/Run-CaptureMonitorTests.ps1` 验证设备匹配和待机时限，可加 `-Observe` 只读检查本机 VB-CABLE 会话。断开手机连接、确保虚拟声卡空闲后，加 `-VirtualCable` 可短暂启动虚拟录音会话，不读取音频。

在禁用主机音频输入的 AOSP 模拟器上运行 `py -B tests/smart.py emulator-5554`。测试使用真实 Windows 传输代码、模拟的录音请求和丢弃音频的输出端，检查配对、待机、锁屏唤醒、静默、故障、模式切换和旧接收器兼容性。需要本机回环端口 42861 空闲。

运行 `py -B tests/reconnect.py emulator-5554` 可复现电脑停用麦克风后手机锁屏、双向网络停顿、强制断线、无效重连请求、录音需求变化、静音和电脑主动断开。加 `--long-stall` 可进一步检查网络持续无响应直至两端都超时的情况。测试使用同样的静音模拟器与本机回环端口，需与前面的测试分开执行。

## 连接与隐私

手机仅监听 Wi-Fi 私有 IPv4 的 TCP 42861 端口。新版通过 mDNS 查找设备，使用动态 UDP 端口传输加密音频。验证手机证书后才允许发送之前的配对凭据。手机保存凭据摘要，Windows 使用当前账户 DPAPI 保护凭据。应用不保存录音，不使用云端中转。其他正在使用 CABLE Output 的应用也能接收声音。

## 1.7 集成测试

运行 `./tests/Run-ProtocolTests.ps1` 可离线检查 Rust 缓冲、设备发现消息、配对保护与撤销。

在启用 Wi-Fi、关闭宿主机音频输入的独立 Android 模拟器上运行 `./tests/Run-MediaTests.ps1 -Serial emulator-5554`，替换实际设备编号。测试通过模拟器临时中继将加密包送回本机，检查丢失、重复、损坏和 UDP 中断，以及两端重启后的配对和静音。先完成两个平台的默认构建，并把 Android SDK 和 JDK 环境变量配置好。TCP 端口 42861 需空闲。测试不需要实体麦克风。
