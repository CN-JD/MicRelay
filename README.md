# 随声麦 · MicRelay

把 Android 手机变成 Windows 电脑的无线麦克风。电脑主动连接同一局域网中的手机，通过 VB-CABLE 把声音送给 Skydive、录音机或其他支持麦克风输入的应用。耳机继续播放电脑声音。

## 快速开始

1. 从 [Releases](https://github.com/CN-JD/MicRelay/releases) 下载 MicRelay.apk 和 MicRelay.exe，或按下方说明编译。
2. 电脑安装 [VB-CABLE](https://vb-audio.com/Cable/) 并重启。Windows 默认输入选 **CABLE Output**，输出保留耳机。
3. 打开手机端，把显示的 Wi-Fi 地址输入电脑接收器。确认两端配对码完全一致，再允许录音。
4. 保持手机应用在前台。手机端可静音，电脑端可调整增益。Android 1.1 支持点击「黑屏省电」后继续传音，双击屏幕即可恢复。锁屏或切到后台会断开。

[详细说明与故障排查](docs/使用说明.md)

## 从源码构建

在 Windows x64 上使用 PowerShell 7，从仓库根目录运行。请替换示例中的 SDK 和 JDK 路径。

~~~powershell
./scripts/Build-Windows.ps1
./scripts/Build-Android.ps1 -Sdk 'D:\Android\Sdk' -Jdk 'D:\JDK\jdk-21'
~~~

Windows 端使用 .NET Framework 4.x 的 C# 编译器与 WPF。安卓端需要 JDK 21、Android SDK Platform 35 和 Build Tools 35.0.0，支持 Android 8.0 及以上。产物在 build 目录。首次构建 APK 时会生成本地签名密钥，请妥善备份 signing 目录并避免提交。自行签名的 APK 无法直接覆盖不同签名的版本。

## 连接与隐私

手机监听 Wi-Fi 私有 IPv4 地址的 TCP 42861 端口。双方通过 TLS 1.2 连接，使用设备证书和双方随机数生成配对码，需人工核对。音频为 16 kHz 单声道 PCM16，每帧 20 毫秒。工具不保存音频，不使用云端中转。电脑会在本机记住上次连接的手机 IP。其他使用该录音设备的应用也能接收声音。
