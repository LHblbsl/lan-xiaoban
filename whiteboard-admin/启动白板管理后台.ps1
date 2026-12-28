# 独立白板 管理后台 · 本地服务启动器
# 作用：起一个只监听 127.0.0.1 的静态服务器，再用默认浏览器打开后台。
# 为什么不能直接双击 index.html：file:// 打开时浏览器把来源视为 null，
# 云端网关不会给 null 回 Access-Control-Allow-Origin，所有接口请求都会被拦成 Failed to fetch。

param(
    [switch]$NoBrowser
)

$ErrorActionPreference = 'Stop'
$dir = $PSScriptRoot
if (-not $dir) { $dir = Split-Path -Parent $MyInvocation.MyCommand.Path }

function Find-FreePort {
    param([int[]]$Candidates)
    foreach ($p in $Candidates) {
        $client = New-Object System.Net.Sockets.TcpClient
        try {
            $client.Connect('127.0.0.1', $p)
            $client.Close()
        } catch {
            return $p
        } finally {
            try { $client.Dispose() } catch { }
        }
    }
    return $null
}

$py = $null
$cmd = Get-Command python -ErrorAction SilentlyContinue
if ($cmd) { $py = $cmd.Source }
if (-not $py) {
    $cmd = Get-Command py -ErrorAction SilentlyContinue
    if ($cmd) { $py = $cmd.Source }
}
if (-not $py) {
    $fallback = Join-Path $env:LOCALAPPDATA '..\..\.dsh\dsh-runtimes\dsh-primary-runtime\dependencies\python\python.exe'
    if (Test-Path $fallback) { $py = (Resolve-Path $fallback).Path }
}
if (-not $py) {
    Write-Host '[X] 没找到 Python，无法启动本地服务。' -ForegroundColor Red
    Write-Host '    装好 Python 后重试，或手动执行：python -m http.server 8899 --directory "' -NoNewline
    Write-Host $dir -NoNewline
    Write-Host '"'
    exit 1
}

$port = Find-FreePort -Candidates (8910..8916)
if (-not $port) { $port = 8910 }

$url = "http://127.0.0.1:$port/index.html"
Write-Host '==============================================' -ForegroundColor Cyan
Write-Host '  独立白板 管理后台' -ForegroundColor Cyan
Write-Host ''
Write-Host "  地址: $url"
Write-Host '  口令: 打开 ADMIN-TOKEN.local.txt 查看独立管理员口令'
Write-Host ''
Write-Host '  保持这个窗口开着；按 Ctrl+C 或关闭窗口即停止服务。'
Write-Host '==============================================' -ForegroundColor Cyan
Write-Host ''

if (-not $NoBrowser) {
    try { Start-Process $url } catch { Write-Host "[!] 自动打开浏览器失败，请手动访问 $url" -ForegroundColor Yellow }
}

# 只把 index.html 复制到临时目录再对外提供，避免同目录的 ADMIN-TOKEN.local.txt 被本地 HTTP 暴露。
$serve = Join-Path ([IO.Path]::GetTempPath()) ('wb-admin-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $serve | Out-Null
Copy-Item -LiteralPath (Join-Path $dir 'index.html') -Destination (Join-Path $serve 'index.html') -Force
Push-Location $serve
try {
    & $py -m http.server $port --bind 127.0.0.1 --directory $serve
} finally {
    Pop-Location
    try { Remove-Item -LiteralPath $serve -Recurse -Force } catch { }
    Write-Host ''
    Write-Host '服务已停止。'
}
