param([Parameter(Mandatory)] [string] $OutputDirectory)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$output = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$checkout = Join-Path $output 'source'
$sourceArchive = Join-Path $output 'source.zip'
$commit = & git -C $repo rev-parse HEAD
if ($LASTEXITCODE) { throw 'Could not resolve the source commit for the desktop pair' }
& git -C $repo archive --format=zip -o $sourceArchive $commit
if ($LASTEXITCODE) { throw 'Could not copy the source for the desktop pair' }
Expand-Archive -LiteralPath $sourceArchive -DestinationPath $checkout
$platforms = Get-Content -LiteralPath "$checkout/.github/platforms.json" -Raw | ConvertFrom-Json
$asset = ($platforms | Where-Object rid -eq 'win-x64').asset
$webInputs = Get-ChildItem -LiteralPath "$checkout/src/web" -Recurse -File
$latestInput = ($webInputs | Sort-Object LastWriteTimeUtc | Select-Object -Last 1).LastWriteTimeUtc
Copy-Item -LiteralPath "$repo/src/web/dist" -Destination "$checkout/src/web/dist" -Recurse
(Get-Item -LiteralPath "$checkout/src/web/dist/index.html").LastWriteTimeUtc = $latestInput.AddSeconds(5)

function Publish-PairMember($build) {
    $member = (New-Item -ItemType Directory -Path (Join-Path $output $build)).FullName
    $stamp = Join-Path $member 'desktop-release.json'
    @{
        channel = 'stable'
        version = '1.2.3'
        build = $build
        platform = 'win-x64'
        commit = $commit
    } | ConvertTo-Json -Compress | Set-Content -LiteralPath $stamp -Encoding ASCII
    $publish = Join-Path $member 'publish'
    & dotnet publish "$checkout/src/Weavie.Win" -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true "-p:BuildNumber=$build" -p:PublicVersion=1.2.3 "-p:WeavieDesktopReleaseStamp=$stamp" -o $publish
    if ($LASTEXITCODE) { throw "Windows build $build failed to publish" }
    Push-Location $member
    try {
        & python "$checkout/.github/scripts/package_desktop.py" win-x64 $publish $stamp
        if ($LASTEXITCODE) { throw "Windows build $build failed to package" }
    } finally {
        Pop-Location
    }
}

Publish-PairMember 106
$services = Join-Path $checkout 'src/Weavie.Hosting/HostServices.cs'
$production = 'new DesktopReleaseSource(WeaviePaths.DesktopUpdateTrustDir, WeaviePaths.DesktopUpdateArchivesDir)'
$source = [IO.File]::ReadAllText($services)
if ([regex]::Matches($source, [regex]::Escape($production)).Count -ne 1) {
    throw 'The desktop pair fixture requires one desktop release source composition'
}
[IO.File]::WriteAllText($services, $source.Replace($production, 'new DesktopPairReleaseSource()'))
Copy-Item -LiteralPath @("$checkout/tests/native/DesktopPairReleaseSource.cs", "$checkout/tests/native/DesktopFixtureEvidence.cs") -Destination "$checkout/src/Weavie.Hosting/Desktop"
Publish-PairMember 104

& "$checkout/tests/native/windows-desktop-pair.ps1" -BaselineZip "$output/104/$asset" -TargetZip "$output/106/$asset"
