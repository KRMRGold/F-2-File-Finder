param(
    [Parameter(Mandatory)][string]$PublishDirectory,
    [Parameter(Mandatory)][string]$MakeNsis,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$BuildDirectory = (Join-Path $PSScriptRoot '..\src\F2.App\bin\Release\net10.0-windows10.0.19041.0\win-x64'),
    [string]$AssetsFile = (Join-Path $PSScriptRoot '..\src\F2.App\obj\project.assets.json')
)

$ErrorActionPreference = 'Stop'
$payload = (Resolve-Path -LiteralPath $PublishDirectory).Path
$compiler = (Resolve-Path -LiteralPath $MakeNsis).Path
$exe = Get-Item -LiteralPath (Join-Path $payload 'F-2.exe')
$version = $exe.VersionInfo.ProductVersion
if ($version -notmatch '^\d+\.\d+\.\d+$' -or !(Test-Path -LiteralPath (Join-Path $payload 'hostfxr.dll'))) {
    throw 'Use the self-contained F-2 Release publish output with debug symbols and source revision disabled.'
}
# The WinUI tooling generates these files in bin but dotnet publish can omit them.
$built = Join-Path $BuildDirectory 'F-2.dll'
if ((Get-FileHash -LiteralPath $built).Hash -ne (Get-FileHash -LiteralPath (Join-Path $payload 'F-2.dll')).Hash) {
    throw 'Release build and publish output are from different builds.'
}
$resources = Get-ChildItem -LiteralPath $BuildDirectory -File |
    Where-Object { $_.Extension -eq '.xbf' -or $_.Name -eq 'F-2.pri' }
if (!($resources.Name -contains 'App.xbf') -or !($resources.Name -contains 'F-2.pri')) {
    throw 'The Release build is missing its compiled WinUI resources.'
}
foreach ($resource in $resources) {
    Copy-Item -LiteralPath $resource.FullName -Destination $payload -Force
}

$output = (New-Item -Type Directory -Path $OutputDirectory -Force).FullName
$setup = Join-Path $output "F-2-$version-x64-Setup.exe"
$staging = [IO.Directory]::CreateTempSubdirectory('f2-installer-').FullName
$installManifest = Join-Path $staging 'install.nsh'
$removeManifest = Join-Path $staging 'uninstall.nsh'

try {
    $directories = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $install = [Collections.Generic.List[string]]::new()
    $remove = [Collections.Generic.List[string]]::new()
    $notices = New-Item -ItemType Directory -Path (Join-Path $payload 'ThirdPartyNotices') -Force
    $assets = Get-Content -LiteralPath $AssetsFile -Raw | ConvertFrom-Json -AsHashtable
    $packages = @($assets.libraries.Keys | Where-Object { $assets.libraries[$_].type -eq 'package' })
    foreach ($framework in $assets.project.frameworks.Values) {
        $packages += @($framework.downloadDependencies | Where-Object { $_.name -like '*.Runtime.win-x64' } |
            ForEach-Object { "$($_.name)/$($_.version.Trim('[',']').Split(',')[0].Trim())" })
    }
    foreach ($package in ($packages | Sort-Object -Unique)) {
        $relative = $package.ToLowerInvariant().Replace('/', '\')
        $packagePath = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $relative } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
        if (!$packagePath) { throw "Missing restored package $package." }

        $licenseFiles = Get-ChildItem -LiteralPath $packagePath -File |
            Where-Object { $_.Name -match '^(?i)(?:.*(?:license|notice|copyright).*)\.(?:txt|md|rtf|html)$' }
        foreach ($notice in $licenseFiles) {
            $name = $package.Replace('/', '-') + '-' + $notice.Name
            Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path $notices.FullName $name)
        }
    }

    $files = Get-ChildItem -LiteralPath $payload -Recurse -File | Sort-Object FullName
    foreach ($file in $files) {
        $relative = [IO.Path]::GetRelativePath($payload, $file.FullName)
        if ($file.Extension -in '.pdb', '.xml') { continue }
        if ($relative -match '[^a-zA-Z0-9 ._+\\-]' -or $relative -match '(?i)(^|\\)(?:\.git|columns\.json|pinned-folders\.json)(\\|$)' -or
            ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Unexpected file in release payload: $relative"
        }
        $parent = [IO.Path]::GetDirectoryName($relative)
        $target = '$INSTDIR\app'
        if ($parent) { $target += '\' + $parent }
        $install.Add(('SetOutPath "{0}"' -f $target))
        $install.Add(('File "{0}"' -f $file.FullName.Replace('$','$$')))
        $remove.Add(('Delete "$INSTDIR\app\{0}"' -f $relative))
        while ($parent) {
            [void]$directories.Add($parent)
            $parent = [IO.Path]::GetDirectoryName($parent)
        }
    }
    foreach ($directory in ($directories | Sort-Object Length -Descending)) {
        $remove.Add(('RMDir "$INSTDIR\app\{0}"' -f $directory))
    }
    [IO.File]::WriteAllLines($installManifest, $install)
    [IO.File]::WriteAllLines($removeManifest, $remove)
    & $compiler '/V3' "/DVERSION=$version" "/DSETUP_PATH=$setup" "/DPAYLOAD_INSTALL=$installManifest" "/DPAYLOAD_REMOVE=$removeManifest" (Join-Path $PSScriptRoot 'F2.nsi')
    if ($LASTEXITCODE -ne 0) { throw "NSIS failed with exit code $LASTEXITCODE." }
    $hash = Get-FileHash -Algorithm SHA256 -LiteralPath $setup
    $hashLine = "$($hash.Hash.ToLowerInvariant())  $([IO.Path]::GetFileName($setup))"
    [IO.File]::WriteAllText("$setup.sha256", $hashLine + [Environment]::NewLine)
    Get-Item -LiteralPath $setup
}
finally {
    if (Test-Path -LiteralPath $installManifest) { Remove-Item -LiteralPath $installManifest }
    if (Test-Path -LiteralPath $removeManifest) { Remove-Item -LiteralPath $removeManifest }
    Remove-Item -LiteralPath $staging
}
