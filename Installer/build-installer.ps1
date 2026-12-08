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

$snipLiteDirectory = Join-Path $publishDirectory "SnipLite"
$snipLiteExecutable = Join-Path $snipLiteDirectory "sniplite.exe"
$snipLiteUrl = "https://github.com/MrTangLuyao/sniplite/releases/download/v1.7.2/sniplite_1.7.2_portable_x64.exe"
$snipLiteSha256 = "05A9367D36F43863AB9B3A7BAC26042D329009CDCC16A6C3A29E73B6B50163DA"

Write-Host "正在准备 SnipLite 截图组件……"
New-Item -ItemType Directory -Path $snipLiteDirectory -Force | Out-Null
Invoke-WebRequest -Uri $snipLiteUrl -OutFile $snipLiteExecutable -UseBasicParsing
if ((Get-FileHash -LiteralPath $snipLiteExecutable -Algorithm SHA256).Hash -ne $snipLiteSha256) {
    Remove-Item -LiteralPath $snipLiteExecutable -Force
    throw "SnipLite 下载文件的 SHA256 校验失败。"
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

$output = Join-Path $projectRoot "artifacts\installer\即用-安装程序-V1.0.7.exe"
if (-not (Test-Path -LiteralPath $output)) {
    throw "安装包编译结束，但未找到预期文件：$output"
}

$hash = (Get-FileHash -LiteralPath $output -Algorithm SHA256).Hash
Write-Host "安装包已生成：$output"
Write-Host "SHA256：$hash"
