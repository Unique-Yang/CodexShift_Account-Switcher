[CmdletBinding()]
param([switch]$Test)
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    function Assert-SetupHash([string]$path,[string]$expected) {
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $expected) {throw "Checksum mismatch for $path"}
    }
    function Get-SetupFile([string]$url,[string]$file) {
        if (Test-Path -LiteralPath $file -PathType Leaf) {return}
        Invoke-WebRequest -Uri $url -UseBasicParsing -OutFile "$file.tmp"
        Move-Item -LiteralPath "$file.tmp" -Destination $file
    }
    $tools=Join-Path $PWD.Path 'artifacts\tools'
    $out=Join-Path $PWD.Path 'artifacts\app'
    foreach ($dir in $tools,$out,'dist') {New-Item -ItemType Directory -Path $dir -Force | Out-Null}
    Get-SetupFile 'https://github.com/wixtoolset/wix3/releases/download/wix3141rtm/wix314-binaries.zip' "$tools\wix314-binaries.zip"
    Assert-SetupHash "$tools\wix314-binaries.zip" '6AC824E1642D6F7277D0ED7EA09411A508F6116BA6FAE0AA5F2C7DAA2FF43D31'
    if (!(Test-Path -LiteralPath "$tools\wix\light.exe")) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::ExtractToDirectory("$tools\wix314-binaries.zip","$tools\wix")
    }
    Get-SetupFile 'https://registry.npmjs.org/@loongphy/codex-auth-win32-x64/-/codex-auth-win32-x64-0.4.1.tgz' "$tools\auth.tgz"
    $sha=[Security.Cryptography.SHA512]::Create()
    try {
        if ([Convert]::ToBase64String($sha.ComputeHash([IO.File]::ReadAllBytes("$tools\auth.tgz"))) -cne
            '35Rkn9KzR026K5fzkSik3otJ6Py68p3I03fODl6VDvYI0V2aJcxHWXMCEfvRLjdvonNgnrXKKJXA7F02cJysAQ==') {
            throw 'codex-auth archive integrity check failed'
        }
    } finally { $sha.Dispose() }
    & tar.exe -xzf "$tools\auth.tgz" -C $tools package/bin/codex-auth.exe package/LICENSE
    if ($LASTEXITCODE) {throw 'Extraction failed'}
    Assert-SetupHash "$tools\package\bin\codex-auth.exe" 'F9D04BBDEF75E3A79317628BC7D5C68CD9E977A88A49DA55EF659AA300ACB64E'
    Assert-SetupHash "$tools\package\LICENSE" '933EB1B3528922B9962630903646458AE80205EBFB580EDC7B157F37B1EC4A3A'
    & .\Build.ps1 -Packaged -Test:$Test
    $intro=[IO.File]::ReadAllText("$PSScriptRoot\Introduction.txt")
    $licenses=$intro.Trim()+"`n`n"+[IO.File]::ReadAllText("$PWD\LICENSE")+"`n`ncodex-auth 0.4.1`n"+[IO.File]::ReadAllText("$tools\package\LICENSE")
    $body=$licenses.Replace('\','\\').Replace('{','\{').Replace('}','\}').Replace("`r",'').Replace("`n",'\par ')
    $body=[regex]::Replace($body,'[^\x00-\x7f]',{param($m) '\u'+[BitConverter]::ToInt16([BitConverter]::GetBytes([char]$m.Value),0)+'?'})
    [IO.File]::WriteAllText("$out\License.rtf",'{\rtf1\ansi\ansicpg936\deff0{\fonttbl{\f0\fnil\fcharset134 Microsoft YaHei;}}\uc1\fs19\f0 '+$body+'}',[Text.Encoding]::ASCII)
    $output="dist\CodexShift-1.0.0-x64.msi"
    $ext=@('-ext',"$tools\wix\WixUIExtension.dll",'-ext',"$tools\wix\WixUtilExtension.dll",'-ext',"$tools\wix\WixNetFxExtension.dll")
    & "$tools\wix\candle.exe" -nologo -arch x64 @ext -out "$out\Setup.wixobj" installer\Setup.wxs
    if ($LASTEXITCODE) {throw 'WiX compilation failed'}
    & "$tools\wix\light.exe" -nologo -cultures:zh-cn @ext -spdb -out $output "$out\Setup.wixobj"
    if ($LASTEXITCODE) {throw 'MSI linking failed'}
    Get-FileHash -LiteralPath $output -Algorithm SHA256 | Format-List
} finally { Pop-Location }
