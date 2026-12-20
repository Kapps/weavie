param(
    [Parameter(Mandatory)] [string] $BaselineZip,
    [Parameter(Mandatory)] [string] $TargetZip
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem, UIAutomationClient, UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class DesktopPairInput {
    [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] public static extern void mouse_event(uint flags, int x, int y, int data, UIntPtr extra);
}
'@
$BaselineZip = (Resolve-Path -LiteralPath $BaselineZip).Path
$TargetZip = (Resolve-Path -LiteralPath $TargetZip).Path
$work = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "Weavie pair $([guid]::NewGuid())")).FullName
Write-Host "Desktop pair evidence lives at $work"

function Wait-For($description, $probe) {
    $deadline = [DateTime]::UtcNow.AddSeconds(90)
    do {
        $result = & $probe
        if ($result) { return $result }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $description"
}

function Find-Window($executable) {
    Get-Process -Name Weavie -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -eq $executable -and $_.MainWindowHandle -ne 0 } |
        Select-Object -First 1
}

function Find-Control($app, $name, [bool] $buttonOnly) {
    $app.Refresh()
    if ($app.HasExited -or !$app.MainWindowHandle) { return }
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
    $match = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty, $name)
    if ($buttonOnly) {
        $button = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Button)
        $match = [System.Windows.Automation.AndCondition]::new(
            [System.Windows.Automation.Condition[]]@($match, $button))
    }
    $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $match)
}

function Wait-Control($app, $name) {
    Wait-For "'$name' in PID $($app.Id)" { Find-Control $app $name $false }
}

function Invoke-Control($app, $name) {
    $button = Wait-For "enabled '$name' in PID $($app.Id)" {
        $element = Find-Control $app $name $true
        if ($element -and $element.Current.IsEnabled -and !$element.Current.IsOffscreen) { $element }
    }
    if ([DesktopPairInput]::GetForegroundWindow() -ne $app.MainWindowHandle) {
        $shell = New-Object -ComObject WScript.Shell
        $null = $shell.AppActivate($app.Id)
    }
    if ([DesktopPairInput]::GetForegroundWindow() -ne $app.MainWindowHandle) {
        throw "Weavie PID $($app.Id) is not the foreground window"
    }
    $rectangle = $button.Current.BoundingRectangle
    if ($rectangle.IsEmpty -or -not [DesktopPairInput]::SetCursorPos(
        ($rectangle.Left + $rectangle.Right) / 2, ($rectangle.Top + $rectangle.Bottom) / 2)) {
        throw "Cannot point at '$name' in PID $($app.Id)"
    }
    Write-Host "Click '$name' in PID $($app.Id)"
    [DesktopPairInput]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
    [DesktopPairInput]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
}

function Owner-Sid($app) {
    $process = Get-CimInstance Win32_Process -Filter "ProcessId=$($app.Id)"
    $result = Invoke-CimMethod -InputObject $process -MethodName GetOwnerSid
    if ($result.ReturnValue -ne 0) { throw "Could not identify the user of PID $($app.Id)" }
    $result.Sid
}

function Quit-Cleanly($app) {
    if (!$app.CloseMainWindow() -or !$app.WaitForExit(90000) -or $app.ExitCode -ne 0) {
        throw "PID $($app.Id) did not quit cleanly"
    }
}

function Read-Stamp($archive) {
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $entry = $zip.GetEntry('Weavie/desktop-release.json')
        if (!$entry) { throw "Missing desktop release stamp in $archive" }
        $reader = [IO.StreamReader]::new($entry.Open())
        try { $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
    } finally {
        $zip.Dispose()
    }
}

$baseline = Read-Stamp $BaselineZip
$target = Read-Stamp $TargetZip
if ($baseline.platform -ne 'win-x64' -or $target.platform -ne 'win-x64' -or
    $baseline.channel -ne 'stable' -or $target.channel -ne 'stable' -or $target.build -le $baseline.build) {
    throw 'Expected two increasing Stable Windows builds'
}

function Test-Update($mode) {
    $case = (New-Item -ItemType Directory -Path (Join-Path $work $mode)).FullName
    [IO.Compression.ZipFile]::ExtractToDirectory($BaselineZip, $case)
    $installed = Join-Path $case 'Weavie'
    $exe = Join-Path $installed 'Weavie.exe'
    $stamp = Join-Path $installed 'desktop-release.json'
    $baselineHash = (Get-FileHash -LiteralPath $exe).Hash
    $neighbor = Join-Path $case 'Unrelated.txt'
    Set-Content -LiteralPath $neighbor -Value 'keep'

    $env:WEAVIE_ROOT = (New-Item -ItemType Directory -Path (Join-Path $case 'user data')).FullName
    $settings = Join-Path $env:WEAVIE_ROOT 'settings.toml'
    $config = "[updates]`nmode = `"$mode`"`n`n[gettingStarted]`ncompleted = true"
    Set-Content -LiteralPath $settings -Encoding ASCII -Value $config
    $feed = (New-Item -ItemType Directory -Path (Join-Path $env:WEAVIE_ROOT 'desktop-pair')).FullName
    $asset = Split-Path -Leaf $TargetZip
    Copy-Item -LiteralPath $TargetZip -Destination $feed
    $offer = @($asset, $target.version, $target.build, $target.commit, (Get-Item -LiteralPath $TargetZip).Length,
        (Get-FileHash -LiteralPath $TargetZip).Hash.ToLowerInvariant())
    Set-Content -LiteralPath (Join-Path $feed 'offer.txt') -Encoding ASCII -Value $offer

    $shortcutPath = Join-Path $case 'Original Weavie.lnk'
    $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $exe
    $shortcut.WorkingDirectory = $installed
    $shortcut.Save()
    $shortcutHash = (Get-FileHash -LiteralPath $shortcutPath).Hash
    Start-Process -FilePath $shortcutPath
    $old = Wait-For "baseline Welcome" { Find-Window $exe }
    $null = $old.Handle
    $user = Owner-Sid $old
    $session = $old.SessionId
    $new = $null
    try {
        if ($mode -eq 'Off') {
            Invoke-Control $old 'Desktop updates'
            Invoke-Control $old 'Check for Updates'
            $null = Wait-Control $old 'Download'
            $cache = Join-Path $env:WEAVIE_ROOT 'internals\desktop-updates\archives'
            if (Test-Path -LiteralPath $cache) {
                if (Get-ChildItem -LiteralPath $cache -Recurse -File) { throw 'Off check downloaded an archive' }
            }
            Invoke-Control $old 'Download'
            Invoke-Control $old 'Install and Restart'
            Invoke-Control $old 'Cancel'
            $null = Wait-Control $old 'Desktop update ready'
            $null = Wait-Control $old "Open Folder$([char]0x2026)"
            if ((Find-Window $exe).Id -ne $old.Id -or (Get-FileHash -LiteralPath $exe).Hash -ne $baselineHash -or
                (Get-ChildItem -LiteralPath $case -Directory -Filter '.weavie-update-*')) {
                throw 'Cancelling consent disrupted the original app'
            }
            Invoke-Control $old 'Desktop update ready'
            Invoke-Control $old 'Install and Restart'
            $null = Wait-Control $old 'Cancel'
            Invoke-Control $old 'Install and Restart'
            if (!$old.WaitForExit(90000) -or $old.ExitCode -ne 0) { throw 'Explicit restart did not exit cleanly' }
        } else {
            Invoke-Control $old 'Desktop update ready'
            Invoke-Control $old 'Install on Next Quit'
            $null = Wait-Control $old 'Cancel'
            Invoke-Control $old 'Install on Next Quit'
            Invoke-Control $old 'Desktop update ready'
            $null = Wait-Control $old 'Scheduled for next quit'
            Quit-Cleanly $old
            $null = Wait-For 'awaiting-startup journal' {
                Get-ChildItem -LiteralPath $case -Directory -Filter '.weavie-update-*' | ForEach-Object {
                    $journal = Join-Path $_.FullName 'install-outcome.json'
                    if ((Test-Path -LiteralPath $journal) -and
                        (Get-Content -LiteralPath $journal -Raw | ConvertFrom-Json).state -eq 'AwaitingStartup') { $_ }
                }
            }
            $backup = @(Get-ChildItem -LiteralPath $case -Directory -Filter '.weavie-backup-*')
            if ((Find-Window $exe) -or $backup.Count -ne 1 -or
                (Get-FileHash -LiteralPath (Join-Path $backup[0].FullName 'Weavie.exe')).Hash -ne $baselineHash) {
                throw 'Ordinary quit should stay closed with the original backup'
            }
            # Keep the untouched target offline when testing its first launch.
            Set-Content -LiteralPath $settings -Encoding ASCII -Value $config.Replace('"Ask"', '"Off"')
            Start-Process -FilePath $shortcutPath
        }

        $new = Wait-For "updated Welcome" { Find-Window $exe }
        $null = $new.Handle
        $null = Wait-Control $new "Open Folder$([char]0x2026)"
        $null = Wait-Control $new "Weavie desktop updated to build $($target.build)"
        $null = Wait-For 'retirement of the owned stage and backup' {
            !(Get-ChildItem -LiteralPath $case -Directory | Where-Object Name -Match '^\.weavie-(update|backup)-')
        }
        if ($new.Id -eq $old.Id -or $new.SessionId -ne $session -or (Owner-Sid $new) -ne $user -or
            (Get-Content -LiteralPath $stamp -Raw | ConvertFrom-Json).build -ne $target.build -or
            (Get-FileHash -LiteralPath $shortcutPath).Hash -ne $shortcutHash -or
            (Get-Content -LiteralPath $neighbor) -ne 'keep' -or !(Select-String -LiteralPath $settings -SimpleMatch 'mode = "Off"')) {
            throw 'The launch target, user, settings, shortcut or neighbor changed unexpectedly'
        }
        Quit-Cleanly $new
        Write-Host "PASS $mode $($baseline.build) -> $($target.build)"
    } finally {
        foreach ($app in @($old, $new)) {
            if ($app) {
                if (!$app.HasExited) { $app.Kill(); $null = $app.WaitForExit(10000) }
                $app.Dispose()
            }
        }
    }
}

$previousRoot = $env:WEAVIE_ROOT
try {
    Test-Update 'Off'
    Test-Update 'Ask'
    Remove-Item -LiteralPath $work -Recurse -Force
} finally {
    $env:WEAVIE_ROOT = $previousRoot
}
