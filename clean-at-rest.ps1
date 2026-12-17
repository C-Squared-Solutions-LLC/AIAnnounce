<#
.SYNOPSIS
    Deletes the regenerable build output of the .NET and / or Android (Gradle) project this
    script sits in, so the project takes little disk space at rest.

.DESCRIPTION
    Drop it in a project's root (or pass -Path). The same file works in a .NET repository,
    an Android / Gradle one, or one holding both. One quick pass over the project finds
      .NET     project files (.csproj, .fsproj, .vbproj, .wixproj, .sqlproj) and solutions
               -> each project's bin\, obj\ and TestResults\
      Gradle   build.gradle(.kts) modules and settings.gradle(.kts) / gradlew roots
               -> each module's build\, .cxx\ and .externalNativeBuild\,
                  each root's build\, .gradle\ and .kotlin\
    anywhere below the root. The scan never enters output or dependency trees (node_modules,
    .git, bin, obj, build, .gradle and the like), so it stays quick. It then stops what holds
    those files open (the Gradle daemon, once per Gradle version; the .NET build servers)
    and deletes them.

    What you build to keep is never deleted. Inside those folders these stay where they are,
    and only what is around them goes:
      - app packages: .apk, .aab, .msix, .msixbundle, .appx, .appxbundle, .msi
        (not Gradle's working copies under intermediates\ or tmp\);
      - Gradle's build\outputs\apk, bundle, mapping and native-debug-symbols
        (mapping.txt and the symbols are what make release crash reports readable);
      - publish\ folders inside bin\ (dotnet publish's default output);
      - exes in bin\ that run on their own (no same-name .dll beside them). An exe next to its
        .dll is a framework-dependent build that cannot start without the rest of the folder,
        so it goes with it, as does the apphost.exe template under obj\;
      - SQLite databases (.db, .sqlite, .sqlite3, .db3, with their -wal / -shm / -journal
        files), anywhere;
      - .json files in bin\ (settings and data an app keeps beside its exe), except the ones
        the build writes itself (*.deps.json, *.runtimeconfig.json, staticwebassets). The
        .json in obj\ and Gradle's build\ is the build's own bookkeeping and goes;
      - other files in bin\ written after the build there (saves, settings, logs an app keeps
        beside its exe). They are listed, so you can move them somewhere better.

    Run in a project, it cleans that project however recently it changed. -OlderThanDays 14
    instead leaves it alone if its source changed in the last 14 days.

    A git repository nested inside this one is another project and is left alone; run from a
    folder that only groups repositories (no repository itself), it cleans each of them.
    recursive-clean-at-rest.ps1 is the same script for a whole tree of projects.

    -IncludePublished (alias -IncludeRelease) also removes published and packaged output,
    which a build does not recreate on its own and which may hold the exe you run, the
    package you are about to upload, or the mapping.txt you need to deobfuscate crash stack
    traces (the packages listed above inside them are still kept):
      .NET     publish\, dist\, artifacts\, AppPackages\, store\layout\, store\out\
      Gradle   each module's release\ (Android Studio's signed APK / bundle output)

    -IncludeCaches also clears the shared download caches every project uses: NuGet's (with
    dotnet nuget locals all --clear) and Gradle's (~\.gradle\caches, once every Gradle daemon
    is stopped, as Gradle documents). They fill again on the next build, which then needs the
    network and takes longer.

    Git worktrees (a checkout whose .git is a file pointing into another repository's
    worktrees, such as .claude\worktrees\*) are skipped: another session may be building in
    one. -IncludeWorktrees cleans them too.

    Whatever the switches, a folder is skipped when:
      - git tracks files in it (some repositories commit a bin\ or build\ of scripts);
      - a running program was started from inside it;
      - an installed app package (MSIX/Appx) is registered from inside it.

    Each real run (not -WhatIf) is appended to a log: what was removed, kept and skipped.
    It goes to %LOCALAPPDATA%\clean-at-rest\clean-at-rest.log unless -LogPath says otherwise,
    so no log file appears inside a repository.

.EXAMPLE
    .\clean-at-rest.ps1 -WhatIf
    Lists what would be deleted and kept, deleting nothing.

.EXAMPLE
    .\clean-at-rest.ps1 -IncludePublished
    Also removes publish\, store\layout\ and app\release\.

.EXAMPLE
    .\clean-at-rest.ps1 -IncludeCaches
    Also clears the NuGet and Gradle download caches.

.EXAMPLE
    .\clean-at-rest.ps1 -Path D:\src -Exclude archive, vendor
    Cleans the project in D:\src except folders named archive or vendor.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    # empty means this script's folder; $PSScriptRoot is not yet set for defaults in Windows PowerShell
    [string]$Path,
    # a project whose source changed this recently is left alone; 0 cleans every project.
    # Unset: 14 days here, 0 in clean-at-rest.ps1 (run in a project, it is meant for that one).
    [ValidateRange(-1, 36500)]
    [int]$OlderThanDays = -1,
    [Alias('IncludeRelease')]
    [switch]$IncludePublished,
    [switch]$IncludeCaches,
    [switch]$IncludeWorktrees,
    # more folder names never to enter, on top of the built-in list
    [string[]]$Exclude = @(),
    [string]$LogPath
)

# The one line that differs between recursive-clean-at-rest.ps1 ('recursive': every project at or
# below the root, leaving recently changed ones alone) and clean-at-rest.ps1 ('project': the
# project it sits in, whenever asked, leaving repositories nested inside it alone).
$Mode = 'project'

$ErrorActionPreference = 'Stop'
$defaultDays = if ($Mode -eq 'recursive') { 14 } else { 0 }
if ($OlderThanDays -lt 0) { $OlderThanDays = $defaultDays }
if (-not $Path) { $Path = $PSScriptRoot }
$root = (Resolve-Path -LiteralPath $Path).Path.TrimEnd('\')
if (-not $LogPath) { $LogPath = Join-Path $env:LOCALAPPDATA 'clean-at-rest\clean-at-rest.log' }
$started = [Diagnostics.Stopwatch]::StartNew()
$now = [DateTime]::UtcNow

function New-NameSet([string[]]$names) {
    $set = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($n in $names) { if ($n) { [void]$set.Add($n) } }
    , $set
}

$dotnetExtensions = New-NameSet '.csproj', '.fsproj', '.vbproj', '.wixproj', '.sqlproj'
$solutionExtensions = New-NameSet '.sln', '.slnx', '.slnf'
$gradleBuildFiles = New-NameSet 'build.gradle', 'build.gradle.kts'
$gradleRootFiles = New-NameSet 'settings.gradle', 'settings.gradle.kts', 'gradlew.bat', 'gradlew'
# Never entered: build output, dependencies, VCS and IDE state, caches of other ecosystems.
$skipDirs = New-NameSet (@(
    'bin', 'obj', 'TestResults', 'publish', 'dist', 'artifacts', 'AppPackages',
    'build', '.gradle', '.kotlin', '.cxx', '.externalNativeBuild',
    '.git', '.vs', '.idea', '.vscode', '.svn', '.hg',
    'node_modules', 'packages', '.nuget', 'bower_components', 'Pods', 'DerivedData',
    'venv', '.venv', '__pycache__', '.tox', 'target', '.cargo', '.dart_tool', '.pub-cache',
    '$RECYCLE.BIN', 'System Volume Information'
) + $Exclude)

$dotnetBuild = 'bin', 'obj', 'TestResults'
$dotnetPublished = 'publish', 'dist', 'artifacts', 'AppPackages', 'store\layout', 'store\out'
$gradleModuleBuild = 'build', '.cxx', '.externalNativeBuild'
$gradleRootBuild = 'build', '.gradle', '.kotlin'
$gradleModulePublished = 'release'

# What is kept inside a folder being cleaned (see the description).
$packageExtensions = New-NameSet '.apk', '.aab', '.msix', '.msixbundle', '.appx', '.appxbundle', '.msi'
$scratchSegments = New-NameSet 'intermediates', 'tmp'
$gradleKeepDirs = New-NameSet 'outputs\apk', 'outputs\bundle', 'outputs\mapping', 'outputs\native-debug-symbols'
$runtimeHelpers = New-NameSet 'apphost.exe', 'createdump.exe', 'singlefilehost.exe'
$buildProductExtensions = New-NameSet '.dll', '.exe', '.pdb'
# SQLite databases are never deleted, wherever they are, nor the journals that complete them.
$sqliteExtensions = New-NameSet '.db', '.sqlite', '.sqlite3', '.db3', '.s3db', '.sl3'
$sqliteCompanion = '\.(db|sqlite|sqlite3|db3|s3db|sl3)-(wal|shm|journal)$'
# The .json a .NET build writes into bin\ itself; any other .json there is settings or data.
$buildJson = '\.(deps|runtimeconfig|runtimeconfig\.dev)\.json$|^staticwebassets\.|\.staticwebassets\.'
# A file this much newer than the newest build product beside it was written by the app, not the build.
$dataSlack = [TimeSpan]::FromMinutes(2)

# ---- log ----------------------------------------------------------------------------------------
$log = New-Object 'System.Collections.Generic.List[string]'
function Write-Log([string]$line) { $log.Add($line) }
function Save-Log {
    if ($WhatIfPreference -or -not $log.Count) { return }
    try {
        $dir = Split-Path $LogPath
        if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
        [IO.File]::AppendAllText($LogPath, (($log -join [Environment]::NewLine) + [Environment]::NewLine + [Environment]::NewLine))
    } catch { Write-Warning "Could not write the log to ${LogPath}: $($_.Exception.Message)" }
}
$switches = @()
if ($OlderThanDays -ne $defaultDays) { $switches += "-OlderThanDays $OlderThanDays" }
if ($IncludePublished) { $switches += '-IncludePublished' }
if ($IncludeCaches) { $switches += '-IncludeCaches' }
if ($IncludeWorktrees) { $switches += '-IncludeWorktrees' }
if ($Exclude) { $switches += "-Exclude $($Exclude -join ',')" }
Write-Log ("==== {0:yyyy-MM-dd HH:mm:ss}  {1}  ({2})  {3}" -f (Get-Date), $root, $MyInvocation.MyCommand.Name, ($switches -join ' '))

# ---- helpers ----------------------------------------------------------------------------------
function Get-Relative([string]$full) {
    if ($full.Length -gt $root.Length) { $full.Substring($root.Length + 1) } else { '.' }
}

function Test-Inside([string]$child, [string]$dir) {
    $child -and $child.StartsWith($dir.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)
}

# The project a folder belongs to: its repository, else the top folder below the root holding it,
# so a solution outside git is one project rather than one per .csproj.
function Get-Owner([string]$dir, [string]$repo) {
    if ($repo) { return $repo }
    if ($dir.Length -le $root.Length) { return $root }
    Join-Path $root ($dir.Substring($root.Length + 1).Split('\')[0])
}

# A worktree's .git is a file: "gitdir: <repo>\.git\worktrees\<name>". A submodule's is one too,
# but points into .git\modules; that is an ordinary checkout and is cleaned.
function Test-Worktree([IO.FileInfo]$gitFile) {
    try {
        $line = [IO.File]::ReadAllLines($gitFile.FullName) | Select-Object -First 1
        return $line -match '^gitdir:.*[\\/]worktrees[\\/]'
    } catch { return $false }
}

function Get-FolderBytes([string]$dir) {
    $sum = 0L
    $pending = New-Object 'System.Collections.Generic.Stack[IO.DirectoryInfo]'
    $pending.Push([IO.DirectoryInfo]$dir)
    while ($pending.Count) {
        $d = $pending.Pop()
        try { $items = $d.GetFileSystemInfos() } catch { continue }
        foreach ($i in $items) {
            if ($i -is [IO.FileInfo]) { $sum += $i.Length }
            elseif (-not ($i.Attributes -band [IO.FileAttributes]::ReparsePoint)) { $pending.Push($i) }
        }
    }
    $sum
}

function Format-Age([DateTime]$utc) {
    $span = $now - $utc
    if ($span.TotalHours -lt 1) { return 'within the hour' }
    if ($span.TotalDays -lt 1) { return "$([int]$span.TotalHours) h ago" }
    "$([int]$span.TotalDays) days ago"
}

# The repository holding the root, if it starts above it.
$rootRepo = $null
for ($d = [IO.DirectoryInfo]$root; $d; $d = $d.Parent) {
    if (Test-Path -LiteralPath (Join-Path $d.FullName '.git')) { $rootRepo = $d.FullName; break }
}

# ---- scan ------------------------------------------------------------------------------------
# Folders found, each with the repository it belongs to (or $null outside any), and for each
# project the newest source file seen: the scan never enters output folders, so a build does not
# count as a change.
$found = New-Object 'System.Collections.Generic.List[object]'
$worktreesSkipped = New-Object 'System.Collections.Generic.List[string]'
$nestedSkipped = New-Object 'System.Collections.Generic.List[string]'
$lastChange = @{}
$stack = New-Object 'System.Collections.Generic.Stack[object]'
$stack.Push(@([IO.DirectoryInfo]$root, $rootRepo))
$scanned = 0
while ($stack.Count) {
    $item = $stack.Pop()
    $dir = $item[0]; $repo = $item[1]
    try { $entries = $dir.GetFileSystemInfos() } catch { continue }  # access denied, gone meanwhile
    $scanned++

    $isDotnet = $false; $isSolution = $false; $isModule = $false; $isGradleRoot = $false
    $gitEntry = $null
    $newest = [DateTime]::MinValue
    $subs = New-Object 'System.Collections.Generic.List[IO.DirectoryInfo]'
    foreach ($e in $entries) {
        if ($e.Name -eq '.git') { $gitEntry = $e; continue }
        if ($e -is [IO.DirectoryInfo]) {
            if ($skipDirs.Contains($e.Name)) { continue }
            # a junction or symlink could lead outside the tree, or round in a loop
            if ($e.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
            $subs.Add($e)
        } else {
            $ext = $e.Extension
            if ($dotnetExtensions.Contains($ext)) { $isDotnet = $true }
            elseif ($solutionExtensions.Contains($ext)) { $isSolution = $true }
            elseif ($gradleBuildFiles.Contains($e.Name)) { $isModule = $true }
            if ($gradleRootFiles.Contains($e.Name)) { $isGradleRoot = $true }
            $t = $e.LastWriteTimeUtc
            if ($t -gt $newest -and $t -le $now.AddMinutes(5)) { $newest = $t }  # ignore clocks in the future
        }
    }

    if ($gitEntry) {
        $isRootItself = $dir.FullName.TrimEnd('\') -ieq $root
        if (-not $isRootItself -and -not $IncludeWorktrees -and $gitEntry -is [IO.FileInfo] -and (Test-Worktree $gitEntry)) {
            $worktreesSkipped.Add($dir.FullName)
            continue
        }
        # One project's script leaves a repository nested in its own alone: that is another
        # project. Run from a folder that only groups repositories, it cleans each of them.
        if (-not $isRootItself -and $Mode -eq 'project' -and $rootRepo) {
            $nestedSkipped.Add($dir.FullName)
            continue
        }
        $repo = $dir.FullName
    }

    if ($newest -gt [DateTime]::MinValue) {
        $owner = Get-Owner $dir.FullName $repo
        if (-not $lastChange.ContainsKey($owner) -or $lastChange[$owner] -lt $newest) { $lastChange[$owner] = $newest }
    }
    if ($isDotnet -or $isSolution -or $isModule -or $isGradleRoot) {
        $found.Add([pscustomobject]@{
            Dir = $dir.FullName; Repo = $repo
            Dotnet = $isDotnet; Solution = $isSolution; Module = $isModule; GradleRoot = $isGradleRoot
        })
    }
    foreach ($s in $subs) { $stack.Push(@($s, $repo)) }
}
$scanTime = $started.Elapsed.TotalSeconds

# ---- what to remove --------------------------------------------------------------------------
$candidates = New-Object 'System.Collections.Generic.List[object]'
$seen = New-NameSet @()
function Add-Candidates($f, [string[]]$names, [string]$kind) {
    foreach ($n in $names) {
        $full = Join-Path $f.Dir $n
        if (-not $seen.Add($full)) { continue }
        if (-not [IO.Directory]::Exists($full)) { continue }
        $candidates.Add([pscustomobject]@{
            Dir = $full; Repo = $f.Repo; Owner = (Get-Owner $f.Dir $f.Repo); Kind = $kind
            Bytes = 0L; KeptBytes = 0L; Kept = $null; Notes = $null
        })
    }
}
foreach ($f in $found) {
    if ($f.Dotnet) { Add-Candidates $f $dotnetBuild 'dotnet' }
    if ($IncludePublished -and ($f.Dotnet -or $f.Solution)) { Add-Candidates $f $dotnetPublished 'dotnet' }
    if ($f.Module) { Add-Candidates $f $gradleModuleBuild 'gradle' }
    if ($f.GradleRoot) { Add-Candidates $f $gradleRootBuild 'gradle' }
    if ($IncludePublished -and $f.Module) { Add-Candidates $f $gradleModulePublished 'gradle' }
}

$owners = @($found | ForEach-Object { Get-Owner $_.Dir $_.Repo } | Sort-Object -Unique)
Write-Host ("Scanned {0:N0} folders in {1:N1}s: {2} .NET project(s), {3} Gradle module(s) in {4} project folder(s) under {5}" -f
    $scanned, $scanTime, @($found | Where-Object Dotnet).Count, @($found | Where-Object Module).Count, $owners.Count, $root)
if ($worktreesSkipped.Count) {
    Write-Host "Skipped $($worktreesSkipped.Count) git worktree(s) (-IncludeWorktrees cleans them):"
    $worktreesSkipped | Sort-Object | ForEach-Object { Write-Host "  $(Get-Relative $_)" }
    $worktreesSkipped | ForEach-Object { Write-Log "skipped worktree  $(Get-Relative $_)" }
}
if ($nestedSkipped.Count) {
    Write-Host "Left $($nestedSkipped.Count) nested repositor$(if ($nestedSkipped.Count -eq 1) { 'y' } else { 'ies' }) alone (run the script there, or recursive-clean-at-rest.ps1 from here, to clean them):"
    $nestedSkipped | Sort-Object | ForEach-Object { Write-Host "  $(Get-Relative $_)" }
    $nestedSkipped | ForEach-Object { Write-Log "skipped nested    $(Get-Relative $_)" }
}

# Projects worked on recently keep their output.
if ($OlderThanDays -gt 0) {
    $cutoff = $now.AddDays(-$OlderThanDays)
    $active = @($candidates | Select-Object -ExpandProperty Owner -Unique |
        Where-Object { $lastChange.ContainsKey($_) -and $lastChange[$_] -gt $cutoff } | Sort-Object)
    if ($active) {
        Write-Host "Leaving $($active.Count) project(s) alone that changed in the last $OlderThanDays days (-OlderThanDays 0 cleans them):"
        foreach ($a in $active) {
            Write-Host ("  {0,-40} changed {1}" -f (Get-Relative $a), (Format-Age $lastChange[$a]))
            Write-Log ("skipped active    {0}  (changed {1})" -f (Get-Relative $a), (Format-Age $lastChange[$a]))
        }
        $activeSet = New-NameSet $active
        $candidates = @($candidates | Where-Object { -not $activeSet.Contains($_.Owner) })
    }
}

# ---- what must not be deleted out from under a user ------------------------------------------
$keep = @{}  # dir -> reason

# Tracked files: one ls-files per repository, for all of its candidates at once.
if ($candidates.Count -and (Get-Command git -ErrorAction SilentlyContinue)) {
    foreach ($group in $candidates | Where-Object Repo | Group-Object Repo) {
        $repoDir = $group.Name
        $rels = @($group.Group | ForEach-Object { $_.Dir.Substring($repoDir.TrimEnd('\').Length + 1).Replace('\', '/') })
        for ($i = 0; $i -lt $rels.Count; $i += 40) {
            $chunk = $rels[$i..([Math]::Min($i + 39, $rels.Count - 1))]
            $tracked = @(& git -C $repoDir -c core.quotepath=off ls-files -- $chunk 2>$null)
            if (-not $tracked) { continue }
            foreach ($rel in $chunk) {
                $hit = $tracked | Where-Object { $_.StartsWith("$rel/", [StringComparison]::OrdinalIgnoreCase) } | Select-Object -First 1
                if ($hit) { $keep[(Join-Path $repoDir $rel.Replace('/', '\'))] = "git tracks files in it ($hit)" }
            }
        }
    }
}

$running = @(Get-Process -ErrorAction SilentlyContinue | ForEach-Object {
    try { if ($_.Path) { [pscustomobject]@{ Name = $_.ProcessName; Path = $_.Path } } } catch { }
})
$packages = @()
if ($candidates | Where-Object { $_.Dir -match '\\(store\\layout|AppPackages|publish|dist|artifacts)$' }) {
    # Asked of Windows PowerShell: the Appx module does not load in PowerShell 7 on Windows 10.
    try {
        $packages = @(& powershell.exe -NoProfile -NonInteractive -Command `
            "Get-AppxPackage | Where-Object InstallLocation | ForEach-Object { `$_.Name + '|' + `$_.InstallLocation }" 2>$null |
            ForEach-Object { $n, $l = $_ -split '\|', 2; [pscustomobject]@{ Name = $n; Path = $l } })
    } catch { }
}
foreach ($c in $candidates) {
    if ($keep.ContainsKey($c.Dir)) { continue }
    $proc = $running | Where-Object { Test-Inside $_.Path $c.Dir } | Select-Object -First 1
    if ($proc) { $keep[$c.Dir] = "$($proc.Name) is running from it"; continue }
    $pkg = $packages | Where-Object { $_.Path -ieq $c.Dir -or (Test-Inside $_.Path $c.Dir) } | Select-Object -First 1
    if ($pkg) { $keep[$c.Dir] = "$($pkg.Name) is installed from it" }
}
foreach ($k in $keep.Keys | Sort-Object) {
    Write-Warning "Keeping $(Get-Relative $k): $($keep[$k])."
    Write-Log "kept folder       $(Get-Relative $k)  ($($keep[$k]))"
}

$targets = @($candidates | Where-Object { -not $keep.ContainsKey($_.Dir) })

# ---- what to keep inside each folder ----------------------------------------------------------
# One walk per folder: its size, and the files and folders inside it that stay.
function Measure-Target($t) {
    $dir = $t.Dir
    $leaf = Split-Path $dir -Leaf
    $isBin = $leaf -ieq 'bin'
    $isGradleBuild = $t.Kind -eq 'gradle' -and $leaf -ieq 'build'
    $kept = New-Object 'System.Collections.Generic.List[string]'
    $notes = New-Object 'System.Collections.Generic.List[string]'
    $bytes = 0L; $keptBytes = 0L

    $pending = New-Object 'System.Collections.Generic.Stack[object]'
    $pending.Push(@([IO.DirectoryInfo]$dir, [DateTime]::MinValue))
    while ($pending.Count) {
        $item = $pending.Pop()
        $d = $item[0]; $buildTime = $item[1]
        $rel = if ($d.FullName.Length -gt $dir.Length) { $d.FullName.Substring($dir.Length + 1) } else { '' }

        # whole folders that stay
        $why = $null
        if ($rel -and $isGradleBuild -and $gradleKeepDirs.Contains($rel)) { $why = 'build outputs' }
        elseif ($rel -and $isBin -and $d.Name -ieq 'publish') { $why = 'published app' }
        if ($why) {
            $size = Get-FolderBytes $d.FullName
            $bytes += $size; $keptBytes += $size
            if ($size) { $kept.Add($d.FullName); $notes.Add("$rel\  ($why, $([math]::Round($size / 1MB, 1)) MB)") }
            continue
        }

        try { $items = $d.GetFileSystemInfos() } catch { continue }
        $files = New-Object 'System.Collections.Generic.List[IO.FileInfo]'
        $subs = New-Object 'System.Collections.Generic.List[IO.DirectoryInfo]'
        $names = New-NameSet @()
        foreach ($i in $items) {
            if ($i -is [IO.FileInfo]) { $files.Add($i); [void]$names.Add($i.Name) }
            elseif (-not ($i.Attributes -band [IO.FileAttributes]::ReparsePoint)) { $subs.Add($i) }
        }
        $inScratch = $false
        foreach ($seg in $rel.Split('\')) { if ($scratchSegments.Contains($seg)) { $inScratch = $true } }

        # When this folder's own build products were written; what an app writes later is its data.
        if ($isBin) {
            foreach ($f in $files) {
                if ($buildProductExtensions.Contains($f.Extension) -and $f.LastWriteTimeUtc -gt $buildTime) { $buildTime = $f.LastWriteTimeUtc }
            }
        }

        foreach ($f in $files) {
            $bytes += $f.Length
            $why = $null
            if ($sqliteExtensions.Contains($f.Extension) -or $f.Name -match $sqliteCompanion) { $why = 'SQLite database' }
            elseif ($packageExtensions.Contains($f.Extension) -and -not $inScratch) { $why = 'app package' }
            elseif ($isBin -and $f.Extension -ieq '.json' -and $f.Name -notmatch $buildJson) { $why = 'settings or data (.json)' }
            elseif ($isBin -and $f.Extension -ieq '.exe' -and -not $runtimeHelpers.Contains($f.Name) -and
                    -not $names.Contains([IO.Path]::GetFileNameWithoutExtension($f.Name) + '.dll')) { $why = 'runs on its own' }
            elseif ($isBin -and $buildTime -gt [DateTime]::MinValue -and -not $buildProductExtensions.Contains($f.Extension) -and
                    $f.Name -notmatch '\.(deps|runtimeconfig)\.json$' -and $f.LastWriteTimeUtc -gt $buildTime.Add($dataSlack)) {
                $why = "written $(Format-Age $f.LastWriteTimeUtc), after the build: app data?"
                $t | Add-Member -NotePropertyName HasData -NotePropertyValue $true -Force
            }
            if ($why) {
                $keptBytes += $f.Length
                $kept.Add($f.FullName)
                $notes.Add("$(if ($rel) { "$rel\" })$($f.Name)  ($why)")
            }
        }
        foreach ($sub in $subs) { $pending.Push(@($sub, $buildTime)) }
    }
    $t.Bytes = $bytes; $t.KeptBytes = $keptBytes; $t.Kept = $kept; $t.Notes = $notes
}

# Fastest first; read-only files and over-long paths fall through to the slower tools.
function Remove-Tree([string]$dir) {
    try { [IO.Directory]::Delete($dir, $true) } catch { }
    if (-not [IO.Directory]::Exists($dir)) { return }
    try { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction Stop } catch { }
    if (-not [IO.Directory]::Exists($dir)) { return }
    & cmd.exe /c rmdir /s /q "`"$dir`"" 2>$null
    if ([IO.Directory]::Exists($dir)) { throw 'some files are in use' }
}

# Everything in $dir except the kept paths (and the folders leading to them).
function Remove-Pruned([string]$dir, $kept) {
    if (-not $kept.Count) { Remove-Tree $dir; return }
    $keepSet = New-NameSet $kept
    $onPath = New-NameSet @()
    foreach ($k in $kept) {
        for ($p = Split-Path $k; $p.Length -gt $dir.Length; $p = Split-Path $p) { if (-not $onPath.Add($p)) { break } }
    }
    $failures = 0
    $pending = New-Object 'System.Collections.Generic.Stack[string]'
    $pending.Push($dir)
    while ($pending.Count) {
        $d = $pending.Pop()
        foreach ($e in ([IO.DirectoryInfo]$d).GetFileSystemInfos()) {
            if ($keepSet.Contains($e.FullName)) { continue }
            try {
                if ($e -is [IO.DirectoryInfo]) {
                    if ($onPath.Contains($e.FullName)) { $pending.Push($e.FullName) } else { Remove-Tree $e.FullName }
                } else {
                    if ($e.Attributes -band [IO.FileAttributes]::ReadOnly) { $e.Attributes = [IO.FileAttributes]::Normal }
                    $e.Delete()
                }
            } catch { $failures++ }
        }
    }
    if ($failures) { throw "$failures item(s) are in use" }
}

# ---- stop what holds the files open -----------------------------------------------------------
# `gradlew --stop` stops every daemon of its Gradle version, and each call starts a JVM, so call
# it once per version. Cleaning projects needs only the versions they use; clearing the shared
# cache needs every one found.
$stopped = New-NameSet @()
function Stop-GradleDaemons([object[]]$gradleRoots) {
    foreach ($f in $gradleRoots) {
        $wrapper = Join-Path $f.Dir 'gradlew.bat'
        if (-not (Test-Path -LiteralPath $wrapper)) { continue }
        $version = $f.Dir
        $props = Join-Path $f.Dir 'gradle\wrapper\gradle-wrapper.properties'
        if (Test-Path -LiteralPath $props) {
            $url = Select-String -LiteralPath $props -Pattern '^\s*distributionUrl\s*=\s*(.+)$' | Select-Object -First 1
            if ($url) { $version = $url.Matches[0].Groups[1].Value.Trim() }
        }
        if (-not $stopped.Add($version)) { continue }
        $label = $version -replace '^.*/gradle-([^/]+?)-(bin|all)\.zip$', 'Gradle $1'
        if ($PSCmdlet.ShouldProcess("$label daemons (via $(Get-Relative $f.Dir))", 'Stop')) {
            Push-Location -LiteralPath $f.Dir
            try { & $wrapper --stop --quiet 2>$null | Out-Null } catch { } finally { Pop-Location }
        }
    }
}
$gradleRootsFound = @($found | Where-Object GradleRoot)
if ($IncludeCaches) { Stop-GradleDaemons $gradleRootsFound }
else { Stop-GradleDaemons @($gradleRootsFound | Where-Object { $r = $_.Dir; $targets | Where-Object { Test-Inside $_.Dir $r } | Select-Object -First 1 }) }
if (($targets | Where-Object Kind -eq 'dotnet' | Select-Object -First 1) -and (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    if ($PSCmdlet.ShouldProcess('.NET build servers', 'Shut down')) { & dotnet build-server shutdown 2>$null | Out-Null }
}

# ---- delete ---------------------------------------------------------------------------------------
$freed = 0L
$failed = @()
$summary = @()
$dataWarnings = @()
foreach ($group in $targets | Group-Object Owner | Sort-Object Name) {
    Write-Host ''
    Write-Host (Get-Relative $group.Name) -ForegroundColor Cyan
    $projectFreed = 0L; $projectKept = 0L
    foreach ($t in $group.Group | Sort-Object Dir) {
        Measure-Target $t
        $rel = $t.Dir.Substring($group.Name.TrimEnd('\').Length).TrimStart('\')
        if (-not $rel) { $rel = '.' }
        $removable = $t.Bytes - $t.KeptBytes
        $verb = if ($WhatIfPreference) { 'would remove' } else { 'removed' }
        $ok = $true
        if (-not $WhatIfPreference) {
            if ($PSCmdlet.ShouldProcess("$(Get-Relative $t.Dir) ($([math]::Round($removable / 1MB, 1)) MB)", 'Delete')) {
                try { Remove-Pruned $t.Dir $t.Kept }
                catch {
                    $ok = $false
                    $failed += Get-Relative $t.Dir
                    Write-Warning "Could not fully remove $(Get-Relative $t.Dir): $($_.Exception.Message)"
                    Write-Log "FAILED            $(Get-Relative $t.Dir)  ($($_.Exception.Message))"
                }
            } else { continue }  # declined at -Confirm
        }
        if ($ok) {
            $projectFreed += $removable
            Write-Host ("  {0} {1,-36} {2,9:N1} MB" -f $verb, $rel, ($removable / 1MB))
            if (-not $WhatIfPreference) { Write-Log ("removed           {0}  {1:N1} MB" -f (Get-Relative $t.Dir), ($removable / 1MB)) }
        }
        $projectKept += $t.KeptBytes
        $shown = 0
        foreach ($n in $t.Notes) {
            if ($shown -lt 6) { Write-Host "      kept $n" -ForegroundColor DarkGray }
            $shown++
            Write-Log "  kept            $(Get-Relative $t.Dir)\$n"
        }
        if ($shown -gt 6) { Write-Host "      ...and $($shown - 6) more kept" -ForegroundColor DarkGray }
        if ($t.PSObject.Properties['HasData']) { $dataWarnings += Get-Relative $t.Dir }
    }
    $freed += $projectFreed
    $summary += [pscustomobject]@{
        Project = Get-Relative $group.Name
        'Freed MB' = [math]::Round($projectFreed / 1MB, 1)
        'Kept MB' = [math]::Round($projectKept / 1MB, 1)
    }
}

# ---- shared caches ---------------------------------------------------------------------------------
if ($IncludeCaches) {
    Write-Host ''
    Write-Host 'Shared caches' -ForegroundColor Cyan
    $cacheRows = @()

    if (Get-Command dotnet -ErrorAction SilentlyContinue) {
        $nugetDirs = @(& dotnet nuget locals all --list 2>$null | ForEach-Object {
            if ($_ -match '^\s*[\w-]+:\s*(.+?)\s*$') { $Matches[1] } } | Where-Object { Test-Path -LiteralPath $_ })
        $nugetBytes = 0L
        foreach ($n in $nugetDirs) { $nugetBytes += Get-FolderBytes $n }
        $verb = if ($WhatIfPreference) { 'would clear' } else { 'cleared' }
        if (-not $WhatIfPreference -and $PSCmdlet.ShouldProcess("NuGet caches ($([math]::Round($nugetBytes / 1MB, 1)) MB)", 'Clear')) {
            & dotnet nuget locals all --clear 2>&1 | Out-Null
            $after = 0L; foreach ($n in $nugetDirs) { if (Test-Path -LiteralPath $n) { $after += Get-FolderBytes $n } }
            if ($after) { Write-Warning ("NuGet left {0:N1} MB it could not remove (files in use)." -f ($after / 1MB)) }
            $nugetBytes -= $after
            Write-Log ("cleared NuGet     {0:N1} MB" -f ($nugetBytes / 1MB))
        }
        Write-Host ("  {0} {1,-36} {2,9:N1} MB" -f $verb, 'NuGet (dotnet nuget locals all)', ($nugetBytes / 1MB))
        $freed += $nugetBytes
        $cacheRows += [pscustomobject]@{ Project = '(NuGet caches)'; 'Freed MB' = [math]::Round($nugetBytes / 1MB, 1); 'Kept MB' = 0 }
    }

    $gradleHome = if ($env:GRADLE_USER_HOME) { $env:GRADLE_USER_HOME } else { Join-Path $env:USERPROFILE '.gradle' }
    foreach ($cache in @((Join-Path $gradleHome 'caches'), (Join-Path $env:USERPROFILE '.android\build-cache'))) {
        if (-not (Test-Path -LiteralPath $cache)) { continue }
        $bytes = Get-FolderBytes $cache
        $verb = if ($WhatIfPreference) { 'would clear' } else { 'cleared' }
        if (-not $WhatIfPreference -and $PSCmdlet.ShouldProcess("$cache ($([math]::Round($bytes / 1MB, 1)) MB)", 'Clear')) {
            # entry by entry: a daemon not started from any project found may still hold a few files
            foreach ($e in ([IO.DirectoryInfo]$cache).GetFileSystemInfos()) {
                try { if ($e -is [IO.DirectoryInfo]) { Remove-Tree $e.FullName } else { $e.Delete() } } catch { }
            }
            $left = Get-FolderBytes $cache
            if ($left) { Write-Warning ("{0} kept {1:N1} MB in use; close Android Studio and run again to clear it." -f $cache, ($left / 1MB)) }
            $bytes -= $left
            Write-Log ("cleared cache     {0}  {1:N1} MB" -f $cache, ($bytes / 1MB))
        }
        Write-Host ("  {0} {1,-36} {2,9:N1} MB" -f $verb, $cache.Replace($env:USERPROFILE, '~'), ($bytes / 1MB))
        $freed += $bytes
        $cacheRows += [pscustomobject]@{ Project = "($($cache.Replace($env:USERPROFILE, '~')))"; 'Freed MB' = [math]::Round($bytes / 1MB, 1); 'Kept MB' = 0 }
    }
    $summary += $cacheRows
}

# ---- report ---------------------------------------------------------------------------------------
if (-not $summary) {
    Write-Host 'Nothing to clean.'
    Write-Log 'nothing to clean'
    Save-Log
    return
}
Write-Host ''
$summary | Sort-Object 'Freed MB' -Descending | Format-Table -AutoSize | Out-String | Write-Host
if ($dataWarnings) {
    Write-Warning ("Kept files apps wrote into their build output after building (saves, settings, logs?) in: {0}. " -f ($dataWarnings -join ', ') +
        'They are safe where they are, but a clean build may not expect them; consider moving that data out of bin\.')
}
$keptTotal = ($summary | Measure-Object 'Kept MB' -Sum).Sum
$verb = if ($WhatIfPreference) { 'Would free' } else { 'Freed' }
$line = "{0} {1:N2} GB across {2} project folder(s), keeping {3:N2} GB of packages, outputs and app data. ({4:N1}s)" -f
    $verb, ($freed / 1GB), @($summary | Where-Object { $_.Project -notlike '(*' }).Count, ($keptTotal / 1024), $started.Elapsed.TotalSeconds
Write-Host $line
Write-Log $line
Save-Log
if (-not $WhatIfPreference) { Write-Host "Log: $LogPath" }
if ($failed) {
    Write-Warning 'Some folders are in use. Close your IDE (Android Studio, Visual Studio, Rider, VS Code) and any app started from them, then run this script again.'
    exit 1
}
