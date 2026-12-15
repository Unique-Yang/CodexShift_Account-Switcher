[CmdletBinding()]
param([switch]$Test,[switch]$CheckLocal,[switch]$Packaged)
$ErrorActionPreference='Stop'
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw 'The 64-bit .NET Framework C# compiler is missing. Install .NET Framework 4.8 on Windows x64.'
}
Push-Location $PSScriptRoot
try {
    $options=@('/nologo','/codepage:65001','/target:exe','/platform:x64','/optimize+','/r:System.Web.Extensions.dll')
    $output='Switcher.exe'
    if ($Packaged) {
        $options+='/define:PACKAGED'
        [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot 'artifacts\app')) | Out-Null
        $output='artifacts\app\Switcher.exe'
    }
    $wpf=Join-Path (Split-Path $compiler) 'WPF'
    foreach($dll in 'WindowsBase','PresentationCore','PresentationFramework','UIAutomationClient','UIAutomationTypes') { $options+="/r:$wpf\$dll.dll" }
    $options+=@('/r:System.Xaml.dll','/win32manifest:src\app.manifest','/resource:src\Window.xaml,Switcher.Window.xaml')
    if (!(Test-Path -LiteralPath 'src\Switcher.ico') -or (Get-Item tests\Icon.cs).LastWriteTime -gt (Get-Item src\Switcher.ico).LastWriteTime) {
        & $compiler @options /main:Switcher.IconBuilder /out:tests\Icon.exe tests\Icon.cs
        if ($LASTEXITCODE) { throw 'Icon compilation failed' }
        & .\tests\Icon.exe
        if ($LASTEXITCODE) { throw 'Icon build failed' }
    }
    $options+='/win32icon:src\Switcher.ico'
    if ($Test -or $CheckLocal) {
        & $compiler @options /main:Switcher.Checks /out:tests\Checks.exe src\*.cs tests\Checks.cs
        if ($LASTEXITCODE) { throw 'Test compilation failed' }
        if ($Test) {
            & .\tests\Checks.exe
            if ($LASTEXITCODE) { throw 'Test failed' }
        }
        if ($CheckLocal) {
            & .\tests\Checks.exe --local
            if ($LASTEXITCODE) { throw 'Local check failed' }
        }
    }
    $options[2]='/target:winexe'
    & $compiler @options "/out:$output" src\*.cs
    if ($LASTEXITCODE) { throw 'Build failed' }
} finally { Pop-Location }
