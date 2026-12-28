# 编译“浏览器扩展备份.exe”
# 依赖：Windows 自带的 .NET Framework 4.x 编译器（csc.exe），无需安装任何 SDK。
param(
    [string]$Output = (Join-Path $PSScriptRoot "浏览器扩展备份.exe")
)
$ErrorActionPreference = "Stop"

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe" }
if (-not (Test-Path $csc)) { throw "未找到 .NET Framework 编译器 csc.exe" }

$src = Join-Path $PSScriptRoot "src"
$ico = Join-Path $PSScriptRoot "app.ico"

if (-not (Test-Path $ico)) {
    # 从 chrome-ext-backup 的图标缩放产物生成多尺寸 ICO（PNG 内嵌格式）
    $iconDir = Join-Path (Split-Path $PSScriptRoot -Parent) "chrome-ext-backup\extension\icons"
    if (Test-Path $iconDir) {
        $sizes = @(16, 48, 128)
        $pngs = @()
        foreach ($s in $sizes) {
            $p = Join-Path $iconDir "icon$s.png"
            if (-not (Test-Path $p)) { throw "缺少图标文件：$p" }
            $pngs += ,([IO.File]::ReadAllBytes($p))
        }
        $ms = New-Object IO.MemoryStream
        $bw = New-Object IO.BinaryWriter($ms)
        $bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
        $offset = 6 + 16 * $sizes.Count
        for ($i = 0; $i -lt $sizes.Count; $i++) {
            $s = $sizes[$i]
            $bw.Write([byte]$s); $bw.Write([byte]$s); $bw.Write([byte]0); $bw.Write([byte]0)
            $bw.Write([uint16]1); $bw.Write([uint16]32)
            $bw.Write([uint32]$pngs[$i].Length); $bw.Write([uint32]$offset)
            $offset += $pngs[$i].Length
        }
        foreach ($p in $pngs) { $bw.Write($p) }
        $bw.Flush()
        [IO.File]::WriteAllBytes($ico, $ms.ToArray())
        Write-Host "已生成图标 app.ico"
    }
}

$argsCsc = @(
    "/nologo", "/codepage:65001", "/target:winexe", "/platform:anycpu", "/optimize+"
)
if (Test-Path $ico) { $argsCsc += "/win32icon:$ico" }
$argsCsc += "/out:$Output"
$argsCsc += @(
    "/r:System.dll", "/r:System.Core.dll", "/r:System.Drawing.dll", "/r:System.Windows.Forms.dll",
    "/r:System.IO.Compression.dll", "/r:System.IO.Compression.FileSystem.dll",
    "/r:System.Web.Extensions.dll", "/r:System.Security.dll"
)
$argsCsc += @((Join-Path $src "Core.cs"), (Join-Path $src "Cloud.cs"), (Join-Path $src "Program.cs"))

& $csc @argsCsc
if ($LASTEXITCODE -ne 0) { throw "编译失败（csc 退出码 $LASTEXITCODE）" }
Write-Host "编译成功：$Output（$([math]::Round((Get-Item $Output).Length / 1KB, 1)) KB）"