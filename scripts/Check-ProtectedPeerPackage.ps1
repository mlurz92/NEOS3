param(
 [Parameter(Mandatory=$true)][string]$ExpectedSha,
 [Parameter(Mandatory=$true)][string]$Client,
 [Parameter(Mandatory=$true)][string]$Scratch
)
$ErrorActionPreference='Stop'
Set-Location (Join-Path $PSScriptRoot '..')
if ($ExpectedSha -cnotmatch '^[0-9a-f]{40}$' -or (git rev-parse HEAD).Trim() -cne $ExpectedSha) {
 throw 'Der Test muss exakt den angegebenen Commit verpacken.'
}
$version=(Get-Content release/version.txt -Raw).Trim()
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Ungültige Testversion.' }
$client=(Get-Item -LiteralPath $Client).FullName
if (!(Test-Path -LiteralPath (Join-Path $client 'e_sqlcipher.dll')) -or
    !(Test-Path -LiteralPath (Join-Path $client 'NEOS.exe'))) {
 throw 'Geschütztes Windows-Programm oder SQLCipher-Laufzeit fehlt.'
}
$forbidden=@(Get-ChildItem -LiteralPath $client -Recurse -File | Where-Object {
 $_.Extension -in @('.sqlite','.sqlite3','.db','.dpapi','.pfx','.p12','.aes','.neosbackup') -or
 $_.Name -match '^(NEOS3?-?(Test)?Server|Server\.(dll|exe))' -or $_.Name -eq 'clinic-demo.json'
})
if ($forbidden.Count -gt 0) { throw 'Ein Programmserver, Schlüssel oder Datenbestand gehört nicht in das Peer-Paket.' }
New-Item $Scratch -ItemType Directory -ErrorAction Stop | Out-Null
$base=(Get-Item -LiteralPath $Scratch).FullName
$zip=Join-Path $base 'protected-peer.zip'
Compress-Archive -Path (Join-Path $client '*') -DestinationPath $zip
$digest=Join-Path $base 'payload.sha256'
(Get-FileHash $zip -Algorithm SHA256).Hash | Set-Content -LiteralPath $digest -Encoding utf8NoBOM
$setupDir=Join-Path $base 'setup'
$argsList=@('publish','Setup/Setup.csproj','-c','Release','-r','win-x64','--self-contained',
 '-p:RuntimeFrameworkVersion=10.0.11','-p:PublishSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true',
 '-p:NeosPeerPackage=true',"-p:NeosPayload=$zip","-p:NeosPayloadSha=$digest","-p:InformationalVersion=$version+$ExpectedSha",
 '-o',$setupDir)
dotnet @argsList
if ($LASTEXITCODE -ne 0) { throw 'Geschützter Installer konnte nicht gebaut werden.' }
$setup=Join-Path $setupDir 'NEOS3-Setup.exe'
$payloadReport=Join-Path $base 'neos-payload-digest.txt'
$d=Start-Process $setup -ArgumentList ('--package-digest "{0}"' -f $payloadReport) -PassThru
if (!$d.WaitForExit(90000)) { $d.Kill(); throw 'Prüfung des Installer-Payloads hat das Zeitlimit überschritten.' }
if ($d.ExitCode -ne 0 -or !(Test-Path -LiteralPath $payloadReport) -or
    (Get-Content -LiteralPath $payloadReport -Raw).Trim() -ine (Get-FileHash -LiteralPath $zip).Hash) {
 throw 'Installer enthält nicht das geprüfte portable Paket.'
}
$report=Join-Path $base 'neos-setup-smoke.txt'
for($i=0;$i -lt 2;$i++){
 if(Test-Path -LiteralPath $report){Remove-Item -LiteralPath $report}
 $p=Start-Process $setup -ArgumentList ('--smoke-test "{0}"' -f $report) -PassThru
 if (!$p.WaitForExit(90000)) { $p.Kill(); throw 'Geschützter Installer überschreitet das Zeitlimit.' }
 if ($p.ExitCode -ne 0 -or !(Test-Path -LiteralPath $report)) { throw 'Geschützte Testinstallation fehlgeschlagen.' }
 $installed=(Get-Content -LiteralPath $report -Raw).Trim()
 if (!(Test-Path -LiteralPath $installed) -or
     (Get-FileHash -LiteralPath $installed).Hash -cne (Get-FileHash -LiteralPath (Join-Path $client 'NEOS.exe')).Hash) {
  throw 'Installierte NEOS.exe entspricht nicht der geschützten geprüften EXE.'
 }
 foreach($folder in @('smoke-desktop','smoke-start')){
  if (!(Test-Path -LiteralPath (Join-Path $base "$folder/NEOS3 Peer-Test.lnk"))) {
   throw "Geschützte Verknüpfung fehlt: $folder."
  }
 }
}
$installedReport=Join-Path $base 'neos-protected-peer-smoke.txt'
$p=Start-Process $installed -ArgumentList ('--protected-peer-smoke "{0}"' -f $installedReport) -PassThru
if (!$p.WaitForExit(90000)) { $p.Kill(); throw 'Installierte Peer-Anwendung überschreitet das Zeitlimit.' }
if ($p.ExitCode -ne 0 -or !(Test-Path -LiteralPath $installedReport)) { throw 'Installierter Startpfad fehlgeschlagen.' }
$lines=@(Get-Content -LiteralPath $installedReport)
$lines | Write-Output
if (@($lines | Where-Object { $_ -like 'OK Geschützter Start:*' }).Count -ne 13) {
 throw 'Nativer Nachweis der installierten geschützten EXE ist unvollständig.'
}
Write-Output 'OK Geschütztes portables Peer-Paket ohne Server, wiederholbare Benutzerinstallation, geprüftes App-Icon und Desktop-/Startmenü-Verknüpfungen.'
