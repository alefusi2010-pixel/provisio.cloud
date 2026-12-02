# Attiva la pubblicazione automatica di Previsio: registra sul VPS un runner GitHub per il repository provisio.cloud.
# Da lanciare una volta sola, dopo deploy\installa.ps1, in PowerShell come Amministratore:
#   Set-ExecutionPolicy -Scope Process Bypass -Force
#   C:\Previsio\sorgente\deploy\registra-runner.ps1
# Il codice di registrazione lo dà GitHub: repository provisio.cloud → Settings → Actions → Runners → New self-hosted runner
# (è la stringa dopo --token nei comandi della pagina; vale un'ora e non va mandato a nessuno).
# Il runner di tariffe-it (C:\actions-runner) non viene toccato: questo è un secondo servizio, in C:\actions-runner-previsio.
param([string]$Cartella = 'C:\actions-runner-previsio')

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) { throw 'Apri PowerShell come Amministratore e rilancia lo script.' }
if (-not (Test-Path 'C:\Previsio\config\appsettings.Production.json')) { throw 'Prima installa Previsio con deploy\installa.ps1.' }
if (Get-Service -Name 'actions.runner.*provisio.cloud*' -ErrorAction SilentlyContinue) { Write-Host 'Il runner di provisio.cloud è già installato.' -ForegroundColor Green; return }

$sicuro = Read-Host 'Codice di registrazione del runner (non viene mostrato)' -AsSecureString
$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($sicuro)
try { $token = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr).Trim() } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
if (-not $token) { throw 'Codice vuoto.' }

New-Item -ItemType Directory -Force -Path $Cartella | Out-Null
Push-Location $Cartella
try {
    if (-not (Test-Path '.\config.cmd')) {
        $v = (Invoke-RestMethod 'https://api.github.com/repos/actions/runner/releases/latest' -UseBasicParsing).tag_name.TrimStart('v')
        Write-Host "Scarico il runner GitHub $v…"
        Invoke-WebRequest "https://github.com/actions/runner/releases/download/v$v/actions-runner-win-x64-$v.zip" -OutFile runner.zip -UseBasicParsing
        Expand-Archive runner.zip -DestinationPath . -Force
        Remove-Item runner.zip
    }
    # servizio Windows con i permessi di sistema: servono per IIS e per il database, come per il runner di tariffe
    .\config.cmd --unattended --url https://github.com/alefusi2010-pixel/provisio.cloud --token $token --name "$env:COMPUTERNAME-previsio" `
        --labels previsio-vps --runasservice --windowslogonaccount 'NT AUTHORITY\SYSTEM' --replace
    if ($LASTEXITCODE -ne 0) { throw 'Registrazione non riuscita: il codice potrebbe essere scaduto, generane uno nuovo e rilancia.' }
} finally { Pop-Location; $token = $null }
Write-Host "`nFatto. Su GitHub → provisio.cloud → Settings → Actions → Runners il runner deve risultare Idle." -ForegroundColor Green
Write-Host 'Da ora ogni merge su main aggiorna previsio.cloud (Actions → Pubblicazione). Si può lanciare anche a mano con Run workflow.'
