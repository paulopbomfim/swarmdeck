#!/usr/bin/env bash
set -euo pipefail

# Instala ou atualiza o SwarmDeck.Server diretamente no runtime .NET 11 (systemd) na maquina Linux remota.
# Uso:
#   ./deploy/install-linux.sh
#   ./deploy/install-linux.sh --port 47821 --api-key "sua-chave" --public-url "https://swarmdeck.seudominio.com"

PORT="47821"
API_KEY=""
PUBLIC_URL=""
INSTALL_DIR="/opt/swarmdeck"
DATA_DIR="/var/lib/swarmdeck"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --port) PORT="$2"; shift 2 ;;
    --api-key) API_KEY="$2"; shift 2 ;;
    --public-url) PUBLIC_URL="$2"; shift 2 ;;
    --install-dir) INSTALL_DIR="$2"; shift 2 ;;
    --data-dir) DATA_DIR="$2"; shift 2 ;;
    *) echo "Parametro desconhecido: $1" >&2; exit 1 ;;
  esac
done

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
SUDO=""
if [[ "$(id -u)" -ne 0 ]]; then SUDO="sudo"; fi

DOTNET_BIN="$(command -v dotnet || true)"
if [[ -z "$DOTNET_BIN" ]]; then
  echo "ERRO: 'dotnet' nao encontrado no PATH. Instale o .NET 11 SDK/Runtime." >&2
  exit 1
fi

if [[ -z "$API_KEY" && -f "/etc/swarmdeck/swarmdeck.env" ]]; then
  API_KEY="$(grep -E '^SWARMDECK_API_KEY=' /etc/swarmdeck/swarmdeck.env | head -n1 | cut -d'=' -f2- || true)"
fi

if [[ -z "$API_KEY" ]]; then
  API_KEY="$(openssl rand -hex 32)"
  echo "==> Nova SWARMDECK_API_KEY gerada."
fi

$SUDO mkdir -p "$INSTALL_DIR/app" "$DATA_DIR" /etc/swarmdeck
$SUDO systemctl stop swarmdeck 2>/dev/null || true

echo "==> Publicando SwarmDeck.Server (Release, .NET 11)..."
TMP_OUT="$(mktemp -d)"
trap 'rm -rf "$TMP_OUT"' EXIT
"$DOTNET_BIN" publish "$REPO_ROOT/src/SwarmDeck.Server/SwarmDeck.Server.csproj" -c Release --self-contained false -o "$TMP_OUT"

$SUDO rm -rf "$INSTALL_DIR/app/"*
$SUDO cp -r "$TMP_OUT/." "$INSTALL_DIR/app/"

$SUDO tee /etc/swarmdeck/swarmdeck.env >/dev/null <<EOF
ASPNETCORE_ENVIRONMENT=Production
SWARMDECK_URL=http://0.0.0.0:$PORT
SWARMDECK_DB_PATH=$DATA_DIR/swarmdeck.db
SWARMDECK_API_KEY=$API_KEY
EOF
$SUDO chmod 600 /etc/swarmdeck/swarmdeck.env

$SUDO tee /etc/systemd/system/swarmdeck.service >/dev/null <<EOF
[Unit]
Description=SwarmDeck MCP & SignalR Server (.NET 11)
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
WorkingDirectory=$INSTALL_DIR/app
EnvironmentFile=/etc/swarmdeck/swarmdeck.env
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
for _ in $(seq 1 30); do
  if curl -fsS "http://127.0.0.1:$PORT/health" >/dev/null 2>&1; then
    curl -fsS "http://127.0.0.1:$PORT/health"
    echo ""
    break
  fi
  sleep 1
done

HOST_IP="$(hostname -I 2>/dev/null | awk '{print $1}')"
BASE_URL="${PUBLIC_URL:-http://${HOST_IP:-127.0.0.1}:$PORT}"
BASE_URL="${BASE_URL%/}"

cat <<EOF

============================================================
 SWARMDECK SERVER ATIVO (.NET 11 Runtime + systemd)!
============================================================
URL (Desktop > Config): $BASE_URL
SWARMDECK_API_KEY:      $API_KEY
SQLite WAL DB:          $DATA_DIR/swarmdeck.db
Logs:                   journalctl -u swarmdeck -f

Config JSON para clientes MCP:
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
