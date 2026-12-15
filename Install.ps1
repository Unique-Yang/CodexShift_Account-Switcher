[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$source=Join-Path $PSScriptRoot 'Switcher.exe'
$tools=Join-Path $env:USERPROFILE '.codex-tools'
$destination=Join-Path $tools 'desktop'
$target=Join-Path $destination 'Switcher.exe'
$desktop=[Environment]::GetFolderPath('DesktopDirectory')
$linkName='CodexShift Portable.lnk'
$linkPath=Join-Path $desktop $linkName
if (!(Test-Path -LiteralPath $source -PathType Leaf)) { throw 'Build Switcher.exe first.' }
foreach ($dir in $tools,$destination) {
    if (Test-Path -LiteralPath $dir) {
        $item=Get-Item -Force -LiteralPath $dir
        if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Installation path must be a regular directory.'
        }
    }
}
$shell=New-Object -ComObject WScript.Shell
$link=$shell.CreateShortcut($linkPath)
$existing=Test-Path -LiteralPath $linkPath
if ($existing -and ($link.TargetPath -ne $target -or $link.Arguments)) { throw 'Desktop shortcut name already in use.' }
$hash=(Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
if (Test-Path -LiteralPath $target) {
    if ((Get-Item -LiteralPath $target).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected file link.' }
    if ((Get-FileHash -LiteralPath $target).Hash -ne $hash) {
        if (!$existing) { throw 'Unexpected executable already installed.' }
        Copy-Item -LiteralPath $source -Destination $target
    }
} else {
    [IO.Directory]::CreateDirectory($destination) | Out-Null
    [IO.File]::Copy($source,$target,$false)
}
if ((Get-FileHash -LiteralPath $target).Hash -ne $hash) { throw 'Copy verification failed.' }
$link.TargetPath=$target
$link.WorkingDirectory=$destination
$link.Arguments=''
$link.IconLocation=$target+',0'
$link.Description='CodexShift Portable'
$link.Save()
$check=$shell.CreateShortcut($linkPath)
if (!(Test-Path -LiteralPath $linkPath) -or $check.TargetPath -ne $target -or $check.Arguments -or $check.WorkingDirectory -ne $destination) {
    throw 'Shortcut validation failed.'
}
[pscustomobject]@{Shortcut=$linkPath; Target=$check.TargetPath; VerifiedSHA256=$hash} | Format-List
