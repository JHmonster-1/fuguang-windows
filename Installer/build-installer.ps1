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

Write-Host "正在生成 Windows 安装包……"
& $compiler $installerScript
if ($LASTEXITCODE -ne 0) {
    throw "安装包编译失败，退出代码：$LASTEXITCODE"
}

$output = Join-Path $projectRoot "artifacts\installer\即用-安装程序-V1.0.2.exe"
if (-not (Test-Path -LiteralPath $output)) {
    throw "安装包编译结束，但未找到预期文件：$output"
}

$hash = (Get-FileHash -LiteralPath $output -Algorithm SHA256).Hash
Write-Host "安装包已生成：$output"
Write-Host "SHA256：$hash"
