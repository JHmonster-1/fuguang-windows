[CmdletBinding()]
param(
    [ValidateSet("win-x64")]
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$projectRoot = Split-Path -Parent $PSScriptRoot
$projectFile = Join-Path $projectRoot "Jiyong.Spike.csproj"
$publishDirectory = Join-Path $projectRoot "artifacts\publish\$Runtime"
$installerScript = Join-Path $PSScriptRoot "即用.iss"
$compilerCandidates = @(
    (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
    (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe"),
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")
)
$compiler = $compilerCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1

if (-not $compiler) {
    throw "未找到 Inno Setup 6。请先安装后再运行本脚本。"
}

if (Test-Path -LiteralPath $publishDirectory) {
    $resolvedProjectRoot = [System.IO.Path]::GetFullPath($projectRoot).TrimEnd('\') + '\'
    $resolvedPublishDirectory = [System.IO.Path]::GetFullPath($publishDirectory)
    if (-not $resolvedPublishDirectory.StartsWith($resolvedProjectRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "发布目录不在项目目录内，拒绝清理：$resolvedPublishDirectory"
    }
    Remove-Item -LiteralPath $resolvedPublishDirectory -Recurse -Force
}

Write-Host "正在发布即用自包含程序……"
dotnet publish $projectFile `
    --configuration Release `
    --runtime $Runtime `
    --self-contained true `
    --output $publishDirectory `
    -p:PublishReadyToRun=false `
    -p:DebugType=None `
    -p:DebugSymbols=false

if ($LASTEXITCODE -ne 0) {
    throw "即用发布失败，退出代码：$LASTEXITCODE"
}

# The self-contained desktop runtime may publish satellite assemblies independently.
foreach ($culture in @('cs','de','es','fr','it','ja','ko','pl','pt-BR','ru','tr')) {
    $folder = Join-Path $publishDirectory $culture
    if (Test-Path -LiteralPath $folder) {
        Get-ChildItem -LiteralPath $folder -File -Filter '*.resources.dll' | Remove-Item -Force
        if (-not (Get-ChildItem -LiteralPath $folder -Force)) {
            Remove-Item -LiteralPath $folder
        }
    }
}
if (Get-ChildItem -LiteralPath $publishDirectory -File -Filter 'ZXing*.dll') {
    throw "发布目录仍包含旧截图组件。"
}

$snipLiteDirectory = Join-Path $publishDirectory "SnipLite"
$snipLiteExecutable = Join-Path $snipLiteDirectory "sniplite.exe"
$snipLiteSource = "f6eedcbd8e24f294ca2e6e0a1e670723e1d9e247"
$snipLitePatch = Join-Path $projectRoot "ThirdParty\SnipLite\jiyong-toolbar.patch"
if ((& zig version) -ne '0.17.1') { throw "请安装 Zig 0.17.1。" }

Write-Host "正在构建带翻译工具栏的 SnipLite……"
$sourceDirectory = Join-Path ([System.IO.Path]::GetTempPath()) ("jiyong-sniplite-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $sourceDirectory | Out-Null
try {
    $checkout = $sourceDirectory
    & git -C $checkout init --quiet
    if ($LASTEXITCODE -ne 0) { throw "无法初始化 SnipLite 源码目录。" }
    & git -C $checkout fetch --quiet --depth 1 https://github.com/MrTangLuyao/sniplite.git $snipLiteSource
    if ($LASTEXITCODE -ne 0) { throw "无法获取固定版本的 SnipLite 源码。" }
    & git -C $checkout read-tree FETCH_HEAD
    if ($LASTEXITCODE -ne 0) { throw "无法读取 SnipLite 源码树。" }

    # Apply to Git's canonical blobs before checkout, independent of Windows line endings.
    $patchForApply = Join-Path $checkout ".git\jiyong-toolbar.patch"
    $patchText = [IO.File]::ReadAllText($snipLitePatch).Replace("`r`n", "`n")
    [IO.File]::WriteAllText($patchForApply, $patchText, [Text.UTF8Encoding]::new($false))
    & git -C $checkout apply --cached $patchForApply
    if ($LASTEXITCODE -ne 0) { throw "SnipLite 翻译补丁与上游源码不匹配。" }
    & git -C $checkout checkout-index --all
    if ($LASTEXITCODE -ne 0) { throw "无法写入带补丁的 SnipLite 源码。" }
    Push-Location $checkout
    try {
        & zig build test -Dedition=portable_full --summary all
        if ($LASTEXITCODE -ne 0) { throw "SnipLite 测试失败。" }
        & zig build -Dedition=portable_full
        if ($LASTEXITCODE -ne 0) { throw "SnipLite 编译失败。" }
    } finally { Pop-Location }
    $builtExecutable = Join-Path $checkout "zig-out\bin\sniplite.exe"
    $info = (Get-Item -LiteralPath $builtExecutable).VersionInfo
    if ($info.FileMajorPart -ne 2 -or $info.FileMinorPart -ne 0 -or $info.FileBuildPart -ne 0) {
        throw "构建后的 SnipLite 版本校验失败。"
    }
    $probe = Start-Process -FilePath $builtExecutable -ArgumentList 'version' -PassThru
    if (-not $probe.WaitForExit(15000)) { $probe.Kill(); throw "SnipLite 启动超时。" }
    if ($probe.ExitCode -ne 0) { throw "SnipLite CLI 启动失败。" }
    New-Item -ItemType Directory -Path $snipLiteDirectory -Force | Out-Null
    Copy-Item -LiteralPath $builtExecutable -Destination $snipLiteExecutable
}
finally {
    Remove-Item -LiteralPath $sourceDirectory -Recurse -Force
}

$ocrArchive = Join-Path $publishDirectory "sniplite_ocr.zip"
$ocrUrl = "https://github.com/MrTangLuyao/sniplite/releases/download/ocr-2/sniplite_ocr.zip"
$ocrSha256 = "95F755E54B201F0276E6E024300FF9185486774301CDFDEAE57DC874CAFFB29E"
Write-Host "正在准备 SnipLite 离线 OCR 模块……"
try {
    Invoke-WebRequest -Uri $ocrUrl -OutFile $ocrArchive -UseBasicParsing
    if ((Get-FileHash -LiteralPath $ocrArchive -Algorithm SHA256).Hash -ne $ocrSha256) {
        throw "SnipLite OCR 模块的 SHA256 校验失败。"
    }
    Expand-Archive -LiteralPath $ocrArchive -DestinationPath $snipLiteDirectory
}
finally {
    Remove-Item -LiteralPath $ocrArchive -Force -ErrorAction SilentlyContinue
}

$ocrDirectory = Join-Path $snipLiteDirectory "ocr"
$ocrFiles = @(
    "PP-OCRv6_det_tiny.onnx", "PP-OCRv6_rec_tiny.onnx", "onnxruntime.dll",
    "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "msvcp140_1.dll",
    "NOTICE.txt", "LICENSE-onnxruntime.txt", "LICENSE-PaddleOCR.txt",
    "ThirdPartyNotices-onnxruntime.txt"
)
foreach ($file in $ocrFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $ocrDirectory $file) -PathType Leaf)) {
        throw "SnipLite OCR 模块缺少文件：$file"
    }
}

$licenseDirectory = Join-Path $publishDirectory "ThirdPartyLicenses"
New-Item -ItemType Directory -Path $licenseDirectory -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $projectRoot "ThirdPartyLicenses\SnipLite-License.txt") -Destination $licenseDirectory

Write-Host "正在生成 Windows 安装包……"
& $compiler $installerScript
if ($LASTEXITCODE -ne 0) {
    throw "安装包编译失败，退出代码：$LASTEXITCODE"
}

$output = Join-Path $projectRoot "artifacts\installer\即用-安装程序-V1.0.39.exe"
if (-not (Test-Path -LiteralPath $output)) {
    throw "安装包编译结束，但未找到预期文件：$output"
}

$hash = (Get-FileHash -LiteralPath $output -Algorithm SHA256).Hash
Write-Host "安装包已生成：$output"
Write-Host "SHA256：$hash"
