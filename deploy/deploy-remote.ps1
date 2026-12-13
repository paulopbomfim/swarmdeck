<#
.SYNOPSIS
    Publica o SwarmDeck.Server (framework-dependent para o runtime .NET 11) e faz deploy remoto via SSH + systemd.

.EXAMPLE
    # Deploy padrao (gera SWARMDECK_API_KEY automaticamente se ainda nao existir no servidor)
    .\deploy\deploy-remote.ps1 -HostName 192.168.1.50 -User ubuntu

.EXAMPLE
    # Deploy com chave SSH e dominio HTTPS (Caddy / Nginx)
    .\deploy\deploy-remote.ps1 -HostName vps.seudominio.com -User root -IdentityFile ~/.ssh/id_ed25519 -PublicUrl https://swarmdeck.seudominio.com

.EXAMPLE
    # Deploy definindo porta e API Key especificas
    .\deploy\deploy-remote.ps1 -HostName 192.168.1.50 -User ubuntu -Port 47821 -ApiKey "minha-chave-secreta"
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$HostName,

    [string]$User = "root",

    [int]$SshPort = 22,

    [string]$IdentityFile = "",

    [int]$Port = 47821,

    [string]$RemoteDir = "/opt/swarmdeck",

    [string]$DataDir = "/var/lib/swarmdeck",

    [string]$ApiKey = "",

    [string]$PublicUrl = ""
)

$ErrorActionPreference = "Stop"

function Assert-Tool([string]$name) {
    if (-not (Get-Command $name -ErrorAction SilentlyContinue)) {
        throw "Ferramenta obrigatoria nao encontrada no PATH: '$name'."
    }
}

function New-StrongApiKey {
    $bytes = New-Object byte[] 32
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    return ([BitConverter]::ToString($bytes) -replace "-", "").ToLowerInvariant()
}

function Invoke-Ssh([string]$remoteScript) {
    $unixScript = $remoteScript -replace "`r`n", "`n"
    $sshArgs = @("-p", $SshPort.ToString(), "-o", "StrictHostKeyChecking=accept-new")
    if (-not [string]::IsNullOrWhiteSpace($IdentityFile)) {
        $sshArgs += @("-i", $IdentityFile)
    }
    $sshArgs += @("$User@$HostName", "bash -s")

    $output = $unixScript | & ssh @sshArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Comando SSH falhou com codigo $LASTEXITCODE."
    }
    return $output
}

function Send-Scp([string]$localFile, [string]$remotePath) {
    $scpArgs = @("-P", $SshPort.ToString(), "-o", "StrictHostKeyChecking=accept-new")
    if (-not [string]::IsNullOrWhiteSpace($IdentityFile)) {
        $scpArgs += @("-i", $IdentityFile)
    }
    $scpArgs += @($localFile, "${User}@${HostName}:$remotePath")

    & scp @scpArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Upload SCP falhou com codigo $LASTEXITCODE."
    }
}

Assert-Tool "dotnet"
Assert-Tool "ssh"
Assert-Tool "scp"
Assert-Tool "tar"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$serverProj = Join-Path $repoRoot "src\SwarmDeck.Server\SwarmDeck.Server.csproj"
$tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("swarmdeck-deploy-" + [Guid]::NewGuid().ToString("N"))
$publishDir = Join-Path $tempDir "publish"
$archivePath = Join-Path $tempDir "swarmdeck-server.tar.gz"

New-Item -ItemType Directory -Path $publishDir -Force | Out-Null

try {
    Write-Host "==> Verificando acesso SSH e runtime .NET 11 em $User@$HostName`:$SshPort ..." -ForegroundColor Cyan
    $preflightScript = @"
set -euo pipefail
DOTNET_BIN="`$(command -v dotnet || true)"
if [ -z "`$DOTNET_BIN" ]; then
    echo "ERRO: 'dotnet' nao encontrado no PATH da maquina remota. Instale o ASP.NET Core Runtime 11." >&2
    exit 1
fi
if ! "`$DOTNET_BIN" --list-runtimes | grep -q "Microsoft.AspNetCore.App 11\."; then
    echo "ERRO: Runtime 'Microsoft.AspNetCore.App 11.x' nao encontrado. Runtimes instalados:" >&2
    "`$DOTNET_BIN" --list-runtimes >&2
    exit 1
fi
EXISTING_KEY=""
if [ -f "/etc/swarmdeck/swarmdeck.env" ]; then
    EXISTING_KEY=`$(grep -E '^SWARMDECK_API_KEY=' /etc/swarmdeck/swarmdeck.env | head -n1 | cut -d'=' -f2- || true)
fi
echo "DOTNET:`$DOTNET_BIN"
echo "KEY:`$EXISTING_KEY"
"@
    $preflightOut = Invoke-Ssh $preflightScript
    $dotnetLine = ($preflightOut | Where-Object { $_ -like "DOTNET:*" } | Select-Object -Last 1)
    $remoteDotnet = if ($dotnetLine) { $dotnetLine.Substring(7).Trim() } else { "/usr/bin/dotnet" }
    $existingKeyLine = ($preflightOut | Where-Object { $_ -like "KEY:*" } | Select-Object -Last 1)
    $existingKey = if ($existingKeyLine) { $existingKeyLine.Substring(4).Trim() } else { "" }

    Write-Host "==> Runtime remoto confirmado: $remoteDotnet (ASP.NET Core 11)" -ForegroundColor Green

    if ([string]::IsNullOrWhiteSpace($ApiKey)) {
        if (-not [string]::IsNullOrWhiteSpace($existingKey)) {
            $ApiKey = $existingKey
            Write-Host "==> Preservando SWARMDECK_API_KEY ja configurada em /etc/swarmdeck/swarmdeck.env." -ForegroundColor Green
        } else {
            $ApiKey = New-StrongApiKey
            Write-Host "==> Nova SWARMDECK_API_KEY gerada com 256 bits." -ForegroundColor Yellow
        }
    }

    Write-Host "==> Publicando SwarmDeck.Server (Release, framework-dependent .NET 11) ..." -ForegroundColor Cyan
    & dotnet publish $serverProj -c Release --self-contained false -o $publishDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish falhou com codigo $LASTEXITCODE."
    }

    Write-Host "==> Compactando artefatos publicados ..." -ForegroundColor Cyan
    & tar -czf $archivePath -C $publishDir .
    if ($LASTEXITCODE -ne 0) {
        throw "Falha ao compactar pacote tar.gz."
    }

    Write-Host "==> Enviando pacote para $HostName ..." -ForegroundColor Cyan
    Send-Scp $archivePath "/tmp/swarmdeck-server.tar.gz"

    Write-Host "==> Instalando em $RemoteDir/app e reiniciando servico systemd ..." -ForegroundColor Cyan
    $remoteDeployScript = @"
set -euo pipefail
SUDO=""
if [ "`$(id -u)" -ne 0 ]; then SUDO="sudo"; fi

`$SUDO mkdir -p "$RemoteDir/app" "$DataDir" /etc/swarmdeck
`$SUDO systemctl stop swarmdeck 2>/dev/null || true

`$SUDO rm -rf "$RemoteDir/app/"*
`$SUDO tar -xzf /tmp/swarmdeck-server.tar.gz -C "$RemoteDir/app"
rm -f /tmp/swarmdeck-server.tar.gz

`$SUDO tee /etc/swarmdeck/swarmdeck.env >/dev/null <<'ENVEOF'
ASPNETCORE_ENVIRONMENT=Production
SWARMDECK_URL=http://0.0.0.0:$Port
SWARMDECK_DB_PATH=$DataDir/swarmdeck.db
SWARMDECK_API_KEY=$ApiKey
ENVEOF
`$SUDO chmod 600 /etc/swarmdeck/swarmdeck.env

`$SUDO tee /etc/systemd/system/swarmdeck.service >/dev/null <<'UNITEOF'
[Unit]
Description=SwarmDeck MCP & SignalR Server (.NET 11)
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
WorkingDirectory=$RemoteDir/app
EnvironmentFile=/etc/swarmdeck/swarmdeck.env
ExecStart=$remoteDotnet $RemoteDir/app/SwarmDeck.Server.dll
Restart=always
RestartSec=3
LimitNOFILE=65536

[Install]
WantedBy=multi-user.target
UNITEOF

`$SUDO systemctl daemon-reload
`$SUDO systemctl enable --now swarmdeck

echo "Aguardando /health..."
for i in `$(seq 1 30); do
    if curl -fsS "http://127.0.0.1:$Port/health" >/dev/null 2>&1; then
        curl -fsS "http://127.0.0.1:$Port/health"
        echo ""
        exit 0
    fi
    sleep 1
done

echo "ERRO: servico swarmdeck nao respondeu em /health dentro de 30s. Ultimos logs:" >&2
`$SUDO journalctl -u swarmdeck -n 50 --no-pager >&2
exit 1
"@
    $healthOut = Invoke-Ssh $remoteDeployScript
    Write-Host ($healthOut -join "`n") -ForegroundColor Green

    $effectiveUrl = if (-not [string]::IsNullOrWhiteSpace($PublicUrl)) {
        $PublicUrl.TrimEnd('/')
    } else {
        "http://${HostName}:${Port}"
    }

    Write-Host ""
    Write-Host "============================================================" -ForegroundColor Cyan
    Write-Host " DEPLOY CONCLUIDO COM SUCESSO (.NET 11 Runtime + systemd)!" -ForegroundColor Green
    Write-Host "============================================================" -ForegroundColor Cyan
    Write-Host "URL do Servidor (Desktop > Config): $effectiveUrl"
    Write-Host "API Key (SWARMDECK_API_KEY):        $ApiKey"
    Write-Host "Banco SQLite WAL remoto:            $DataDir/swarmdeck.db"
    Write-Host "Logs remotos:                       journalctl -u swarmdeck -f"
    Write-Host ""
    Write-Host "Config JSON para clientes MCP (Antigravity / Claude / Cursor):" -ForegroundColor Yellow
    Write-Host @"
{
  "mcpServers": {
    "swarmdeck": {
      "url": "$effectiveUrl/mcp",
      "headers": {
        "Authorization": "Bearer $ApiKey"
      }
    }
  }
}
"@
}
finally {
    if (Test-Path $tempDir) {
        Remove-Item -Path $tempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
