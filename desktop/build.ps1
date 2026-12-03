param(
    [string]$OutputPath = (Join-Path (Split-Path -Parent $PSScriptRoot) 'VexBot.exe')
)

$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$output = [IO.Path]::GetFullPath($OutputPath)
if ([IO.Path]::GetFileName($output) -cne 'VexBot.exe') {
    throw '输出路径的文件名必须是 VexBot.exe。'
}
$outputDirectory = [IO.Path]::GetDirectoryName($output)
$compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    throw '请在安装 .NET Framework 4.8 或更高版本的 Windows 上构建。'
}

$sdkVersion = '1.0.4370.26'
$sdkHash = '1C0DACAC84B70109B3FD42F90C53A0BA942ABC3A87590D7A4E0CCD86E4A06CF4'
$cache = Join-Path $project '.tools\desktop-sdk'
$package = Join-Path $cache "microsoft.web.webview2.$sdkVersion.nupkg"
[void](New-Item -ItemType Directory -Path $cache -Force)
$staging = Join-Path $cache ([Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $staging)

try {
    if (-not (Test-Path -LiteralPath $package) -or (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne $sdkHash) {
        $download = Join-Path $staging 'webview2.nupkg'
        $downloadArgs = @{
            Uri = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$sdkVersion/microsoft.web.webview2.$sdkVersion.nupkg"
            OutFile = $download
            TimeoutSec = 120
            UseBasicParsing = $true
        }
        if ($env:HTTPS_PROXY) { $downloadArgs.Proxy = $env:HTTPS_PROXY }
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest @downloadArgs
        if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne $sdkHash) {
            throw 'WebView2 SDK 校验失败。'
        }
        Copy-Item -LiteralPath $download -Destination $package -Force
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $sdkFiles = [ordered]@{
        'lib/net462/Microsoft.Web.WebView2.Core.dll' = 'Microsoft.Web.WebView2.Core.dll'
        'lib/net462/Microsoft.Web.WebView2.WinForms.dll' = 'Microsoft.Web.WebView2.WinForms.dll'
        'LICENSE.txt' = 'LICENSE.txt'
        'NOTICE.txt' = 'NOTICE.txt'
    }
    foreach ($architecture in @('x86', 'x64', 'arm64')) {
        $loader = "runtimes/win-$architecture/native/WebView2Loader.dll"
        $sdkFiles.Add($loader, $loader)
    }
    $stagedRuntime = Join-Path $staging 'desktop-runtime'
    $archive = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        foreach ($item in $sdkFiles.GetEnumerator()) {
            $entry = $archive.GetEntry($item.Key)
            if (-not $entry) { throw "WebView2 SDK 缺少文件 $($item.Key)" }
            $file = Join-Path $stagedRuntime $item.Value
            [void](New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($file)) -Force)
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $file)
        }
    } finally {
        $archive.Dispose()
    }

    $versionSource = Get-Content -LiteralPath (Join-Path $project 'starbridge\__init__.py') -Raw
    if ($versionSource -notmatch '(?m)^__version__\s*=\s*"([0-9]+\.[0-9]+\.[0-9]+)"') {
        throw '无法读取 VexBot 版本。'
    }
    $version = $Matches[1]
    $assemblyInfo = Join-Path $staging 'AssemblyInfo.cs'
    @"
using System.Reflection;
[assembly: AssemblyTitle("VexBot Desktop")]
[assembly: AssemblyDescription("VexBot Windows Desktop")]
[assembly: AssemblyProduct("VexBot")]
[assembly: AssemblyCompany("VexBot")]
[assembly: AssemblyVersion("$version.0")]
[assembly: AssemblyFileVersion("$version.0")]
[assembly: AssemblyInformationalVersion("$version")]
"@ | Set-Content -LiteralPath $assemblyInfo -Encoding UTF8

    $icon = Join-Path $staging 'VexBot.ico'
    $png = [IO.File]::ReadAllBytes((Join-Path $project 'starbridge-website\mark.png'))
    $writer = New-Object IO.BinaryWriter ([IO.File]::Create($icon))
    try {
        # One 256px PNG image in the Windows ICO directory format.
        $writer.Write([byte[]]@(0, 0, 1, 0, 1, 0, 0, 0, 0, 0, 1, 0, 32, 0))
        $writer.Write([uint32]$png.Length)
        $writer.Write([uint32]22)
        $writer.Write([byte[]]$png)
    } finally {
        $writer.Dispose()
    }

    $stagedExe = Join-Path $staging 'VexBot.exe'
    $references = @(
        '/reference:System.Windows.Forms.dll', '/reference:System.Drawing.dll', '/reference:System.Web.Extensions.dll',
        ('/reference:' + (Join-Path $stagedRuntime 'Microsoft.Web.WebView2.Core.dll')),
        ('/reference:' + (Join-Path $stagedRuntime 'Microsoft.Web.WebView2.WinForms.dll'))
    )
    $sources = @(
        (Join-Path $PSScriptRoot 'VexBot.Desktop.cs'),
        (Join-Path $PSScriptRoot 'BrowserSurface.cs'),
        $assemblyInfo
    )
    & $compiler /nologo /langversion:5 /codepage:65001 /target:winexe /platform:anycpu /optimize+ @references "/win32icon:$icon" "/win32manifest:$PSScriptRoot\VexBot.manifest" "/out:$stagedExe" @sources
    if ($LASTEXITCODE -ne 0) { throw '桌面程序编译失败。' }

    foreach ($path in $sdkFiles.Values) {
        $target = Join-Path (Join-Path $outputDirectory 'desktop-runtime') $path
        [void](New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($target)) -Force)
        Copy-Item -LiteralPath (Join-Path $stagedRuntime $path) -Destination $target -Force
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'VexBot.exe.config') -Destination "$output.config" -Force
    Copy-Item -LiteralPath $stagedExe -Destination $output -Force
    Write-Output "VexBot 桌面端已生成：$output"
} finally {
    $fullStage = [IO.Path]::GetFullPath($staging)
    $fullCache = [IO.Path]::GetFullPath($cache) + [IO.Path]::DirectorySeparatorChar
    if ($fullStage.StartsWith($fullCache, [StringComparison]::OrdinalIgnoreCase) -and
        (Test-Path -LiteralPath $fullStage)) {
        Remove-Item -LiteralPath $fullStage -Recurse -Force
    }
}
