param([string]$OutDirectory=(Join-Path ([System.IO.Path]::GetTempPath()) ('neos-peer-ci-' + [Guid]::NewGuid().ToString('N'))))
$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '..')
try {
  $OutDirectory = [System.IO.Path]::GetFullPath($OutDirectory)
  if (Test-Path -LiteralPath $OutDirectory) { throw 'Ein neues Testverzeichnis ist erforderlich.' }
  $client = Join-Path $OutDirectory 'client'
  dotnet publish Desktop/NEOS.csproj -c Release -r win-x64 --self-contained '-p:RuntimeFrameworkVersion=10.0.11' -o $client
  if ($LASTEXITCODE -ne 0) { throw 'Windows-Testbuild fehlgeschlagen.' }
  function Invoke-Smoke([string]$mode,[string]$reportName,[string]$pattern,[int]$count) {
    $report = Join-Path $OutDirectory $reportName
    $p = Start-Process (Join-Path $client 'NEOS.exe') -ArgumentList "$mode `"$report`"" -PassThru
    if (!$p.WaitForExit(90000)) { $p.Kill(); throw "Zeitlimit für $mode" }
    if (!(Test-Path -LiteralPath $report)) { throw "Kein Prüfprotokoll für $mode" }
    $lines = @(Get-Content -LiteralPath $report)
    $lines | ForEach-Object { Write-Host $_ }
    if ($p.ExitCode -ne 0 -or @($lines | Where-Object { $_ -like $pattern }).Count -ne $count) {
      throw "Fehlgeschlagener Test: $mode"
    }
    return $lines
  }
  $normal = Invoke-Smoke '--smoke-test' 'neos-ui-smoke.txt' 'OK WPF:*' 11
  if (!($normal | Where-Object { $_ -like 'OK Seitenleiste:*' })) { throw 'Kontrastprüfung der Seitenleiste fehlt.' }
  Invoke-Smoke '--peer-window-smoke' 'neos-peer-ui-smoke.txt' 'OK Peer-WPF:*' 5
  $modules = Invoke-Smoke '--peer-modules-smoke' 'neos-peer-modules-smoke.txt' 'OK WPF:*' 11
  if (!($modules | Where-Object { $_ -like 'OK Peer-Fachmodule:*' })) { throw 'Direkter Schreibnachweis der Gegenstelle fehlt.' }
}
finally { Pop-Location }
