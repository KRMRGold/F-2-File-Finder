param(
    [Parameter(Mandatory)][string]$PublishDirectory,
    [Parameter(Mandatory)][string]$MakeNsis,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$BuildDirectory = (Join-Path $PSScriptRoot '..\src\F2.App\bin\Release\net10.0-windows10.0.19041.0\win-x64'),
    [string]$AssetsFile = (Join-Path $PSScriptRoot '..\src\F2.App\obj\project.assets.json'),
    [switch]$ForDistribution,
    [string]$EndUserTermsFile
)

$ErrorActionPreference = 'Stop'
$payload = (Resolve-Path -LiteralPath $PublishDirectory).Path
$compiler = (Resolve-Path -LiteralPath $MakeNsis).Path
$noticeSource = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\THIRD_PARTY_NOTICES.md')).Path
if ($ForDistribution -and [string]::IsNullOrWhiteSpace($EndUserTermsFile)) {
    throw 'Distribution candidate requires a reviewed end-user terms text file. See THIRD_PARTY_NOTICES.md.'
}
if (!$ForDistribution -and $EndUserTermsFile) {
    throw '-EndUserTermsFile requires -ForDistribution. Local setup does not display release terms.'
}
$termsDestination = Join-Path $payload 'END_USER_TERMS.txt'
if ($ForDistribution) {
    $termsSource = Get-Item -LiteralPath $EndUserTermsFile
    if ($termsSource.PSIsContainer -or $termsSource.Extension -ne '.txt' -or
        ($termsSource.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Provide a regular reviewed .txt end-user terms file.'
    }
    $termsText = [IO.File]::ReadAllText($termsSource.FullName, [Text.UTF8Encoding]::new($false, $true))
    if ([string]::IsNullOrWhiteSpace($termsText) -or $termsText.Contains([char]0)) {
        throw 'End-user terms must be nonempty text.'
    }
} elseif (Test-Path -LiteralPath $termsDestination) {
    throw 'Local candidate payload contains release terms from a previous build. Publish to a clean directory.'
}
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
$setupName = if ($ForDistribution) { "F-2-$version-x64-Setup.exe" } else { "F-2-$version-x64-Local-Setup.exe" }
$setup = Join-Path $output $setupName
$staging = [IO.Directory]::CreateTempSubdirectory('f2-installer-').FullName
$installManifest = Join-Path $staging 'install.nsh'
$removeManifest = Join-Path $staging 'uninstall.nsh'

try {
    $directories = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $install = [Collections.Generic.List[string]]::new()
    $remove = [Collections.Generic.List[string]]::new()
    $notices = New-Item -ItemType Directory -Path (Join-Path $payload 'ThirdPartyNotices') -Force
    if ($notices.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'ThirdPartyNotices must not be a link.' }
    $projectNotice = Join-Path $notices.FullName 'THIRD_PARTY_NOTICES.md'
    foreach ($generated in @($projectNotice, $termsDestination)) {
        if ((Test-Path -LiteralPath $generated) -and ((Get-Item -LiteralPath $generated).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Generated notice or terms path must not be a link: $generated"
        }
    }
    # Include the repository's consolidated notices, including Markdig's exact license,
    # in addition to the notices discovered in restored NuGet packages.
    Copy-Item -LiteralPath $noticeSource -Destination $projectNotice -Force
    $termsPage = Join-Path $staging 'end-user-terms.txt'
    if ($ForDistribution) {
        # The same UTF-8 BOM text is displayed by NSIS and installed for later reference.
        [IO.File]::WriteAllText($termsPage, $termsText, [Text.UTF8Encoding]::new($true))
        Copy-Item -LiteralPath $termsPage -Destination $termsDestination -Force
    }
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
    $compilerArgs = @('/V3', "/DVERSION=$version", "/DSETUP_PATH=$setup", "/DPAYLOAD_INSTALL=$installManifest", "/DPAYLOAD_REMOVE=$removeManifest")
    if ($ForDistribution) {
        $compilerArgs += "/DEND_USER_TERMS=$termsPage"
    }
    $compilerArgs += (Join-Path $PSScriptRoot 'F2.nsi')
    & $compiler @compilerArgs
    if ($LASTEXITCODE -ne 0) { throw "NSIS failed with exit code $LASTEXITCODE." }
    $hash = Get-FileHash -Algorithm SHA256 -LiteralPath $setup
    $hashLine = "$($hash.Hash.ToLowerInvariant())  $([IO.Path]::GetFileName($setup))"
    [IO.File]::WriteAllText("$setup.sha256", $hashLine + [Environment]::NewLine)
    if ($ForDistribution) {
        Write-Warning 'Distribution candidate only: verify terms, exact payload, notices and Windows install/uninstall before publishing.'
    } else {
        Write-Warning 'Local test installer only; do not distribute. Use -ForDistribution with reviewed end-user terms for a distribution candidate.'
    }
    Get-Item -LiteralPath $setup
}
finally {
    if (Test-Path -LiteralPath $installManifest) { Remove-Item -LiteralPath $installManifest }
    if (Test-Path -LiteralPath $removeManifest) { Remove-Item -LiteralPath $removeManifest }
    if (Test-Path -LiteralPath (Join-Path $staging 'end-user-terms.txt')) { Remove-Item -LiteralPath (Join-Path $staging 'end-user-terms.txt') }
    Remove-Item -LiteralPath $staging
}
