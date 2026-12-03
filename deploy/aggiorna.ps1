# Aggiornamento automatico di Previsio dopo un merge su main (lo lancia il runner GitHub sul VPS).
# Compila, verifica, fa il backup del database, crea solo le tabelle mancanti e ripubblica il sito.
# Non cancella mai tabelle né dati. Tiene gli ultimi 10 backup automatici di Previsio.
param([string]$Cartella = 'C:\Previsio', [string]$Pool = 'Previsio')

$ErrorActionPreference = 'Stop'
$Pkg = Split-Path -Parent $PSScriptRoot
if (-not (Test-Path "$Cartella\config\appsettings.Production.json")) { throw "Previsio non è ancora installato: lancia prima deploy\installa.ps1 come Amministratore." }

Push-Location $Pkg
try {
    dotnet publish src\Previsio.Web\Previsio.Web.csproj -c Release -o "$Cartella\build\web" --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Compilazione del sito non riuscita' }
    dotnet publish src\Previsio.Importer\Previsio.Importer.csproj -c Release -r win-x64 --self-contained false -o "$Cartella\importer" --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Compilazione dell''importatore non riuscita' }
    dotnet run --project tests\Previsio.Verifiche -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Verifiche non superate: il sito resta alla versione di prima.' }
} finally { Pop-Location }

$imp = "$Cartella\importer\Previsio.Importer.exe"
& $imp backup --cartella "$Cartella\backup\automatici"
if ($LASTEXITCODE -ne 0) { throw 'Backup non riuscito: il database non è stato toccato.' }
Get-ChildItem "$Cartella\backup\automatici" -Filter 'Previsio-*.bak' | Sort-Object LastWriteTime -Descending | Select-Object -Skip 10 | Remove-Item -Force
& $imp db-init
if ($LASTEXITCODE -ne 0) { throw 'Aggiornamento delle tabelle non riuscito' }

# News fiscali: operazione pianificata ogni notte alle 2:30 (la ricrea a ogni pubblicazione, così punta sempre all'importatore attuale).
# Gira come SYSTEM, lo stesso account del runner che già usa il database per backup e db-init.
try {
    $azione = New-ScheduledTaskAction -Execute $imp -Argument 'news --origine notte' -WorkingDirectory "$Cartella\importer"
    $quando = New-ScheduledTaskTrigger -Daily -At '02:30'
    $regole = New-ScheduledTaskSettingsSet -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Minutes 30) -MultipleInstances IgnoreNew
    $chi = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    Register-ScheduledTask -TaskName 'Previsio - news fiscali' -Action $azione -Trigger $quando -Settings $regole -Principal $chi `
        -Description 'Scarica le news fiscali (Agenzia delle Entrate, MEF, Gazzetta Ufficiale, FiscoOggi) per il box del cruscotto di Previsio.' -Force | Out-Null
    Write-Host 'Operazione pianificata "Previsio - news fiscali" pronta (ogni notte alle 2:30).'
} catch { Write-Warning "Operazione pianificata delle news non registrata: $($_.Exception.Message)" }
# primo riempimento subito (se una fonte non risponde la pubblicazione va avanti lo stesso)
& $imp news --origine pubblicazione
if ($LASTEXITCODE -ne 0) { Write-Warning 'Aggiornamento delle news non riuscito: riprova dall''Archivio news o aspetta la notte.' }
$global:LASTEXITCODE = 0

# Chiave di Claude per il diario Ruffini: se il segreto GitHub ANTHROPIC_API_KEY è impostato, il workflow la passa qui
# e la scrivo in appsettings.Production.json (Ruffini:ChiaveApi), dopo una copia di sicurezza. Il riavvio qui sotto la fa leggere.
# La chiave non passa mai dal repository né dai log.
if ($env:RUFFINI_CHIAVE_API) {
    $fileConfig = "$Cartella\config\appsettings.Production.json"
    $conf = Get-Content $fileConfig -Raw -Encoding UTF8 | ConvertFrom-Json
    $attuale = if ($conf.PSObject.Properties['Ruffini']) { $conf.Ruffini.ChiaveApi } else { $null }
    if ($attuale -ne $env:RUFFINI_CHIAVE_API) {
        Copy-Item $fileConfig "$fileConfig.$(Get-Date -Format 'yyyyMMdd-HHmmss').copia" -Force
        if (-not $conf.PSObject.Properties['Ruffini']) { $conf | Add-Member -NotePropertyName Ruffini -NotePropertyValue ([pscustomobject]@{}) }
        if ($conf.Ruffini.PSObject.Properties['ChiaveApi']) { $conf.Ruffini.ChiaveApi = $env:RUFFINI_CHIAVE_API }
        else { $conf.Ruffini | Add-Member -NotePropertyName ChiaveApi -NotePropertyValue $env:RUFFINI_CHIAVE_API }
        [System.IO.File]::WriteAllText($fileConfig, ($conf | ConvertTo-Json -Depth 32), (New-Object System.Text.UTF8Encoding $false))
        Write-Host 'Chiave di Claude del diario Ruffini aggiornata nella configurazione.'
    }
}

Import-Module WebAdministration
if ((Get-WebAppPoolState -Name $Pool).Value -eq 'Started') { Stop-WebAppPool -Name $Pool; Start-Sleep 2 }
try {
    robocopy "$Cartella\build\web" "$Cartella\web" /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Copia del sito non riuscita (robocopy $LASTEXITCODE)" }
} finally { Start-WebAppPool -Name $Pool }
$r = Invoke-WebRequest -Uri 'http://localhost/salute' -Headers @{ Host = 'previsio.cloud' } -UseBasicParsing -TimeoutSec 60
if ($r.Content -notmatch '"ok"') { throw "Il sito risponde ma non vede il database: $($r.Content)" }
Write-Host 'Previsio aggiornato.' -ForegroundColor Green
# robocopy esce con 1 quando ha copiato dei file: senza questo la pubblicazione risulterebbe fallita anche se è andata bene
exit 0
