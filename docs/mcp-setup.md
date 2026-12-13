# Deploy em Proxmox LXC (Debian 13) & Conexão MCP — SwarmDeck

O **SwarmDeck.Server** roda diretamente no **runtime .NET 11** em um container **LXC Debian 13 (Trixie)** no Proxmox usando `systemd`, enquanto você opera visualmente pelo **SwarmDeck.Desktop** (Avalonia) e conecta agentes via **MCP Streamable HTTP**.

---

## 1. Instalação no Container LXC Debian 13 (Proxmox)

Abra o console do container LXC (ou conecte via SSH) e execute:

```bash
apt-get update && apt-get install -y git
git clone https://github.com/paulopbomfim/swarmdeck.git /opt/swarmdeck/repo
cd /opt/swarmdeck/repo
bash deploy/deploy-debian.sh
```

> *(Se o repositório for privado, use `git clone git@github.com:paulopbomfim/swarmdeck.git /opt/swarmdeck/repo` após configurar sua chave SSH no container.)*

### O que `deploy/deploy-debian.sh` faz automaticamente
1. Instala as dependências do .NET no **Debian 13 (Trixie)**: `ca-certificates`, `curl`, `git`, `openssl`, `tzdata`, `libicu76`, `libssl3t64`, `libgssapi-krb5-2`, `libgcc-s1`, `libstdc++6`.
2. Instala o **.NET 11** em `/usr/local/share/dotnet` (`/usr/local/bin/dotnet`) caso ainda não esteja presente.
3. Cria o usuário de sistema `swarmdeck` (sem shell) e o diretório de dados `/var/lib/swarmdeck` (banco SQLite WAL).
4. Gera uma `SWARMDECK_API_KEY` de 256 bits em `/etc/swarmdeck/swarmdeck.env` (`chmod 640`, dono `root:swarmdeck`) — ou preserva a chave já existente em atualizações.
5. Publica `SwarmDeck.Server` (`Release`, *framework-dependent*) em `/opt/swarmdeck/app`.
6. Registra e inicia `swarmdeck.service` no `systemd` (compatível com **LXC unprivileged**), testa `/health` e imprime o IP do LXC, a API Key e o JSON MCP pronto.

### Parâmetros opcionais
```bash
# Exemplo definindo porta e domínio HTTPS (atrás de Caddy / Nginx)
bash deploy/deploy-debian.sh --port 47821 --public-url "https://swarmdeck.seudominio.com"

# Atualizações futuras (faz git pull, republica e reinicia mantendo SQLite e API Key)
bash /opt/swarmdeck/repo/deploy/deploy-debian.sh --update
```

### Comandos úteis no LXC (`systemd`)
```bash
systemctl status swarmdeck
journalctl -u swarmdeck -f
systemctl restart swarmdeck
cat /etc/swarmdeck/swarmdeck.env
```

### HTTPS via Proxy Reverso (Caddy / Nginx / Cloudflare Tunnel / Tailscale)
O servidor já vem configurado com `UseForwardedHeaders()` (`X-Forwarded-For`, `X-Forwarded-Proto`) e SignalR KeepAlive. Exemplo mínimo em [deploy/Caddyfile.example](../deploy/Caddyfile.example):
```caddyfile
swarmdeck.seudominio.com {
    reverse_proxy 127.0.0.1:47821
}
```
*(Ou instale **Tailscale** no container LXC para acessar pelo IP privado da sua tailnet sem expor portas na internet.)*

---

## 2. Conectando o `SwarmDeck.Desktop` ao container LXC

1. Na sua máquina, abra o app Avalonia:
   ```powershell
   dotnet run --project src/SwarmDeck.Desktop
   ```
2. No rodapé da barra lateral esquerda, clique em **⚙ Config**.
3. Informe:
   - **URL do Servidor:** `http://<IP-DO-LXC>:47821` (ou `https://swarmdeck.seudominio.com`)
   - **API Key (Bearer):** a `SWARMDECK_API_KEY` exibida ao final do script
4. Clique em **Testar Conexão** e depois em **Salvar e Conectar**.
   - Salvo automaticamente em `%LocalAppData%\SwarmDeck\client-settings.json`.

---

## 3. Conectando Agentes MCP ao servidor no LXC

No cliente MCP (Antigravity, Claude Code, Cursor, VS Code), adicione:

```json
{
  "mcpServers": {
    "swarmdeck": {
      "url": "http://<IP-DO-LXC>:47821/mcp",
      "headers": {
        "Authorization": "Bearer <SWARMDECK_API_KEY>"
      }
    }
  }
}
```

> **Dica:** no modal **⚙ Config** do `SwarmDeck.Desktop`, o botão **📋 Copiar Config MCP** já gera esse JSON pronto com a URL e o header `Authorization: Bearer`.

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
