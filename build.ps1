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
    $options = @(
        '/nologo', '/utf8output', '/codepage:65001', '/optimize+', '/platform:x64', '/warnaserror+',
        '/win32manifest:src\app.manifest', '/resource:src\Main.xaml,HShot.Main.xaml',
        "/r:$framework\System.Runtime.dll", "/r:$framework\System.Runtime.WindowsRuntime.dll",
        "/r:$framework\WPF\WindowsBase.dll", "/r:$framework\WPF\PresentationCore.dll",
        "/r:$framework\WPF\PresentationFramework.dll", "/r:$framework\System.Xaml.dll",
        "/r:$framework\System.Drawing.dll", "/r:$framework\System.Windows.Forms.dll", "/r:$WindowsMetadata"
    )
    $sources = @(Get-ChildItem -Path 'src\*.cs' -File | Sort-Object Name | ForEach-Object { $_.FullName })
    & $compiler @options /target:winexe /out:build\HShot.exe /win32icon:src\HShot.ico @sources
    if ($LASTEXITCODE -ne 0) { throw 'HShot build failed.' }
    Write-Output "Ready: $PSScriptRoot\build\HShot.exe"

    if ($Test) {
        $checks = @(Get-ChildItem -Path 'tests\*.cs' -File | Sort-Object Name | ForEach-Object { $_.FullName })
        & $compiler @options /target:exe /out:build\HShot.Tests.exe /main:HShot.Tests @sources @checks
        if ($LASTEXITCODE -ne 0) { throw 'Test build failed.' }
        & '.\build\HShot.Tests.exe'
        if ($LASTEXITCODE -ne 0) { throw 'HShot tests failed.' }
    }
}
finally { Pop-Location }
