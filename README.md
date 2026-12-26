# 随声麦 · MicRelay

把 Android 手机变成 Windows 电脑的无线麦克风。电脑主动连接同一局域网中的手机，通过 VB-CABLE 把声音送给 Skydive、录音机或其他支持麦克风输入的应用。耳机继续播放电脑声音。

## 快速开始

1. **Android 8.0 及以上手机**　[下载并安装随声麦 APK](https://github.com/CN-JD/MicRelay/releases/download/v1.1/MicRelay-1.1.apk)。
2. **Windows x64 电脑**　首次使用先安装 [VB-CABLE](https://vb-audio.com/Cable/) 并重启，再[下载 Windows 接收器](https://github.com/CN-JD/MicRelay/releases/download/v1.0/MicRelay.exe)，双击 EXE 直接运行。系统输入选 **CABLE Output**，输出保留耳机或扬声器。
3. **配对**　两端接入同一局域网。打开手机应用，把手机显示的 Wi-Fi 地址输入电脑，点击「连接手机」。确认配对码一致后，在电脑确认接收，在手机开启麦克风。
4. **传音**　手机应用需保持在前台。点「黑屏省电」可继续传音，双击恢复显示。锁屏或切到后台会断开。

[详细说明与故障排查](docs/使用说明.md) · [全部版本](https://github.com/CN-JD/MicRelay/releases)

## 从源码构建

在 Windows x64 上使用 PowerShell 7，从仓库根目录运行。请替换示例中的 SDK 和 JDK 路径。

~~~powershell
./scripts/Build-Windows.ps1
./scripts/Build-Android.ps1 -Sdk 'D:\Android\Sdk' -Jdk 'D:\JDK\jdk-21'
~~~

Windows 端使用 .NET Framework 4.x 的 C# 编译器与 WPF。安卓端需要 JDK 21、Android SDK Platform 35 和 Build Tools 35.0.0，支持 Android 8.0 及以上。产物在 build 目录。首次构建 APK 时会生成本地签名密钥，请妥善备份 signing 目录并避免提交。自行签名的 APK 无法直接覆盖不同签名的版本。

## 连接与隐私

手机监听 Wi-Fi 私有 IPv4 地址的 TCP 42861 端口。双方通过 TLS 1.2 连接，使用设备证书和双方随机数生成配对码，需人工核对。音频为 16 kHz 单声道 PCM16，每帧 20 毫秒。工具不保存音频，不使用云端中转。电脑会在本机记住上次连接的手机 IP。其他使用该录音设备的应用也能接收声音。
