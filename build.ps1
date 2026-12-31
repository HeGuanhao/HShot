[CmdletBinding()]
param(
    [switch]$Test,
    [string]$WindowsMetadata
)
$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $compiler = Join-Path $framework 'csc.exe'
    if (-not (Test-Path -LiteralPath $compiler)) { throw 'Install .NET Framework 4.8 (x64) first.' }

    if (-not $WindowsMetadata) {
        $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\UnionMetadata'
        $WindowsMetadata = Get-ChildItem -Path "$kits\*\Windows.winmd" -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Directory.Name -match '^\d+\.\d+\.\d+\.\d+$' } |
            Sort-Object { [version]$_.Directory.Name } -Descending |
            Select-Object -First 1 -ExpandProperty FullName
    }
    if (-not $WindowsMetadata -or -not (Test-Path -LiteralPath $WindowsMetadata -PathType Leaf)) {
        throw 'Install the Windows 10/11 SDK or pass -WindowsMetadata with the full path of Windows.winmd.'
    }

    New-Item -ItemType Directory -Path 'build' -Force | Out-Null
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $webZip = Join-Path $PSScriptRoot 'build\HShot-Web.zip'
    # Always package the very same files as both the portable EXE and the download.
    $webFiles = @(Get-ChildItem -Path 'extension\*' -Include '*.png', '*.js', '*.json', '*.css', '*.html' -File | Sort-Object Name)
    $temporary = $webZip + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    $archive = [IO.Compression.ZipFile]::Open($temporary, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in $webFiles) {
            $entry = $archive.CreateEntry($file.Name)
            $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $output = $entry.Open()
            try {
                $content = [IO.File]::ReadAllBytes($file.FullName)
                $output.Write($content, 0, $content.Length)
            } finally { $output.Dispose() }
        }
    } finally { $archive.Dispose() }
    Move-Item -LiteralPath $temporary -Destination $webZip -Force
    $options = @(
        '/nologo', '/utf8output', '/codepage:65001', '/optimize+', '/platform:x64', '/warnaserror+',
        '/win32manifest:src\app.manifest', '/resource:src\Main.xaml,HShot.Main.xaml',
        '/resource:src\HShot.ico,HShot.ico', '/resource:build\HShot-Web.zip,HShot.Web.zip',
        "/r:$framework\WPF\UIAutomationClient.dll", "/r:$framework\WPF\UIAutomationTypes.dll",
        "/r:$framework\System.IO.Compression.dll", "/r:$framework\System.IO.Compression.FileSystem.dll",
        "/r:$framework\System.Net.Http.dll", "/r:$framework\System.Web.Extensions.dll",
        "/r:$framework\System.Runtime.dll", "/r:$framework\System.Runtime.WindowsRuntime.dll",
        "/r:$framework\WPF\WindowsBase.dll", "/r:$framework\WPF\PresentationCore.dll",
        "/r:$framework\WPF\PresentationFramework.dll", "/r:$framework\System.Xaml.dll",
        "/r:$framework\System.Drawing.dll", "/r:$framework\System.Windows.Forms.dll", "/r:$WindowsMetadata"
    )
    $sources = @(Get-ChildItem -Path 'src\*.cs' -File | Sort-Object Name | ForEach-Object { $_.FullName })
    & $compiler @options /target:winexe /out:build\HShot.exe /win32icon:src\HShot.ico @sources
    if ($LASTEXITCODE -ne 0) { throw 'HShot build failed.' }
    $manifest = Get-Content -LiteralPath 'extension\manifest.json' -Raw -Encoding UTF8 | ConvertFrom-Json
    $version = [Reflection.AssemblyName]::GetAssemblyName("$PSScriptRoot\build\HShot.exe").Version.ToString(3)
    if ($manifest.version -ne $version) { throw 'Desktop and web extension versions must match.' }
    $checksums = foreach ($file in @('HShot.exe', 'HShot-Web.zip')) {
        $sha = (Get-FileHash -Algorithm SHA256 -LiteralPath "build\$file").Hash.ToLowerInvariant()
        "$sha  $file"
    }
    Set-Content -LiteralPath 'build\SHA256SUMS.txt' -Value $checksums -Encoding Ascii
    Write-Output "Ready: $PSScriptRoot\build\HShot.exe  v$version"

    if ($Test) {
        $checks = @(Get-ChildItem -Path 'tests\*.cs' -File | Sort-Object Name | ForEach-Object { $_.FullName })
        & $compiler @options /target:exe /out:build\HShot.Tests.exe /main:HShot.Tests @sources @checks
        if ($LASTEXITCODE -ne 0) { throw 'Test build failed.' }
        & '.\build\HShot.Tests.exe'
        if ($LASTEXITCODE -ne 0) { throw 'HShot tests failed.' }
    }
}
finally { Pop-Location }
