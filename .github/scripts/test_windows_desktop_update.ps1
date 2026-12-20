param(
    [Parameter(Mandatory)] [string] $ProbeDirectory,
    [Parameter(Mandatory)] [string] $Updater,
    [string] $PackagedDesktopZip
)

$ErrorActionPreference = 'Stop'
$ProbeDirectory = (Resolve-Path -LiteralPath $ProbeDirectory).Path
$Updater = (Resolve-Path -LiteralPath $Updater).Path
if ($PackagedDesktopZip) { $PackagedDesktopZip = (Resolve-Path -LiteralPath $PackagedDesktopZip).Path }
$root = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "Weavie update $([guid]::NewGuid())")
Write-Host "Desktop update test files are in $($root.FullName)"
Add-Type -AssemblyName System.IO.Compression.FileSystem

function New-Fixture($path, $build, $evidence) {
    New-Item -ItemType Directory -Path "$path\wwwroot" -Force | Out-Null
    Copy-Item -Path "$ProbeDirectory\*" -Destination $path -Recurse
    Move-Item -LiteralPath "$path\Weavie.DesktopHandoffProbe.exe" -Destination "$path\Weavie.exe"
    Copy-Item -LiteralPath $Updater -Destination "$path\weavie-desktop-updater.exe"
    Set-Content -LiteralPath "$path\wwwroot\index.html" -Value "build $build" -Encoding ASCII
    Set-Content -LiteralPath "$path\launch-evidence.txt" -Value $evidence -NoNewline -Encoding ASCII
    $commit = if ($build -eq 104) { 'a' * 40 } else { 'b' * 40 }
    $stamp = @{ channel = 'stable'; version = '1.2.3'; build = $build; platform = 'win-x64'; commit = $commit }
    $stamp | ConvertTo-Json -Compress | Set-Content -LiteralPath "$path\desktop-release.json" -Encoding ASCII
    $files = @(Get-ChildItem -LiteralPath $path -Recurse -File | ForEach-Object { $_.FullName.Substring($path.Length + 1).Replace('\', '/') })
    $directories = @(Get-ChildItem -LiteralPath $path -Recurse -Directory | ForEach-Object { $_.FullName.Substring($path.Length + 1).Replace('\', '/') })
    @{ files = $files + 'desktop-files.json'; directories = $directories } | ConvertTo-Json -Compress |
        Set-Content -LiteralPath "$path\desktop-files.json" -Encoding ASCII
}

function New-UpdateArchive($tree, $archive) {
    $bundle = [IO.Compression.ZipFile]::Open($archive, 'Create')
    try {
        $null = $bundle.CreateEntry('Weavie/')
        Get-ChildItem -LiteralPath $tree -Recurse -Force | ForEach-Object {
            $entry = 'Weavie/' + $_.FullName.Substring($tree.Length + 1).Replace('\', '/')
            if ($_.PSIsContainer) {
                $null = $bundle.CreateEntry($entry + '/')
            } else {
                $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($bundle, $_.FullName, $entry)
            }
        }
    } finally {
        $bundle.Dispose()
    }
}

function Wait-Until($description, $condition) {
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    while ([DateTime]::UtcNow -lt $deadline) {
        $result = & $condition
        if ($result) { return $result }
        Start-Sleep -Milliseconds 100
    }
    throw "Timed out waiting for $description"
}

function Read-ExpectedLine($process, $expected) {
    $line = $process.StandardOutput.ReadLineAsync()
    if (!$line.Wait(60000)) { throw "Timed out waiting for '$expected'" }
    if ($line.Result -ne $expected) { throw "Expected '$expected', got '$($line.Result)'" }
}

function Assert-Launch($evidence, $build, $executable, $workingDirectory, $sessionId) {
    $lines = Wait-Until 'the launched executable to report its build and path' {
        if (Test-Path -LiteralPath $evidence) {
            $contents = @(Get-Content -LiteralPath $evidence)
            if ($contents.Count -ge 6) { ,$contents }
        }
    }
    if ($lines.Count -ne 6 -or ($lines[0] | ConvertFrom-Json).build -ne $build -or $lines[1] -ne $executable -or
        $lines[2] -ne $workingDirectory -or [int]$lines[3] -ne $sessionId -or
        $lines[5] -ne [Security.Principal.WindowsIdentity]::GetCurrent().User.Value) {
        throw "The executable launched with the wrong build, path, working directory, session, or user"
    }
    $started = Get-Process -Id ([int]$lines[4]) -ErrorAction SilentlyContinue
    if ($started -and $started.Path -eq $executable -and !$started.WaitForExit(60000)) {
        throw 'The updated executable did not exit after recording its launch'
    }
}

function Test-ProtectedDestination {
    $case = (New-Item -ItemType Directory -Path (Join-Path $root.FullName 'Protected location')).FullName
    $install = Join-Path $case 'Portable Weavie'
    $exe = Join-Path $install 'Weavie.exe'
    New-Fixture $install 104 (Join-Path $case 'launch.txt')
    $expectedHash = (Get-FileHash -LiteralPath $exe).Hash
    if ((& $exe windows-preflight) -ne 'writable' -or $LASTEXITCODE -ne 0) {
        throw 'Preflight refused a writable installation'
    }

    $user = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $parentOriginal = Get-Acl -LiteralPath $case
    $installOriginal = Get-Acl -LiteralPath $install
    $parentAcl = Get-Acl -LiteralPath $case
    $installAcl = Get-Acl -LiteralPath $install
    $parentAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($user, 'DeleteSubdirectoriesAndFiles', 'Deny'))
    $installAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($user, 'Delete', 'Deny'))
    try {
        Set-Acl -LiteralPath $case -AclObject $parentAcl
        Set-Acl -LiteralPath $install -AclObject $installAcl
        New-Item -ItemType Directory -Path (Join-Path $case 'Sibling writes work') | Out-Null
        if ((& $exe windows-preflight) -ne "blocked $install" -or $LASTEXITCODE -ne 0) {
            throw 'Preflight did not refuse the protected installation'
        }
        if ((Get-FileHash -LiteralPath $exe).Hash -ne $expectedHash -or
            (Get-ChildItem -LiteralPath $case -Directory -Filter '.weavie-update-*')) {
            throw 'A rejected preflight changed the installation or left staging'
        }
    } finally {
        Set-Acl -LiteralPath $install -AclObject $installOriginal
        Set-Acl -LiteralPath $case -AclObject $parentOriginal
    }
    Write-Host 'PASS protected installation is refused before staging'
}

function Invoke-Scenario($name, [bool] $restart, [string] $lockTree, [string] $realArchive = '') {
    $case = (New-Item -ItemType Directory -Path (Join-Path $root.FullName $name)).FullName
    $installed = Join-Path $case 'Portable Weavie'
    $exe = Join-Path $installed 'Weavie.exe'
    $launchEvidence = Join-Path $case 'launch.txt'
    New-Fixture $installed 104 $launchEvidence
    if ($realArchive) {
        $archive = $realArchive
    } else {
        New-Fixture "$case\archive\Weavie" 106 $launchEvidence
        $archive = Join-Path $case 'replacement.zip'
        New-UpdateArchive "$case\archive\Weavie" $archive
    }
    $shortcutFile = "$case\Existing Weavie shortcut.lnk"
    $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcutFile)
    $shortcut.TargetPath = $exe
    $shortcut.WorkingDirectory = $installed
    $shortcut.Save()
    $shortcutHash = (Get-FileHash -LiteralPath $shortcutFile).Hash
    Set-Content -LiteralPath "$case\neighbor.txt" -Value 'keep'

    $start = [Diagnostics.ProcessStartInfo]::new($exe)
    $start.WorkingDirectory = $installed
    $start.UseShellExecute = $false
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $dataRoot = (New-Item -ItemType Directory -Path "$case\user data").FullName
    $start.EnvironmentVariables['WEAVIE_ROOT'] = $dataRoot
    $action = if ($restart) { 'restart' } else { 'quit' }
    $start.Arguments = 'windows-update "' + $archive + '" ' + $action + ' "' + $case + '"'
    $old = [Diagnostics.Process]::Start($start)
    $gate = $null
    $ordinary = $null
    $helper = $null
    try {
        Read-ExpectedLine $old 'ready'
        $sessionId = $old.SessionId
        $ordinary = Get-Process -Id ([int](Get-Content -LiteralPath "$case\ordinary-child.txt"))
        $null = $ordinary.Handle
        $helper = Get-Process -Id ([int](Get-Content -LiteralPath "$case\updater-child.txt"))
        $null = $helper.Handle
        $staging = @(Get-ChildItem -LiteralPath $case -Directory -Filter '.weavie-update-*')
        if ($staging.Count -ne 1) { throw 'Expected one private staging directory' }
        if ($lockTree) {
            $lockRoot = if ($lockTree -eq 'installed') { $installed } else { "$($staging[0].FullName)\Weavie" }
            # Others can read the asset for verification, but Windows cannot move the enclosing directory.
            $gate = [IO.File]::Open("$lockRoot\wwwroot\index.html", 'Open', 'Read', 'Read')
        }
        $old.StandardInput.WriteLine()
        Read-ExpectedLine $old 'committed'
        if (Test-Path -LiteralPath "$($staging[0].FullName)\install-outcome.json") {
            throw 'The updater began replacement before the parent exited'
        }
        $old.StandardInput.WriteLine()
        if (!$old.WaitForExit(60000) -or $old.ExitCode -ne 0) { throw 'The parent did not exit cleanly' }
        if (!$ordinary.WaitForExit(60000)) { throw 'The ordinary child survived its job' }
        if (!$helper.WaitForExit(60000)) { throw 'The updater did not finish after the parent exited' }
        $expectedExit = if ($lockTree) { 1 } else { 0 }
        if ($helper.ExitCode -ne $expectedExit) { throw "The updater exited with $($helper.ExitCode), expected $expectedExit" }
        $record = Join-Path $staging[0].FullName 'install-outcome.json'
        $outcome = Get-Content -LiteralPath $record -Raw | ConvertFrom-Json
        $expectedState = switch ($lockTree) {
            'installed' { 'Failed' }
            'staged' { 'Restored' }
            default { 'AwaitingStartup' }
        }
        if ($outcome.state -ne $expectedState) { throw "Expected $expectedState, got $($outcome.state). $($outcome.detail)" }
        if ($gate) { $gate.Dispose(); $gate = $null }
        if (!$lockTree) {
            $backup = Join-Path $case ('.weavie-backup-' + ($staging[0].Name -replace '^\.weavie-update-', ''))
            if ((Get-Content -LiteralPath "$backup\desktop-release.json" -Raw | ConvertFrom-Json).build -ne 104) {
                throw 'The previous build is missing from the backup'
            }
        }
        if ((Get-FileHash -LiteralPath $shortcutFile).Hash -ne $shortcutHash -or (Get-Content -LiteralPath "$case\neighbor.txt") -ne 'keep') {
            throw 'The shortcut or a neighboring file changed'
        }
        if (!$restart) {
            if (Test-Path -LiteralPath $launchEvidence) { throw 'An ordinary quit reopened the desktop' }
            if ($realArchive) {
                $env:WEAVIE_ROOT = $dataRoot
                Set-Content -LiteralPath "$env:WEAVIE_ROOT\settings.toml" -Encoding ASCII -Value @'
[updates]
mode = "Off"

[gettingStarted]
completed = true
'@
            }
            Start-Process -FilePath $shortcutFile
        }
        if ($realArchive) {
            $window = Wait-Until 'the packaged Weavie window to open from the original shortcut' {
                Get-Process -Name Weavie -ErrorAction SilentlyContinue |
                    Where-Object { $_.Path -eq $exe -and $_.MainWindowTitle -eq 'Weavie' } | Select-Object -First 1
            }
            if ((Get-Content -LiteralPath "$installed\desktop-release.json" -Raw | ConvertFrom-Json).build -ne 106) {
                throw 'The packaged window opened from the wrong build'
            }
            Add-Type -AssemblyName UIAutomationClient
            $null = Wait-Until 'the rendered Welcome page' {
                $accessible = [System.Windows.Automation.AutomationElement]::FromHandle($window.MainWindowHandle)
                $name = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,
                    "Open Folder$([char]0x2026)")
                $accessible.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $name)
            }
            $null = $window.CloseMainWindow()
            if (!$window.WaitForExit(60000)) { throw 'The packaged Windows desktop did not quit cleanly' }
            $window.Dispose()
        } else {
            $expectedBuild = if ($lockTree) { 104 } else { 106 }
            Assert-Launch $launchEvidence $expectedBuild $exe $installed $sessionId
        }
        Write-Host "PASS $name"
    } finally {
        if ($gate) { $gate.Dispose() }
        if (!$old.HasExited) { $old.Kill(); $null = $old.WaitForExit(10000) }
        $old.Dispose()
        if ($ordinary) { $ordinary.Dispose() }
        if ($helper) { $helper.Dispose() }
    }
}

Test-ProtectedDestination
Invoke-Scenario 'Quit and launch from the original shortcut' $false ''
Invoke-Scenario 'Restart after installation' $true ''
Invoke-Scenario 'Locked installed file leaves the shortcut working' $false 'installed'
Invoke-Scenario 'Locked staged file restores the working shortcut' $false 'staged'
if ($PackagedDesktopZip) {
    $previousRoot = $env:WEAVIE_ROOT
    try {
        Invoke-Scenario 'Launch the packaged Windows desktop from the original shortcut' $false '' $PackagedDesktopZip
    } finally {
        $env:WEAVIE_ROOT = $previousRoot
    }
}
Remove-Item -LiteralPath $root.FullName -Recurse -Force
