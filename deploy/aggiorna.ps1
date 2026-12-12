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

# Chiavi dei cookie di accesso: il sito le scrive qui, così un aggiornamento non fa scadere l'accesso di chi è collegato.
$chiavi = "$Cartella\config\chiavi-accesso"
if (-not (Test-Path $chiavi)) { New-Item -ItemType Directory -Path $chiavi | Out-Null }
icacls $chiavi /grant "IIS AppPool\$($Pool):(OI)(CI)M" /Q | Out-Null

# Diario Ruffini, lezioni registrate: ffmpeg (converte l'audio) e il modello Whisper "small" (trascrive in italiano) in C:\Previsio\strumenti.
# Si scaricano solo la prima volta; se il download non riesce la pubblicazione va avanti e il diario dice che manca.
$strumenti = "$Cartella\strumenti"
$ProgressPreference = 'SilentlyContinue'   # con la barra di avanzamento Invoke-WebRequest è lentissimo sui file grandi
try {
    $ffmpeg = "$strumenti\ffmpeg\ffmpeg.exe"
    if (-not (Test-Path $ffmpeg)) {
        New-Item -ItemType Directory -Force -Path "$strumenti\ffmpeg" | Out-Null
        $zip = Join-Path $env:TEMP 'ffmpeg-previsio.zip'; $dir = Join-Path $env:TEMP 'ffmpeg-previsio'
        Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip' -OutFile $zip
        if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
        Expand-Archive $zip -DestinationPath $dir -Force
        Copy-Item (Get-ChildItem $dir -Recurse -Filter 'ffmpeg.exe' | Select-Object -First 1).FullName $ffmpeg
        Remove-Item $zip, $dir -Recurse -Force -ErrorAction SilentlyContinue
        Write-Host 'ffmpeg per il diario Ruffini scaricato.'
    }
    $modello = "$strumenti\whisper\ggml-small.bin"
    if (-not (Test-Path $modello) -or (Get-Item $modello).Length -lt 400MB) {
        New-Item -ItemType Directory -Force -Path "$strumenti\whisper" | Out-Null
        Invoke-WebRequest -UseBasicParsing -Uri 'https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.bin' -OutFile "$modello.download"
        Move-Item "$modello.download" $modello -Force
        Write-Host 'Modello Whisper per il diario Ruffini scaricato.'
    }
    icacls $strumenti /grant "IIS AppPool\$($Pool):(OI)(CI)RX" /Q | Out-Null
    Write-Host ("Trascrizione audio del diario Ruffini pronta: ffmpeg {0}, modello {1:N0} MB." -f (Test-Path $ffmpeg), ((Get-Item $modello).Length / 1MB))
} catch { Write-Warning "Strumenti per l'audio del diario Ruffini non scaricati: $($_.Exception.Message)" }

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

# Chiave dello script Import-Movimenti.ps1 (movimenti bancari → Andamento reale del prospetto): se il segreto GitHub
# CHIAVE_MOVIMENTI è impostato la scrivo in appsettings.Production.json (Prospetto:ChiaveMovimenti), dopo una copia di sicurezza.
if ($env:CHIAVE_MOVIMENTI) {
    $fileConfig = "$Cartella\config\appsettings.Production.json"
    $conf = Get-Content $fileConfig -Raw -Encoding UTF8 | ConvertFrom-Json
    $attuale = if ($conf.PSObject.Properties['Prospetto']) { $conf.Prospetto.ChiaveMovimenti } else { $null }
    if ($attuale -ne $env:CHIAVE_MOVIMENTI) {
        Copy-Item $fileConfig "$fileConfig.$(Get-Date -Format 'yyyyMMdd-HHmmss').copia" -Force
        if (-not $conf.PSObject.Properties['Prospetto']) { $conf | Add-Member -NotePropertyName Prospetto -NotePropertyValue ([pscustomobject]@{}) }
        if ($conf.Prospetto.PSObject.Properties['ChiaveMovimenti']) { $conf.Prospetto.ChiaveMovimenti = $env:CHIAVE_MOVIMENTI }
        else { $conf.Prospetto | Add-Member -NotePropertyName ChiaveMovimenti -NotePropertyValue $env:CHIAVE_MOVIMENTI }
        [System.IO.File]::WriteAllText($fileConfig, ($conf | ConvertTo-Json -Depth 32), (New-Object System.Text.UTF8Encoding $false))
        Write-Host 'Chiave dello script dei movimenti bancari aggiornata nella configurazione.'
    }
}

# Account di posta per l'invio dei business plan: se i segreti GitHub POSTA_HOST, POSTA_UTENTE, POSTA_PASSWORD e POSTA_MITTENTE
# (facoltativo POSTA_PORTA, predefinita 587) sono impostati, li scrivo in appsettings.Production.json (sezione Posta), dopo una copia di sicurezza.
# Le credenziali non passano mai dal repository né dai log.
if ($env:POSTA_HOST -and $env:POSTA_MITTENTE -and $env:POSTA_PASSWORD) {
    $fileConfig = "$Cartella\config\appsettings.Production.json"
    $conf = Get-Content $fileConfig -Raw -Encoding UTF8 | ConvertFrom-Json
    $porta = if ($env:POSTA_PORTA) { [int]$env:POSTA_PORTA } else { 587 }
    $utente = if ($env:POSTA_UTENTE) { $env:POSTA_UTENTE } else { $env:POSTA_MITTENTE }
    $nuova = [pscustomobject]@{ Host = $env:POSTA_HOST; Porta = $porta; Ssl = $true; Utente = $utente; Password = $env:POSTA_PASSWORD; Mittente = $env:POSTA_MITTENTE }
    $attuale = if ($conf.PSObject.Properties['Posta']) { $conf.Posta | ConvertTo-Json -Compress } else { '' }
    if ($attuale -ne ($nuova | ConvertTo-Json -Compress)) {
        Copy-Item $fileConfig "$fileConfig.$(Get-Date -Format 'yyyyMMdd-HHmmss').copia" -Force
        if ($conf.PSObject.Properties['Posta']) { $conf.Posta = $nuova } else { $conf | Add-Member -NotePropertyName Posta -NotePropertyValue $nuova }
        [System.IO.File]::WriteAllText($fileConfig, ($conf | ConvertTo-Json -Depth 32), (New-Object System.Text.UTF8Encoding $false))
        Write-Host 'Account di posta aggiornato nella configurazione.'
    }
}

Import-Module WebAdministration
# Stop e Start del pool non sono istantanei: aspetta che il pool sia davvero fermo prima di copiare e riprova l'avvio
# finché IIS non lo accetta ("The service cannot accept control messages at this time" = pool ancora in arresto).
function Attendi-Pool([string]$stato, [int]$secondi = 60) {
    for ($i = 0; $i -lt $secondi; $i++) { if ((Get-WebAppPoolState -Name $Pool).Value -eq $stato) { return $true }; Start-Sleep 1 }
    return $false
}
if ((Get-WebAppPoolState -Name $Pool).Value -ne 'Stopped') {
    try { Stop-WebAppPool -Name $Pool } catch { Write-Warning "Arresto del pool: $($_.Exception.Message)" }
    if (-not (Attendi-Pool 'Stopped')) { Write-Warning 'Il pool non risulta fermo dopo 60 secondi: copio comunque.' }
}
try {
    robocopy "$Cartella\build\web" "$Cartella\web" /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Copia del sito non riuscita (robocopy $LASTEXITCODE)" }
} finally {
    $avviato = $false
    for ($t = 1; $t -le 10 -and -not $avviato; $t++) {
        try { if ((Get-WebAppPoolState -Name $Pool).Value -ne 'Started') { Start-WebAppPool -Name $Pool }; $avviato = Attendi-Pool 'Started' 15 }
        catch { Write-Host "Avvio del pool, tentativo ${t}: $($_.Exception.Message)"; Start-Sleep 3 }
    }
    if (-not $avviato) { throw "Il pool $Pool non riparte: avvialo a mano da Gestione IIS." }
}
$r = Invoke-WebRequest -Uri 'http://localhost/salute' -Headers @{ Host = 'previsio.cloud' } -UseBasicParsing -TimeoutSec 60
if ($r.Content -notmatch '"ok"') { throw "Il sito risponde ma non vede il database: $($r.Content)" }
Write-Host 'Previsio aggiornato.' -ForegroundColor Green
# robocopy esce con 1 quando ha copiato dei file: senza questo la pubblicazione risulterebbe fallita anche se è andata bene
exit 0
