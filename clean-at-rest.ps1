<#
.SYNOPSIS
    Deletes regenerable build output so a project takes little disk space at rest.

.DESCRIPTION
    The same file works in a .NET repository, an Android / Gradle one, or one holding
    both: drop it in the root (or pass -Path). It looks below the root for
      .NET     project files (.csproj, .fsproj, .vbproj, .wixproj, .sqlproj)
               -> each project's bin\, obj\ and TestResults\
      Gradle   build.gradle(.kts) modules and settings.gradle(.kts) / gradlew roots
               -> each module's build\, .cxx\ and .externalNativeBuild\,
                  each root's build\, .gradle\ and .kotlin\
    stops what holds those files open (the Gradle daemon, the .NET build servers),
    and removes them. All of it is rebuilt by the next build.

    -IncludePublished (alias -IncludeRelease) also removes published and packaged
    output, which a build does not recreate on its own and which may hold the exe you
    run, the package you are about to upload, or the mapping.txt you need to
    deobfuscate crash stack traces:
      .NET     publish\, dist\, artifacts\, AppPackages\, store\layout\, store\out\
      Gradle   each module's release\ (Android Studio's signed APK / bundle output)

    Whatever the switches, a folder is skipped when:
      - git tracks files in it (some repositories commit a bin\ or build\ of scripts);
      - a running program was started from inside it;
      - an installed app package (MSIX/Appx) is registered from inside it.

.EXAMPLE
    .\clean-at-rest.ps1 -WhatIf
    Shows what would be deleted without deleting anything.

.EXAMPLE
    .\clean-at-rest.ps1 -IncludePublished
    Also removes publish\, store\layout\, app\release\ and the other packaged output.

.EXAMPLE
    .\clean-at-rest.ps1 -Path C:\src\SomeOtherProject
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    # empty means this script's folder; $PSScriptRoot is not yet set for defaults in Windows PowerShell
    [string]$Path,
    [Alias('IncludeRelease')]
    [switch]$IncludePublished
)

$ErrorActionPreference = 'Stop'
if (-not $Path) { $Path = $PSScriptRoot }
$root = (Resolve-Path -LiteralPath $Path).Path.TrimEnd('\')

$dotnetExtensions = '.csproj', '.fsproj', '.vbproj', '.wixproj', '.sqlproj'
$gradleBuildFiles = 'build.gradle', 'build.gradle.kts'
$gradleRootFiles = 'settings.gradle', 'settings.gradle.kts', 'gradlew.bat', 'gradlew'
# Never searched for projects: output, dependencies, VCS and IDE state.
$skipDirs = 'bin', 'obj', 'node_modules', '.git', '.vs', '.idea', '.vscode', 'packages',
            'publish', 'dist', 'artifacts', 'AppPackages', 'TestResults',
            'build', '.gradle', '.kotlin', '.cxx', '.externalNativeBuild'

$dotnetBuild = 'bin', 'obj', 'TestResults'
$dotnetPublished = 'publish', 'dist', 'artifacts', 'AppPackages', 'store\layout', 'store\out'
$gradleModuleBuild = 'build', '.cxx', '.externalNativeBuild'
$gradleRootBuild = 'build', '.gradle', '.kotlin'
$gradleModulePublished = 'release'

# One walk of the tree, noting what each folder is, without entering output or dependency trees.
$dotnetDirs = [Collections.Generic.List[string]]::new()
$gradleModules = [Collections.Generic.List[string]]::new()
$gradleRoots = [Collections.Generic.List[string]]::new()
function Find-Projects([string]$dir) {
    $items = Get-ChildItem -LiteralPath $dir -Force -ErrorAction SilentlyContinue
    $files = @($items | Where-Object { -not $_.PSIsContainer } | ForEach-Object { $_.Name })
    if ($files | Where-Object { $dotnetExtensions -contains [IO.Path]::GetExtension($_).ToLowerInvariant() }) { $dotnetDirs.Add($dir) }
    if ($files | Where-Object { $gradleBuildFiles -contains $_ }) { $gradleModules.Add($dir) }
    if ($files | Where-Object { $gradleRootFiles -contains $_ }) { $gradleRoots.Add($dir) }
    foreach ($sub in $items | Where-Object { $_.PSIsContainer -and $skipDirs -notcontains $_.Name }) {
        # a junction or symlink could lead outside the tree, or round in a loop
        if ($sub.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
        Find-Projects $sub.FullName
    }
}

function Get-FolderBytes([string]$dir) {
    $sum = (Get-ChildItem -LiteralPath $dir -Recurse -Force -File -ErrorAction SilentlyContinue |
        Measure-Object Length -Sum).Sum
    if ($sum) { $sum } else { 0 }
}

function Get-Relative([string]$full) {
    if ($full.Length -gt $root.Length) { $full.Substring($root.Length + 1) } else { '.' }
}

function Test-Inside([string]$child, [string]$dir) {
    $child -and $child.StartsWith($dir.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)
}

function Join-Each([string[]]$bases, [string[]]$names) {
    foreach ($b in $bases) { foreach ($n in $names) { Join-Path $b $n } }
}

Find-Projects $root
if (-not $dotnetDirs.Count -and -not $gradleModules.Count -and -not $gradleRoots.Count) {
    Write-Host "No .NET or Gradle projects under $root."
    return
}
$kinds = @()
if ($dotnetDirs.Count) { $kinds += ".NET ($($dotnetDirs.Count) project$(if ($dotnetDirs.Count -ne 1) { 's' }))" }
if ($gradleModules.Count -or $gradleRoots.Count) { $kinds += "Gradle ($($gradleModules.Count) module$(if ($gradleModules.Count -ne 1) { 's' }))" }
Write-Host "Found $($kinds -join ' and ') under $root"

$candidates = @()
if ($dotnetDirs.Count) {
    # the root too: a solution folder often holds publish\ or artifacts\ for all its projects
    $dotnetBases = @($root) + $dotnetDirs | Sort-Object -Unique
    $candidates += Join-Each $dotnetBases $dotnetBuild
    if ($IncludePublished) { $candidates += Join-Each $dotnetBases $dotnetPublished }
}
$candidates += Join-Each $gradleModules $gradleModuleBuild
$candidates += Join-Each $gradleRoots $gradleRootBuild
if ($IncludePublished) { $candidates += Join-Each $gradleModules $gradleModulePublished }
$candidates = $candidates | Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Sort-Object -Unique

# What must not be deleted out from under a user: tracked files, running programs, installed packages.
$hasGit = [bool](Get-Command git -ErrorAction SilentlyContinue)
$running = @(Get-Process -ErrorAction SilentlyContinue | ForEach-Object {
    try { if ($_.Path) { [pscustomobject]@{ Name = $_.ProcessName; Path = $_.Path } } } catch { }
})
$packages = @()
if ($candidates | Where-Object { $_ -match '\\(store\\layout|AppPackages|publish|dist|artifacts)$' }) {
    # Asked of Windows PowerShell: the Appx module does not load in PowerShell 7 on Windows 10.
    try {
        $packages = @(& powershell.exe -NoProfile -NonInteractive -Command `
            "Get-AppxPackage | Where-Object InstallLocation | ForEach-Object { `$_.Name + '|' + `$_.InstallLocation }" 2>$null |
            ForEach-Object { $n, $l = $_ -split '\|', 2; [pscustomobject]@{ Name = $n; Path = $l } })
    } catch { }
}

$targets = @(foreach ($dir in $candidates) {
    $rel = Get-Relative $dir
    if ($hasGit) {
        # Asked where the folder is, of whichever repository holds it: the root may sit above
        # several repositories, or not be one at all. Outside any repository git says nothing.
        $tracked = & git -C (Split-Path $dir) ls-files -- (Split-Path $dir -Leaf) 2>$null | Select-Object -First 1
        if ($tracked) { Write-Warning "Keeping ${rel}: git tracks files in it ($tracked)."; continue }
    }
    $proc = $running | Where-Object { Test-Inside $_.Path $dir } | Select-Object -First 1
    if ($proc) { Write-Warning "Keeping ${rel}: $($proc.Name) is running from it. Close it to clean this folder."; continue }
    $pkg = $packages | Where-Object { $_.Path -ieq $dir -or (Test-Inside $_.Path $dir) } | Select-Object -First 1
    if ($pkg) { Write-Warning "Keeping ${rel}: $($pkg.Name) is installed from it (Get-AppxPackage $($pkg.Name) | Remove-AppxPackage)."; continue }
    $dir
})

if (-not $targets) {
    Write-Host 'Nothing to clean.'
    return
}

# The Gradle daemon locks files under build\ and .gradle\; MSBuild node reuse and the Roslyn
# compiler server keep files under obj\ open.
foreach ($gradleRoot in $gradleRoots) {
    $wrapper = Join-Path $gradleRoot 'gradlew.bat'
    if (-not (Test-Path -LiteralPath $wrapper)) { continue }
    if ($PSCmdlet.ShouldProcess("Gradle daemon ($(Get-Relative $gradleRoot))", 'Stop')) {
        Push-Location -LiteralPath $gradleRoot
        try { & $wrapper --stop --quiet 2>$null | Out-Null } catch { } finally { Pop-Location }
    }
}
if ($dotnetDirs.Count -and (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    if ($PSCmdlet.ShouldProcess('.NET build servers', 'Shut down')) {
        & dotnet build-server shutdown 2>$null | Out-Null
    }
}

$freed = 0
$failed = @()
foreach ($dir in $targets) {
    $rel = Get-Relative $dir
    $bytes = Get-FolderBytes $dir
    if ($PSCmdlet.ShouldProcess("$rel ($([math]::Round($bytes / 1MB, 1)) MB)", 'Delete')) {
        try {
            Remove-Item -LiteralPath $dir -Recurse -Force
            $freed += $bytes
            Write-Host ("Removed {0,-36} {1,8:N1} MB" -f $rel, ($bytes / 1MB))
        } catch {
            $failed += $rel
            Write-Warning "Could not fully remove ${rel}: $($_.Exception.Message)"
        }
    }
}

if (-not $WhatIfPreference) {
    Write-Host ("Freed {0:N2} GB" -f ($freed / 1GB))
}
if ($failed) {
    Write-Warning 'Some folders are in use. Close your IDE (Android Studio, Visual Studio, Rider, VS Code) and any app started from them, then run this script again.'
    exit 1
}
