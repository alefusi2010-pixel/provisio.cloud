# Installa (o aggiorna) Previsio sul VPS Windows OVH, accanto a tariffe.vip.
# Uso: PowerShell come Amministratore, nella cartella del repository:
#   Set-ExecutionPolicy -Scope Process Bypass -Force
#   .\deploy\installa.ps1
# Parametri facoltativi: -Cartella C:\Previsio  -SitoIIS previsio.cloud  -Dominio previsio.cloud  -DbTariffe Tariffe
# Si può rilanciare: ricompila, ripubblica e crea solo le tabelle mancanti. Non cancella mai tabelle né dati.
# Prima di toccare il database fa un backup COPY_ONLY di Previsio e del database di tariffe (dove oggi vivono le tabelle IFM).

param(
    [string]$Cartella = 'C:\Previsio',
    [string]$SitoIIS  = 'previsio.cloud',
    [string]$Dominio  = 'previsio.cloud',
    [string]$Istanza  = '.\SQLEXPRESS',
    [string]$DbTariffe = 'Tariffe'
)

$ErrorActionPreference = 'Stop'
$Pkg = Split-Path -Parent $PSScriptRoot
$Pool = 'Previsio'

function Passo($t) { Write-Host "`n== $t ==" -ForegroundColor Cyan }
function Ok($t) { Write-Host "   $t" -ForegroundColor Green }

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) { throw 'Apri PowerShell come Amministratore e rilancia lo script.' }
New-Item -ItemType Directory -Force -Path $Cartella, "$Cartella\config", "$Cartella\backup" | Out-Null
$log = "$Cartella\installazione-$(Get-Date -Format yyyyMMdd-HHmmss).log"
Start-Transcript -Path $log | Out-Null
Write-Host "Registro di questa installazione: $log"

Passo '1/7 Prerequisiti (già installati per tariffe.vip)'
if (-not (& { try { dotnet --list-runtimes 2>$null } catch { '' } } | Select-String 'Microsoft.AspNetCore.App 10\.')) { throw 'Manca il runtime ASP.NET Core 10: lancia prima deploy\installa.ps1 di tariffe-it.' }
if (-not (& { try { dotnet --list-sdks 2>$null } catch { '' } } | Select-String '^10\.')) { throw 'Manca l''SDK .NET 10: lancia prima deploy\installa.ps1 di tariffe-it.' }
if (-not (Get-Service -Name 'MSSQL$SQLEXPRESS' -ErrorAction SilentlyContinue)) { throw 'SQL Server Express non trovato.' }
Ok '.NET 10 e SQL Server Express presenti'

Passo '2/7 Configurazione'
$conf = "$Cartella\config\appsettings.Production.json"
if (-not (Test-Path $conf)) {
    $cs = "Server=$Istanza;Database=Previsio;Trusted_Connection=True;TrustServerCertificate=True"
    $orig = "Server=$Istanza;Database=$DbTariffe;Trusted_Connection=True;TrustServerCertificate=True"
    [pscustomobject]@{ ConnectionStrings = [pscustomobject]@{ Previsio = $cs; Origine = $orig } } | ConvertTo-Json -Depth 5 | Set-Content $conf -Encoding UTF8
    Ok "Creato $conf"
} else { Ok "Uso $conf" }

Passo '3/7 Compilazione'
Push-Location $Pkg
try {
    dotnet publish src\Previsio.Web\Previsio.Web.csproj -c Release -o "$Cartella\build\web" --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Compilazione del sito non riuscita' }
    dotnet publish src\Previsio.Importer\Previsio.Importer.csproj -c Release -r win-x64 --self-contained false -o "$Cartella\importer" --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Compilazione dell''importatore non riuscita' }
    dotnet run --project tests\Previsio.Verifiche -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Le verifiche automatiche non sono passate: niente pubblicazione.' }
} finally { Pop-Location }
$imp = "$Cartella\importer\Previsio.Importer.exe"
Ok 'Compilati e verificati'

Passo '4/7 Backup dei database'
icacls "$Cartella\backup" /grant 'NT Service\MSSQL$SQLEXPRESS:(OI)(CI)M' /T /Q | Out-Null   # SQL Server scrive i .bak con il suo account
& $imp backup --cartella "$Cartella\backup" --altri $DbTariffe
if ($LASTEXITCODE -ne 0) { throw 'Backup non riuscito: mi fermo prima di toccare il database.' }
Ok "Backup in $Cartella\backup"

Passo '5/7 Database (crea solo ciò che manca)'
Import-Module WebAdministration
if (-not (Test-Path "IIS:\AppPools\$Pool")) {
    New-WebAppPool -Name $Pool | Out-Null
    Set-ItemProperty "IIS:\AppPools\$Pool" -Name managedRuntimeVersion -Value ''
    Set-ItemProperty "IIS:\AppPools\$Pool" -Name startMode -Value 'AlwaysRunning'
}
& $imp db-init --utente-web "IIS APPPOOL\$Pool"
if ($LASTEXITCODE -ne 0) { throw 'Creazione delle tabelle non riuscita' }
$berpDati = "$Cartella\config\berp-dati"
if (Test-Path "$berpDati\*.json") {
    # prima una prova che annulla tutto alla fine, poi il caricamento vero solo se la prova è andata bene
    & $imp berp-dati --cartella $berpDati --simulazione
    if ($LASTEXITCODE -eq 0) { & $imp berp-dati --cartella $berpDati }
    if ($LASTEXITCODE -ne 0) { Write-Host "   Dati BERP non caricati: nessuna tabella modificata. Mandami il registro $log" -ForegroundColor Yellow }
} else { Write-Host "   Nessun dato BERP in $berpDati (le tabelle restano come sono)." -ForegroundColor Yellow }
& $imp ifm-copia --simulazione
if ($LASTEXITCODE -eq 0) { & $imp ifm-copia }
if ($LASTEXITCODE -ne 0) { Write-Host "   Copia delle tabelle IFM da $DbTariffe non riuscita: tariffe.vip resta com'è. Mandami il registro $log" -ForegroundColor Yellow }

Passo '6/7 IIS'
$web = "$Cartella\web"
if ((Get-WebAppPoolState -Name $Pool).Value -eq 'Started') { Stop-WebAppPool -Name $Pool; Start-Sleep 2 }
robocopy "$Cartella\build\web" $web /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "Copia del sito non riuscita (robocopy $LASTEXITCODE)" }
icacls $web /grant 'IIS_IUSRS:(OI)(CI)RX' /T /Q | Out-Null
# permessi solo sulla cartella (senza /T: sui file i flag (OI)(CI) non valgono e il file restava senza permessi),
# poi i file ereditano dalla cartella
icacls "$Cartella\config" /inheritance:r /grant 'BUILTIN\Administrators:(OI)(CI)F' 'NT AUTHORITY\SYSTEM:(OI)(CI)F' "IIS AppPool\$($Pool):(OI)(CI)R" /Q | Out-Null
Get-ChildItem "$Cartella\config" -Recurse -Force | ForEach-Object { icacls $_.FullName /reset /Q | Out-Null }
if (-not (Get-Website -Name $SitoIIS -ErrorAction SilentlyContinue)) {
    New-Website -Name $SitoIIS -PhysicalPath $web -ApplicationPool $Pool -HostHeader $Dominio -Port 80 | Out-Null
    New-WebBinding -Name $SitoIIS -Protocol http -Port 80 -HostHeader "www.$Dominio"
    Ok "Creato il sito IIS $SitoIIS (http, $Dominio e www.$Dominio)"
} else {
    Set-ItemProperty "IIS:\Sites\$SitoIIS" -Name physicalPath -Value $web
    Set-ItemProperty "IIS:\Sites\$SitoIIS" -Name applicationPool -Value $Pool
    Ok "Sito $SitoIIS aggiornato"
}
$cert = Get-ChildItem Cert:\LocalMachine\My | Where-Object { $_.Subject -match [regex]::Escape($Dominio) -and $_.NotAfter -gt (Get-Date) } | Sort-Object NotAfter -Descending | Select-Object -First 1
if ($cert -and -not (Get-WebBinding -Name $SitoIIS -Protocol https -HostHeader $Dominio)) {
    New-WebBinding -Name $SitoIIS -Protocol https -Port 443 -HostHeader $Dominio -SslFlags 1
    (Get-WebBinding -Name $SitoIIS -Protocol https -HostHeader $Dominio).AddSslCertificate($cert.Thumbprint, 'My')
    Ok "HTTPS attivo con il certificato $($cert.Subject)"
} elseif (-not $cert) { Write-Host "   Nessun certificato per $Dominio sul server: con Cloudflare usa la modalità SSL «Flexible» oppure installa un Origin Certificate di Cloudflare e rilancia." -ForegroundColor Yellow }
Start-WebAppPool -Name $Pool

Passo '7/7 Utenti'
$utenti = (& $imp utente --elenco | Out-String)
if (-not $utenti.Trim() -or $utenti -notmatch 'ADMIN') {
    Write-Host "   Crea il primo amministratore di Previsio (la password non compare a schermo, almeno 10 caratteri)."
    $u = Read-Host '   Nome utente (Invio per farlo più tardi)'
    if ($u) { & $imp utente --username $u --ruolo ADMIN }
    else { Write-Host "   Più tardi: & '$imp' utente --username nome --ruolo ADMIN" -ForegroundColor Yellow }
}

Write-Host "`nFatto. Apri https://$Dominio (IFM su /ifm, BERP su /berp)." -ForegroundColor Green
Write-Host "Controllo rapido: https://$Dominio/salute deve rispondere {""stato"":""ok""}."
Stop-Transcript | Out-Null
