# Deploy Remoto (.NET 11 Runtime) & Conexão MCP — SwarmDeck

O **SwarmDeck.Server** roda diretamente no **ASP.NET Core Runtime 11** em uma máquina remota (VPS Linux, servidor LAN, Windows Server ou Tailscale), enquanto você acompanha tudo pelo **SwarmDeck.Desktop** (Avalonia) e conecta agentes via **MCP Streamable HTTP**.

---

## 1. Subindo o `SwarmDeck.Server` na máquina remota

### Pré-requisito na máquina remota
Ter o **ASP.NET Core Runtime 11** instalado (`dotnet --list-runtimes` deve exibir `Microsoft.AspNetCore.App 11.x`).

### Opção 1 — Deploy automático em 1 comando do seu Windows via SSH (`deploy-remote.ps1`)
Verifica o runtime `.NET 11` remoto, publica `SwarmDeck.Server` (*framework-dependent*), gera (ou preserva) `SWARMDECK_API_KEY`, instala `swarmdeck.service` no `systemd`, testa `/health` e imprime o JSON MCP pronto:
```powershell
# Padrão
.\deploy\deploy-remote.ps1 -HostName <IP-OU-DOMINIO> -User ubuntu

# Com chave SSH e domínio HTTPS (Caddy/Nginx)
.\deploy\deploy-remote.ps1 -HostName vps.seudominio.com -User root -IdentityFile ~/.ssh/id_ed25519 -PublicUrl https://swarmdeck.seudominio.com
```

### Opção 2 — Rodando o instalador direto na máquina Linux remota (`install-linux.sh`)
```bash
chmod +x deploy/install-linux.sh
./deploy/install-linux.sh --port 47821 --public-url "https://swarmdeck.seudominio.com"
```

### Opção 3 — Publicação manual (.NET 11 em Linux ou Windows remoto)
```powershell
dotnet publish src/SwarmDeck.Server/SwarmDeck.Server.csproj -c Release --self-contained false -o ./publish-server
```
Copie `./publish-server` para a máquina remota e execute:

**Linux:**
```bash
export ASPNETCORE_ENVIRONMENT="Production"
export SWARMDECK_URL="http://0.0.0.0:47821"
export SWARMDECK_DB_PATH="/var/lib/swarmdeck/swarmdeck.db"
export SWARMDECK_API_KEY="sua-chave-secreta-forte"
dotnet ./SwarmDeck.Server.dll
```

**Windows (PowerShell):**
```powershell
$env:ASPNETCORE_ENVIRONMENT="Production"
$env:SWARMDECK_URL="http://0.0.0.0:47821"
$env:SWARMDECK_DB_PATH="C:\ProgramData\SwarmDeck\swarmdeck.db"
$env:SWARMDECK_API_KEY="sua-chave-secreta-forte"
dotnet .\SwarmDeck.Server.dll
```

### Comandos úteis no servidor Linux (`systemd`)
```bash
sudo systemctl status swarmdeck
sudo journalctl -u swarmdeck -f
sudo systemctl restart swarmdeck
```

### HTTPS via Proxy Reverso (Caddy / Nginx / Cloudflare Tunnel / Tailscale)
O servidor já vem configurado com `UseForwardedHeaders()` (`X-Forwarded-For`, `X-Forwarded-Proto`) e SignalR KeepAlive. Exemplo mínimo em [deploy/Caddyfile.example](../deploy/Caddyfile.example):
```caddyfile
swarmdeck.seudominio.com {
    reverse_proxy 127.0.0.1:47821
}
```
*(Ou use **Tailscale** na máquina remota e conecte diretamente por `http://<ip-tailscale>:47821` sem abrir portas públicas.)*

---

## 2. Conectando o `SwarmDeck.Desktop` ao servidor remoto

1. Abra o app desktop:
   ```powershell
   dotnet run --project src/SwarmDeck.Desktop
   ```
2. No rodapé da barra lateral esquerda, clique em **⚙ Config**.
3. Informe:
   - **URL do Servidor:** ex. `https://swarmdeck.seudominio.com` ou `http://192.168.1.50:47821`
   - **API Key (Bearer):** a mesma `SWARMDECK_API_KEY` configurada na máquina remota
4. Clique em **Testar Conexão** e depois em **Salvar e Conectar**.
   - As configurações ficam salvas em `%LocalAppData%\SwarmDeck\client-settings.json`.

---

## 3. Conectando Agentes MCP ao servidor remoto

No cliente MCP (Antigravity, Claude Code, Cursor, VS Code), adicione:

```json
{
  "mcpServers": {
    "swarmdeck": {
      "url": "https://swarmdeck.seudominio.com/mcp",
      "headers": {
        "Authorization": "Bearer sua-chave-secreta-forte"
      }
    }
  }
}
```

> **Dica:** no modal **⚙ Config** do `SwarmDeck.Desktop`, o botão **📋 Copiar Config MCP** gera esse JSON pronto com a URL e o header Bearer configurados.

---

## 4. Ferramentas MCP Disponíveis (19 Tools)

| Categoria | MCP Tools |
| :--- | :--- |
| **Presença** | `register_agent`, `agent_heartbeat`, `list_agents` |
| **Fila & Execução** | `list_tasks`, `get_task`, `get_next_ready_task`, `claim_task`, `release_task`, `update_task_progress`, `complete_task` |
| **Planejamento & DAG** | `create_task`, `add_dependency`, `remove_dependency` |
| **Observabilidade** | `append_execution_log`, `attach_artifact`, `record_usage_metrics`, `get_board_snapshot` |
| **Human-in-the-Loop** | `post_comment`, `request_human_review` |

### MCP Resources (Somente Leitura)
- `swarmdeck://board/overview`
- `swarmdeck://agents/roster`
- `swarmdeck://tasks/ready`
- `swarmdeck://hitl/pending`
