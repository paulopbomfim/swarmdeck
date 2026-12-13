#!/usr/bin/env bash
set -euo pipefail

# Deploy / atualizacao do SwarmDeck.Server diretamente no runtime .NET 11 em Debian 13 (Trixie) / Proxmox LXC.
#
# Primeira instalacao (dentro do container LXC):
#   bash deploy/deploy-debian.sh
#
# Atualizacoes futuras (faz git pull, republica e reinicia preservando SQLite e API Key):
#   bash deploy/deploy-debian.sh --update
#
# Opcoes:
#   --port <porta>         Porta HTTP do servidor (padrao: 47821)
#   --api-key <chave>      Define manualmente SWARMDECK_API_KEY (padrao: preserva existente ou gera 256 bits)
#   --public-url <url>     URL publica HTTPS para exibir no JSON MCP (ex.: https://swarmdeck.seudominio.com)
#   --repo <url-git>       URL do repositorio caso rode o script fora de um clone local
#   --update               Executa git pull --ff-only antes de publicar
#   --install-dir <dir>    Diretorio de instalacao (padrao: /opt/swarmdeck)
#   --data-dir <dir>       Diretorio do banco SQLite WAL (padrao: /var/lib/swarmdeck)

PORT=""
DEFAULT_PORT="47821"
API_KEY=""
PUBLIC_URL=""
REPO_URL="https://github.com/paulopbomfim/swarmdeck.git"
DO_UPDATE="false"
INSTALL_DIR="/opt/swarmdeck"
DATA_DIR="/var/lib/swarmdeck"
ENV_DIR="/etc/swarmdeck"
ENV_FILE="$ENV_DIR/swarmdeck.env"
SERVICE_USER="swarmdeck"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --port) PORT="$2"; shift 2 ;;
    --api-key) API_KEY="$2"; shift 2 ;;
    --public-url) PUBLIC_URL="$2"; shift 2 ;;
    --repo) REPO_URL="$2"; shift 2 ;;
    --update) DO_UPDATE="true"; shift ;;
    --install-dir) INSTALL_DIR="$2"; shift 2 ;;
    --data-dir) DATA_DIR="$2"; shift 2 ;;
    -h|--help)
      sed -n '4,19p' "$0" | sed 's/^# \?//'
      exit 0
      ;;
    *) echo "Parametro desconhecido: $1" >&2; exit 1 ;;
  esac
done

SUDO=""
if [[ "$(id -u)" -ne 0 ]]; then
  command -v sudo >/dev/null 2>&1 || { echo "ERRO: execute como root ou instale 'sudo'." >&2; exit 1; }
  SUDO="sudo"
fi

echo "==> [1/6] Verificando pre-requisitos Debian 13 (Trixie)..."
export DEBIAN_FRONTEND=noninteractive
$SUDO apt-get update -qq
$SUDO apt-get install -y -qq \
  ca-certificates \
  curl \
  git \
  openssl \
  tzdata \
  libc6 \
  libgcc-s1 \
  libgssapi-krb5-2 \
  libicu76 \
  libssl3t64 \
  libstdc++6

echo "==> [2/6] Verificando .NET 11 SDK/Runtime (acessivel ao servico)..."
SYSTEM_DOTNET_ROOT="/usr/local/share/dotnet"
export PATH="$SYSTEM_DOTNET_ROOT:/usr/local/bin:/usr/bin:$PATH"

DOTNET_BIN=""
for CANDIDATE in "/usr/local/share/dotnet/dotnet" "/usr/share/dotnet/dotnet" "/usr/bin/dotnet"; do
  if [[ -x "$CANDIDATE" ]] && "$CANDIDATE" --list-sdks 2>/dev/null | grep -qE '^11\.'; then
    DOTNET_BIN="$CANDIDATE"
    break
  fi
done

if [[ -z "$DOTNET_BIN" ]]; then
  echo "==> Instalando .NET 11 em $SYSTEM_DOTNET_ROOT via dotnet-install.sh oficial..."
  INSTALLER="$(mktemp)"
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o "$INSTALLER"
  $SUDO bash "$INSTALLER" --channel 11.0 --install-dir "$SYSTEM_DOTNET_ROOT"
  rm -f "$INSTALLER"
  $SUDO ln -sf "$SYSTEM_DOTNET_ROOT/dotnet" /usr/local/bin/dotnet
  DOTNET_BIN="/usr/local/bin/dotnet"
fi

DOTNET_ROOT="$(dirname "$(readlink -f "$DOTNET_BIN")")"
export DOTNET_ROOT
echo "==> dotnet pronto: $DOTNET_BIN ($("$DOTNET_BIN" --version))"

echo "==> [3/6] Preparando codigo-fonte..."
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
CANDIDATE_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"

if [[ -f "$CANDIDATE_ROOT/src/SwarmDeck.Server/SwarmDeck.Server.csproj" ]]; then
  REPO_ROOT="$CANDIDATE_ROOT"
  if [[ "$DO_UPDATE" == "true" ]]; then
    echo "==> Atualizando repositorio local (git pull --ff-only)..."
    git -C "$REPO_ROOT" pull --ff-only
  fi
else
  REPO_ROOT="$INSTALL_DIR/repo"
  $SUDO mkdir -p "$INSTALL_DIR"
  if [[ -d "$REPO_ROOT/.git" ]]; then
    echo "==> Atualizando $REPO_ROOT..."
    git -C "$REPO_ROOT" pull --ff-only
  else
    echo "==> Clonando $REPO_URL em $REPO_ROOT..."
    $SUDO git clone "$REPO_URL" "$REPO_ROOT"
    if [[ -n "$SUDO" ]]; then
      $SUDO chown -R "$(id -u):$(id -g)" "$REPO_ROOT"
    fi
  fi
fi

echo "==> [4/6] Configurando usuario, diretorios e SWARMDECK_API_KEY..."
if ! id -u "$SERVICE_USER" >/dev/null 2>&1; then
  $SUDO useradd --system --no-create-home --shell /usr/sbin/nologin "$SERVICE_USER"
fi

if [[ -z "$PORT" && -f "$ENV_FILE" ]]; then
  EXISTING_URL="$($SUDO grep -E '^SWARMDECK_URL=' "$ENV_FILE" | head -n1 | cut -d'=' -f2- || true)"
  if [[ "$EXISTING_URL" =~ :([0-9]+)$ ]]; then
    PORT="${BASH_REMATCH[1]}"
  fi
fi
PORT="${PORT:-$DEFAULT_PORT}"

if [[ -z "$API_KEY" && -f "$ENV_FILE" ]]; then
  API_KEY="$($SUDO grep -E '^SWARMDECK_API_KEY=' "$ENV_FILE" | head -n1 | cut -d'=' -f2- || true)"
  if [[ -n "$API_KEY" ]]; then
    echo "==> Preservando SWARMDECK_API_KEY ja configurada em $ENV_FILE."
  fi
fi

if [[ -z "$API_KEY" ]]; then
  API_KEY="$(openssl rand -hex 32)"
  echo "==> Nova SWARMDECK_API_KEY gerada (256 bits)."
fi

$SUDO mkdir -p "$INSTALL_DIR/app" "$DATA_DIR" "$ENV_DIR"
$SUDO chown -R "$SERVICE_USER:$SERVICE_USER" "$DATA_DIR"

$SUDO tee "$ENV_FILE" >/dev/null <<EOF
ASPNETCORE_ENVIRONMENT=Production
DOTNET_ROOT=$DOTNET_ROOT
SWARMDECK_URL=http://0.0.0.0:$PORT
SWARMDECK_DB_PATH=$DATA_DIR/swarmdeck.db
SWARMDECK_API_KEY=$API_KEY
EOF
$SUDO chown root:"$SERVICE_USER" "$ENV_FILE"
$SUDO chmod 640 "$ENV_FILE"

echo "==> [5/6] Publicando SwarmDeck.Server (Release, .NET 11 framework-dependent)..."
TMP_OUT="$(mktemp -d)"
trap 'rm -rf "$TMP_OUT"' EXIT
DOTNET_CLI_TELEMETRY_OPTOUT=1 "$DOTNET_BIN" publish \
  "$REPO_ROOT/src/SwarmDeck.Server/SwarmDeck.Server.csproj" \
  -c Release \
  --self-contained false \
  -o "$TMP_OUT"

$SUDO systemctl stop swarmdeck 2>/dev/null || true
$SUDO rm -rf "$INSTALL_DIR/app/"*
$SUDO cp -r "$TMP_OUT/." "$INSTALL_DIR/app/"
$SUDO chmod 755 "$INSTALL_DIR" "$INSTALL_DIR/app"
$SUDO chmod -R a+rX,go-w "$INSTALL_DIR/app"
$SUDO chown -R root:"$SERVICE_USER" "$INSTALL_DIR/app"

echo "==> [6/6] Instalando e iniciando servico systemd (swarmdeck.service)..."
$SUDO tee /etc/systemd/system/swarmdeck.service >/dev/null <<EOF
[Unit]
Description=SwarmDeck MCP & SignalR Server (.NET 11)
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
User=$SERVICE_USER
Group=$SERVICE_USER
WorkingDirectory=$INSTALL_DIR/app
EnvironmentFile=$ENV_FILE
ExecStart=$DOTNET_BIN $INSTALL_DIR/app/SwarmDeck.Server.dll
Restart=always
RestartSec=3
LimitNOFILE=65536

[Install]
WantedBy=multi-user.target
EOF

$SUDO systemctl daemon-reload
$SUDO systemctl enable --now swarmdeck

echo "==> Aguardando /health em http://127.0.0.1:$PORT/health ..."
HEALTHY="false"
for _ in $(seq 1 30); do
  if curl -fsS "http://127.0.0.1:$PORT/health" >/dev/null 2>&1; then
    curl -fsS "http://127.0.0.1:$PORT/health"
    echo ""
    HEALTHY="true"
    break
  fi
  sleep 1
done

if [[ "$HEALTHY" != "true" ]]; then
  echo "ERRO: servico swarmdeck nao respondeu em /health dentro de 30s. Ultimos logs:" >&2
  $SUDO journalctl -u swarmdeck -n 50 --no-pager >&2
  exit 1
fi

LXC_IP="$(hostname -I 2>/dev/null | awk '{print $1}')"
BASE_URL="${PUBLIC_URL:-http://${LXC_IP:-127.0.0.1}:$PORT}"
BASE_URL="${BASE_URL%/}"

cat <<EOF

============================================================
 SWARMDECK SERVER ATIVO (Debian 13 LXC · .NET 11 + systemd)
============================================================
URL (Desktop > Config): $BASE_URL
SWARMDECK_API_KEY:      $API_KEY
SQLite WAL DB:          $DATA_DIR/swarmdeck.db
Status:                 systemctl status swarmdeck
Logs ao vivo:           journalctl -u swarmdeck -f

Config JSON para clientes MCP (Antigravity / Claude / Cursor):
{
  "mcpServers": {
    "swarmdeck": {
      "url": "$BASE_URL/mcp",
      "headers": {
        "Authorization": "Bearer $API_KEY"
      }
    }
  }
}
EOF
