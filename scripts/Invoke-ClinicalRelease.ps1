param(
 [Parameter(Mandatory=$true)][string]$ExpectedSha,
 [Parameter(Mandatory=$true)][string]$Version,
 [Parameter(Mandatory=$true)][string]$EvidenceRoot,
 [Parameter(Mandatory=$true)][string]$BundleRoot,
 [Parameter(Mandatory=$true)][string]$ApproverPins,
 [switch]$Publish
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
Set-Location (Join-Path $PSScriptRoot '..')
$repo='mlurz92/NEOS3'
if ($ExpectedSha -cnotmatch '^[0-9a-f]{40}$' -or $Version -cnotmatch '^[1-9][0-9]{0,3}\.[0-9]{1,4}\.[0-9]{1,4}$') {
 throw 'Erwartet werden eine exakte Commit-ID und eine finale Versionskennung.'
}
$head=git rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $head.Trim() -cne $ExpectedSha) { throw 'Checkout unterscheidet sich vom erwarteten Commit.' }
if (@(git status --porcelain --untracked-files=no).Count -ne 0 -or $LASTEXITCODE -ne 0) {
 throw 'Auslieferungsprüfung verlangt einen unveränderten Checkout.'
}
if ($Version -cne (Get-Content release/version.txt -Raw).Trim()) { throw 'Release-Version gehört nicht zum ausgecheckten Commit.' }
function Copy-Regular([string]$Source,[string]$Target,[long]$MaxBytes) {
 $item=Get-Item -LiteralPath $Source
 if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
     $item.Length -le 0 -or $item.Length -gt $MaxBytes) { throw 'Abgewiesene Datei oder unzulässige Dateigröße.' }
 Copy-Item -LiteralPath $item.FullName -Destination $Target
}
function CertPin($Certificate) {
 if ($null -eq $Certificate) { throw 'Erwartetes Signaturzertifikat fehlt.' }
 return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($Certificate.RawData)).ToLowerInvariant()
}
function Confirm-Main {
 $branch=git symbolic-ref --quiet HEAD
 if ($LASTEXITCODE -ne 0 -or $branch.Trim() -cne 'refs/heads/main') {
  throw 'Veröffentlichung ist nur aus dem ausgecheckten Branch main zulässig.'
 }
 $tip=gh api "repos/$repo/git/ref/heads/main" --jq .object.sha
 if ($LASTEXITCODE -ne 0 -or $tip.Trim() -cne $ExpectedSha) { throw 'Der öffentliche Ziel-Commit auf main stimmt nicht überein.' }
}
function Confirm-VersionTag([string]$Tag) {
 $ref=gh api "repos/$repo/git/ref/tags/$Tag"
 if ($LASTEXITCODE -ne 0) { throw 'Ein vorab signierter Versionstag ist erforderlich.' }
 $object=($ref | ConvertFrom-Json).object
 if ($object.type -cne 'tag' -or $object.sha -cnotmatch '^[0-9a-f]{40}$') {
  throw 'Der Release braucht einen annotierten, signierten Versionstag.'
 }
 $rawTag=gh api "repos/$repo/git/tags/$($object.sha)"
 if ($LASTEXITCODE -ne 0) { throw 'Der signierte Versionstag konnte nicht gelesen werden.' }
 $tagObject=$rawTag | ConvertFrom-Json
 if (!$tagObject.verification.verified -or $tagObject.tag -cne $Tag -or
     $tagObject.object.type -cne 'commit' -or $tagObject.object.sha -cne $ExpectedSha) {
  throw 'Versionstag ist nicht verifiziert oder verweist auf einen anderen Commit.'
 }
}
$roles=@('clinical','clinic_it','data_protection','signed_distribution')
$pins=Get-Content -LiteralPath $ApproverPins -Raw | ConvertFrom-Json -AsHashtable
if ($null -eq $pins -or $pins.Count -ne 5) { throw 'Fünf getrennte, von der Klinik verwaltete Zertifikatspins fehlen.' }
foreach($name in ($roles+@('code_signing'))){
 if (!$pins.Contains($name) -or $pins[$name] -isnot [string] -or $pins[$name] -cnotmatch '^[a-f0-9]{64}$') {
  throw 'Ungültiger Zertifikatspin für den Freigabepfad.'
 }
}
if (@($pins.Values | Sort-Object -Unique).Count -ne 5) { throw 'Freigaben und Code-Signatur müssen getrennt sein.' }

$evidence=(Get-Item -LiteralPath $EvidenceRoot).FullName
$bundle=(Get-Item -LiteralPath $BundleRoot).FullName
$portable="NEOS3-Portable-$Version-win-x64.zip"
$installer="NEOS3-Setup-$Version-win-x64.exe"
if (@(Get-ChildItem -LiteralPath $bundle -Force).Count -ne 2) { throw 'Genau zwei Auslieferungspakete erwartet.' }
$stage=Join-Path ([IO.Path]::GetTempPath()) ('neos-clinical-'+[Guid]::NewGuid().ToString('N'))
New-Item $stage -ItemType Directory -ErrorAction Stop | Out-Null
try{
 $pack=Join-Path $stage 'bundle'
 New-Item $pack -ItemType Directory -ErrorAction Stop | Out-Null
 $manifest=Join-Path $stage 'release-signed.json'
 $matrix=Join-Path $stage 'decision-matrix.json'
 Copy-Regular (Join-Path $evidence 'release-signed.json') $manifest 65536
 Copy-Regular (Join-Path $evidence 'decision-matrix.json') $matrix 2000000
 Copy-Regular (Join-Path $bundle $portable) (Join-Path $pack $portable) 420000000
 Copy-Regular (Join-Path $bundle $installer) (Join-Path $pack $installer) 300000000

 Add-Type -AssemblyName System.Security.Cryptography.Pkcs
 $manifestBytes=[IO.File]::ReadAllBytes($manifest)
 $manifestHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($manifestBytes))
 foreach($role in $roles){
  $signature=Join-Path $stage "$role.p7s"
  Copy-Regular (Join-Path $evidence "$role.p7s") $signature 128000
  $content=[System.Security.Cryptography.Pkcs.ContentInfo]::new($manifestBytes)
  $cms=[System.Security.Cryptography.Pkcs.SignedCms]::new($content,$true)
  $cms.Decode([IO.File]::ReadAllBytes($signature))
  if (!$cms.Detached -or $cms.SignerInfos.Count -ne 1 -or
      [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($cms.ContentInfo.Content)) -cne $manifestHash) {
   throw "Nachweis für $role ist nicht eindeutig an das Freigabemanifest gebunden."
  }
  $cms.CheckSignature($false)
  if ((CertPin $cms.SignerInfos[0].Certificate) -cne $pins[$role]) { throw "Unerwarteter Aussteller für $role." }
 }

 $client=Join-Path $stage 'NEOS.exe'
 $declared=python acceptance/release_gate.py --manifest $manifest --matrix $matrix --evidence $evidence --bundle $pack --commit $ExpectedSha --version $Version --extract-client $client
 if ($LASTEXITCODE -ne 0) { throw 'Commit-, Paket- oder Abnahmeprüfung fehlgeschlagen.' }
 $hashes=$declared | ConvertFrom-Json -AsHashtable
 foreach($file in @($client,(Join-Path $pack $installer))){
  $signature=Get-AuthenticodeSignature -LiteralPath $file
  if ($signature.Status -ne 'Valid' -or $null -eq $signature.TimeStamperCertificate -or
      (CertPin $signature.SignerCertificate) -cne $pins['code_signing']) {
   throw 'EXE oder Installer ist nicht gültig vom freigegebenen Code-Signer mit Zeitstempel signiert.'
  }
 }
 # This signed installer only reports its embedded bytes; no installation and no patient data.
 $payloadReport=Join-Path $stage 'neos-payload-digest.txt'
 $process=Start-Process (Join-Path $pack $installer) -ArgumentList ('--package-digest "{0}"' -f $payloadReport) -PassThru
 if (!$process.WaitForExit(90000)) { $process.Kill(); throw 'Installer-Prüfung hat das Zeitlimit überschritten.' }
 if ($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath $payloadReport) -or
     (Get-Content -LiteralPath $payloadReport -Raw).Trim() -cne $hashes[$portable]) {
  throw 'Der signierte Installer enthält nicht das signierte geprüfte Portable-Paket.'
 }
 if (!$Publish) {
  Write-Output 'Commit, klinische Belege, vier getrennte Freigaben, beide Authenticode-Signaturen und Installer-Payload verifiziert. Nichts veröffentlicht.'
  return
 }

 Confirm-Main
 $checksums='SHA256SUMS.txt'
 $lines=@(@($portable,$installer) | Sort-Object | ForEach-Object {"$($hashes[$_])  $_"})
 $lines | Set-Content -LiteralPath (Join-Path $pack $checksums) -Encoding utf8NoBOM
 $tag="v$Version"
 Confirm-VersionTag $tag
 gh release create $tag --repo $repo --verify-tag --target $ExpectedSha --title "NEOS3 $Version" --notes "NEOS3 Peer · freigegebener Windows-Build $ExpectedSha" --draft
 if ($LASTEXITCODE -ne 0) { throw 'Release-Entwurf nicht erstellt; ein bestehender Release wird nicht verändert.' }
 foreach($name in @($portable,$installer,$checksums)){
  gh release upload $tag (Join-Path $pack $name) --repo $repo
  if ($LASTEXITCODE -ne 0) { throw 'Upload fehlgeschlagen. Der Release bleibt ein Entwurf.' }
 }
 $raw=gh api "repos/$repo/releases/tags/$tag"
 if ($LASTEXITCODE -ne 0) { throw 'Release-Entwurf nicht verifizierbar.' }
 $release=$raw | ConvertFrom-Json
 if (!$release.draft -or $release.prerelease -or $release.target_commitish -cne $ExpectedSha -or @($release.assets).Count -ne 3) {
  throw 'Release-Status oder Asset-Satz unerwartet. Nichts veröffentlichen.'
 }
 foreach($name in @($portable,$installer,$checksums)){
  $asset=@($release.assets | Where-Object name -CEQ $name)
  $sha=(Get-FileHash -LiteralPath (Join-Path $pack $name) -Algorithm SHA256).Hash.ToLowerInvariant()
  if ($asset.Count -ne 1 -or $asset[0].digest -cne "sha256:$sha") { throw 'GitHub-Asset entspricht nicht der geprüften Datei. Entwurf bleibt gesperrt.' }
 }
 Confirm-Main
 Confirm-VersionTag $tag
 gh release edit $tag --repo $repo --draft=false --latest
 if ($LASTEXITCODE -ne 0) { throw 'Veröffentlichung wurde nicht bestätigt.' }
 $result=gh release view $tag --repo $repo --json url,isDraft,isPrerelease,targetCommitish
 if ($LASTEXITCODE -ne 0) { throw 'Veröffentlichung nicht abschließend verifizierbar.' }
 $published=$result | ConvertFrom-Json
 if ($published.isDraft -or $published.isPrerelease -or $published.targetCommitish -cne $ExpectedSha) {
  throw 'GitHub hat den finalen Releasezustand nicht bestätigt.'
 }
 Write-Output $published.url
}finally{
 Remove-Item -LiteralPath $stage -Recurse -Force
}
