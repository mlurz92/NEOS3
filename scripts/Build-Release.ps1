param([Parameter(Mandatory=$true)][string]$ExpectedSha)
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')
$root = (Get-Location).Path
$version = (Get-Content release/version.txt -Raw).Trim()
if ($version -notmatch '^\d+\.\d+\.\d+$' -or $ExpectedSha -notmatch '^[0-9a-f]{40}$') { throw 'Ungültige Versions- oder Commit-Angaben.' }
if ((git rev-parse HEAD).Trim() -ne $ExpectedSha) { throw 'Checkout stimmt nicht mit dem Merge-Commit überein.' }
function Run([scriptblock]$command) { & $command; if ($LASTEXITCODE -ne 0) { throw "Fehler aus Build- oder Testwerkzeug: $LASTEXITCODE" } }
$base = Join-Path $root 'release-out'
New-Item $base -ItemType Directory -ErrorAction Stop | Out-Null
$client=Join-Path $base 'client'; $server=Join-Path $base 'server'; $installer=Join-Path $base 'setup'
Run { dotnet run --project Checks -c Release }
Run { dotnet publish Desktop/NEOS.csproj -c Release -r win-x64 --self-contained '-p:RuntimeFrameworkVersion=10.0.11' "-p:InformationalVersion=$version+$ExpectedSha" -o $client }
Run { dotnet publish Server/Server.csproj -c Release -r win-x64 --self-contained '-p:RuntimeFrameworkVersion=10.0.11' "-p:InformationalVersion=$version+$ExpectedSha" -o $server }
$testfile=Join-Path $base 'neos-ui-smoke.txt'
$test=Start-Process (Join-Path $client 'NEOS.exe') -ArgumentList "--smoke-test `"$testfile`"" -PassThru
if (!$test.WaitForExit(45000)) { $test.Kill(); throw 'WPF-Testrun hat das Zeitlimit überschritten.' }
if (Test-Path $testfile) { Get-Content $testfile }
if ($test.ExitCode -ne 0 -or !((Test-Path $testfile) -and (@(Get-Content $testfile | Where-Object { $_ -like 'OK WPF:*' }).Count -eq 11))) { throw 'Windows-WPF-Prüfung nicht bestanden.' }
if (!(Select-String -Path $testfile -Pattern '^OK Navigation:' -Quiet)) { throw 'Windows-Navigationsprüfung nicht bestanden.' }
foreach ($folder in @($client,$server)) {
 Get-ChildItem $folder -Recurse -Filter *.pdb | Remove-Item
 if (Get-ChildItem $folder -Recurse -File | Where-Object { $_.Extension -in @('.sqlite','.sqlite3','.db','.pfx') -or $_.Name -eq 'clinic-demo.json' -or $_.DirectoryName -match '[\\/]Brand([\\/]|$)' }) { throw 'Nicht für das öffentliche Paket zugelassener Inhalt.' }
 "$version $ExpectedSha – vorläufiger Teststand" | Set-Content (Join-Path $folder 'BUILD.txt') -Encoding utf8
}
Copy-Item README.md $client
Copy-Item docs/IT-LAN-DEMO.md $server
$clientZip = Join-Path $base "NEOS3-Portable-$version-win-x64.zip"
$serverZip = Join-Path $base "NEOS3-Testserver-$version-win-x64.zip"
Compress-Archive -Path (Join-Path $client '*') -DestinationPath $clientZip
Compress-Archive -Path (Join-Path $server '*') -DestinationPath $serverZip
$shaFile = Join-Path $base 'client.payload.sha'
(Get-FileHash $clientZip -Algorithm SHA256).Hash | Set-Content $shaFile -Encoding utf8NoBOM
Run { dotnet publish Setup/Setup.csproj -c Release -r win-x64 --self-contained '-p:RuntimeFrameworkVersion=10.0.11' '-p:PublishSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' "-p:NeosPayload=$clientZip" "-p:NeosPayloadSha=$shaFile" "-p:InformationalVersion=$version+$ExpectedSha" -o $installer }
$outExe=Join-Path $base "NEOS3-Setup-$version-win-x64.exe"
Copy-Item (Join-Path $installer 'NEOS3-Setup.exe') $outExe
$setupSmoke=Join-Path $base 'neos-setup-smoke.txt'
Run { $p=Start-Process $outExe -ArgumentList "--smoke-test `"$setupSmoke`"" -PassThru; if (!$p.WaitForExit(90000)) { $p.Kill(); throw 'Setup-Testrun hat das Zeitlimit überschritten.' }; if ($p.ExitCode -ne 0) { throw 'Installationstest fehlgeschlagen.' }; $global:LASTEXITCODE=0 }
$testInstall=(Get-Content $setupSmoke -Raw).Trim()
if (!(Test-Path $testInstall) -or [IO.Path]::GetFileName($testInstall) -ne 'NEOS.exe') { throw 'Setup-Installation wurde nicht nachgewiesen.' }
foreach ($link in @('smoke-desktop','smoke-start')) {
 if (!(Test-Path (Join-Path $base "$link/NEOS3 Testversion.lnk"))) { throw "Setup-Verknüpfung fehlt: $link" }
}

Run { $p=Start-Process $outExe -ArgumentList "--smoke-test `"$setupSmoke`"" -PassThru; if (!$p.WaitForExit(90000)) { $p.Kill(); throw 'Setup-Wiederholung hat das Zeitlimit überschritten.' }; if ($p.ExitCode -ne 0) { throw 'Setup-Wiederholungsprüfung fehlgeschlagen.' }; $global:LASTEXITCODE=0 }
Get-ChildItem $base -File | Where-Object { $_.Extension -in @('.zip','.exe') } | Sort-Object Name |
 ForEach-Object { "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(),$_.Name } |
 Set-Content (Join-Path $base 'SHA256SUMS.txt') -Encoding utf8NoBOM
