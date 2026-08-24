# 即用安装包

## 构建方式

1. 安装 .NET 10 SDK 与 Inno Setup 6。
2. 在项目根目录运行：

```powershell
.\Installer\build-installer.ps1
```

3. 构建完成后，可分发安装包位于：

```text
artifacts\installer\即用-安装程序-V1.0.1.exe
```

安装包为 Windows x64 自包含版本，目标用户无需单独安装 .NET。安装向导支持选择安装位置、创建开始菜单快捷方式、可选创建桌面快捷方式、安装完成后启动及从 Windows 应用列表卸载。

安装向导使用项目内的 Inno Setup 简体中文语言文件，来源为 `kira-96/Inno-Setup-Chinese-Simplified-Translation`，许可与维护信息保留在语言文件头部。
