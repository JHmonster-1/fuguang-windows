# 即用安装包

## 构建方式

1. 安装 .NET 10 SDK、Inno Setup 6、Git 和 MinGW-w64 x64。将 `gcc` 与 `windres` 加入 PATH。
2. 在项目根目录运行：

```powershell
.\Installer\build-installer.ps1
```

3. 构建完成后，可分发安装包位于：

```text
artifacts\installer\即用-安装程序-V1.0.14.exe
```

安装包为 Windows x64 自包含版本，目标用户无需单独安装 .NET、Everything 或 SnipLite。构建脚本会基于固定的 SnipLite 1.7.2 源码应用即用的工具栏补丁，同时下载并校验官方 `ocr-2` 模块。OCR 模型、运行库和上游许可文件位于 `SnipLite\ocr`。安装向导支持选择安装位置、创建开始菜单快捷方式、可选创建桌面快捷方式、安装完成后启动及从 Windows 应用列表卸载。

安装包内置 Everything `1.4.1.1032 x64` 普通稳定版作为本地搜索引擎：

- 不为 Everything 创建独立的 Windows 应用条目、开始菜单或桌面快捷方式。
- 检测到现有 Everything 服务时直接复用，不修改其所有权。
- 未检测到服务时安装由即用管理的 Everything 服务，并在卸载时仅移除该受管服务。
- 即用启动后按需拉起隐藏托盘图标的 Everything 客户端，为 IPC 搜索提供后台能力。
- 受管配置和索引位于 `%ProgramData%\JiyongSpike\Everything`，卸载即用时删除。
- 官方许可保存在发布目录的 `ThirdPartyLicenses\Everything-License.txt`。

安装向导使用项目内的 Inno Setup 简体中文语言文件，来源为 `kira-96/Inno-Setup-Chinese-Simplified-Translation`，许可与维护信息保留在语言文件头部。
