[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Version,

    [Parameter(Mandatory)]
    [string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

if ($Version -notmatch '\Av?([1-9][0-9]{0,4}|0)\.([1-9][0-9]{0,4}|0)\.([1-9][0-9]{0,4}|0)\z') {
    throw 'Use a version such as 1.2.3 or v1.2.3.'
}
$major, $minor, $patch = [int]$Matches[1], [int]$Matches[2], [int]$Matches[3]
if ($major -notin 1..65535 -or $minor -gt 65535 -or $patch -gt 65535) {
    throw 'MSIX requires a major version of 1–65535 and minor and patch versions of 0–65535.'
}
$appVersion = "$major.$minor.$patch"

$sdkBin = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/bin'
$makeAppx = Get-ChildItem (Join-Path $sdkBin '10.*/x64/makeappx.exe') -File |
    Sort-Object { [version]$_.Directory.Parent.Name } -Descending |
    Select-Object -First 1
if (-not $makeAppx) { throw 'MakeAppx.exe was not found in the Windows SDK.' }

$repoRoot = Split-Path $PSScriptRoot -Parent
$output = New-Item -ItemType Directory -Force -Path $OutputDirectory
$staging = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "TinyExplorer-$([guid]::NewGuid())")
$publish = Join-Path $staging.FullName 'publish'
$fileName = "TinyExplorer-$appVersion-win-x64"

try {
    dotnet publish (Join-Path $repoRoot 'src/TinyExplorer.csproj') -c Release -r win-x64 --self-contained `
        -p:Version=$appVersion -p:DebugType=None -o $publish

    [IO.Compression.ZipFile]::CreateFromDirectory($publish, (Join-Path $staging.FullName "$fileName.zip"))

    $manifest = [xml](Get-Content (Join-Path $PSScriptRoot 'AppxManifest.xml') -Raw)
    $manifest.Package.Identity.SetAttribute('Version', "$appVersion.0")
    $manifest.Save((Join-Path $publish 'AppxManifest.xml'))

    Add-Type -AssemblyName System.Drawing
    $assets = New-Item -ItemType Directory -Path (Join-Path $publish 'Assets')
    $icon = [Drawing.Image]::FromFile((Join-Path $repoRoot 'src/Assets/TinyExplorer.png'))
    try {
        foreach ($logo in @{ StoreLogo = 50; Square44x44Logo = 44; Square150x150Logo = 150 }.GetEnumerator()) {
            $size = $logo.Value
            $bitmap = [Drawing.Bitmap]::new($icon, $size, $size)
            try {
                $bitmap.Save((Join-Path $assets.FullName "$($logo.Key).png"), [Drawing.Imaging.ImageFormat]::Png)
            }
            finally {
                $bitmap.Dispose()
            }
        }
    }
    finally {
        $icon.Dispose()
    }

    & $makeAppx.FullName pack /d $publish /p (Join-Path $staging.FullName "$fileName.msix")
    foreach ($extension in 'zip', 'msix') {
        Copy-Item (Join-Path $staging.FullName "$fileName.$extension") -Destination $output.FullName -Force
    }
}
finally {
    Remove-Item -LiteralPath $staging.FullName -Recurse -Force
}
