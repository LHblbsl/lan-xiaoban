param(
    [string]$Version = "1.0.3",
    [string]$Configuration = "Release",
    [switch]$SkipPublish
)
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$build = Join-Path $root "_wb_setup_build"
$app = Join-Path $build "app"
$setupProj = Join-Path $root "SideDock.Whiteboard.Setup"
$dist = Join-Path $root "dist-whiteboard"
$stamp = Get-Date -Format "HH:mm:ss"
function Step([string]$s) { Write-Host "[$stamp] $s" -ForegroundColor Cyan }

New-Item -ItemType Directory -Force -Path $build, $dist | Out-Null

if (-not $SkipPublish) {
    Step "1/5 发布独立白板（自包含 .NET 8）"
    if (Test-Path $app) { Remove-Item -LiteralPath $app -Recurse -Force }
    dotnet publish (Join-Path $root "SideDock.Whiteboard.Standalone\SideDock.Whiteboard.Standalone.csproj") `
        -c $Configuration -r win-x64 --self-contained true -p:DebugType=none -p:DebugSymbols=false -o $app
    if ($LASTEXITCODE -ne 0) { throw "独立白板发布失败" }
}

Step "2/5 裁掉主程序/展台/PDF等无关资源，仅保留白板运行所需"
foreach ($rel in @("backboard","pdfjs","Docs","panel","models","web-cam","ru","ja","ko","de","fr","es","it","pl","pt-BR","tr","cs","zh-Hant")) {
    $p = Join-Path $app $rel
    if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Recurse -Force }
}
foreach ($f in @("opencv_videoio_ffmpeg4100_64.dll","onnxruntime_providers_azure.lib","sherpa-onnx-c-api.dll","onnxruntime.dll","SideDock.pdb","SideDockWhiteboard.pdb","SideDock.exe")) {
    $p = Join-Path $app $f
    if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force }
}
foreach ($junk in @("SideDockWhiteboardSetup.log","portable.flag")) { $j=Join-Path $app $junk; if (Test-Path -LiteralPath $j) { Remove-Item -LiteralPath $j -Force } }
$oldData = Join-Path $app "Data"; if (Test-Path -LiteralPath $oldData) { Remove-Item -LiteralPath $oldData -Recurse -Force }
foreach ($rt in @("runtimes\win-arm64","runtimes\win-x86")) {
    $p = Join-Path $app $rt
    if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Recurse -Force }
}
if (-not (Test-Path (Join-Path $app "SideDockWhiteboard.exe"))) { throw "发布结果缺少主程序" }
if (-not (Test-Path (Join-Path $app "web\index.html"))) { throw "发布结果缺少白板页面" }
if (-not (Test-Path (Join-Path $app "web\oobe\index.html"))) { throw "发布结果缺少新手引导" }
if (-not (Test-Path (Join-Path $app "SideDock.Feature.Board.dll"))) { throw "发布结果缺少白板程序集" }

$utf8 = [System.Text.UTF8Encoding]::new($false)
[IO.File]::WriteAllText((Join-Path $app "version.txt"), $Version, $utf8)
$modulesDir = Join-Path $app "Modules"
New-Item -ItemType Directory -Force -Path $modulesDir | Out-Null
$moduleReadme = "蓝小板独立白板 · 模块扩展目录`r`n`r`n为后续「超级蓝小板」预留的稳定接入点。`r`n把实现 IWhiteboardStandaloneModule 的独立模块 DLL 放在此目录，宿主启动时会调用 Initialize；退出时 Shutdown。`r`n模块使用独立通道 whiteboard-standalone 与独立数据目录，可订阅 LanOpened，也可把 .lan 交回宿主统一导入。`r`n当前版本不内置、不自动下载任何扩展模块。`r`n"
[IO.File]::WriteAllText((Join-Path $modulesDir "README.txt"), $moduleReadme, $utf8)

Step "3/5 生成白板专属 payload.zip"
$files = Get-ChildItem -LiteralPath $app -Recurse -File | ForEach-Object {
    [ordered]@{ path = $_.FullName.Substring($app.Length + 1).Replace('\','/'); size = $_.Length; sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
}
$manifest = [ordered]@{ product = "SideDockWhiteboard"; version = $Version; generatedAt = (Get-Date).ToString("o"); files = $files }
[IO.File]::WriteAllText((Join-Path $app "install-manifest.json"), ($manifest | ConvertTo-Json -Depth 5), $utf8)
$payload = Join-Path $setupProj "payload.zip"
if (Test-Path -LiteralPath $payload) { Remove-Item -LiteralPath $payload -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($app, $payload, [IO.Compression.CompressionLevel]::Optimal, $false)

Step "4/5 编译白板独立安装程序（net48，安装器本体很小）"
$assets = Join-Path $setupProj "Assets"
New-Item -ItemType Directory -Force -Path $assets | Out-Null
Copy-Item -LiteralPath (Join-Path $root "SideDock.Whiteboard.Standalone\Assets\board.ico") -Destination (Join-Path $assets "board.ico") -Force
$wv = Join-Path $root "..\_setup_build\redist\MicrosoftEdgeWebview2Setup.exe"
if (Test-Path -LiteralPath $wv) { Copy-Item -LiteralPath $wv -Destination (Join-Path $setupProj "MicrosoftEdgeWebview2Setup.exe") -Force }
$setupOut = Join-Path $build "setup"
if (Test-Path -LiteralPath $setupOut) { Remove-Item -LiteralPath $setupOut -Recurse -Force }
dotnet build $setupProj -c $Configuration -o $setupOut
if ($LASTEXITCODE -ne 0) { throw "安装程序编译失败" }

Step "生成免安装绿色版 ZIP"
$portableBase = Join-Path $build "portable"
if (Test-Path -LiteralPath $portableBase) { Remove-Item -LiteralPath $portableBase -Recurse -Force }
$portableRoot = Join-Path $portableBase ("SideDockWhiteboard-Portable-{0}" -f $Version)
New-Item -ItemType Directory -Force -Path $portableBase | Out-Null
Copy-Item -LiteralPath $app -Destination $portableRoot -Recurse -Force
[IO.File]::WriteAllText((Join-Path $portableRoot "portable.flag"), "SideDockWhiteboard Portable", $utf8)
$portableReadme = "蓝小板独立白板 · 绿色版（免安装）`r`n`r`n1. 将整个文件夹解压到任意位置，双击 SideDockWhiteboard.exe。`r`n2. 首次打开会问是否开机自启、是否关联 .lan 白板文件，并选择进入新手引导或直接进入白板，和安装版一致。`r`n3. 不用安装：不写卸载项、不建桌面/开始菜单快捷方式、不碰正式蓝小板。`r`n4. 全部白板作品、设置、WebView2 数据都在本文件夹的 Data 目录，搬走后数据一起带走。`r`n5. 停用：先在主设置关闭开机自启动和 .lan 关联，退出后直接删除整个文件夹。`r`n"
[IO.File]::WriteAllText((Join-Path $portableRoot "绿色版使用说明.txt"), $portableReadme, $utf8)
$portableZip = Join-Path $dist ("SideDockWhiteboard-Portable-{0}.zip" -f $Version)
if (Test-Path -LiteralPath $portableZip) { Remove-Item -LiteralPath $portableZip -Force }
[IO.Compression.ZipFile]::CreateFromDirectory($portableRoot, $portableZip, [IO.Compression.CompressionLevel]::Optimal, $true)

Step "5/5 生成安装包与更新清单"
$exe = Join-Path $dist ("SideDockWhiteboardSetup-{0}.exe" -f $Version)
Copy-Item -LiteralPath (Join-Path $setupOut "SideDockWhiteboardSetup.exe") -Destination $exe -Force
$sha = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
$size = (Get-Item -LiteralPath $exe).Length
$release = [ordered]@{ version = $Version; file = (Split-Path $exe -Leaf); bytes = $size; sha256 = $sha; notes = "蓝小板生态独立白板首次公测。"; checkedAt = (Get-Date).ToString("o") }
[IO.File]::WriteAllText((Join-Path $dist "latest-whiteboard.json"), ($release | ConvertTo-Json), $utf8)
Write-Host ""
Write-Host "安装包：$exe" -ForegroundColor Green
Write-Host ("大小：{0:N1} MB  SHA256：{1}" -f ($size / 1MB), $sha)
Write-Host "更新清单：$(Join-Path $dist 'latest-whiteboard.json')"
