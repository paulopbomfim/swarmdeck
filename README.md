# SwarmDeck

Gerenciador de tarefas **agent-first** em fluxo contínuo (**Kanban**, **Timeline / Gantt**, **Métricas & Telemetria** e **Human-in-the-Loop**) construído em **.NET 11**, **Avalonia UI 12.2 (Fluent 2)** e **Model Context Protocol (MCP)**.

## Arquitetura Cliente-Servidor (.NET 11 Runtime)

```text
SwarmDeck/
├── SwarmDeck.slnx
├── Directory.Build.props        # net11.0, Nullable, ImplicitUsings
├── Directory.Packages.props     # Avalonia 12.2.1, ModelContextProtocol.AspNetCore 2.4.1, Sqlite 11.0.1, SignalR 11.0.1
├── global.json                  # .NET SDK 11.0.100
├── deploy/
│   ├── deploy-debian.sh         # Deploy e atualização em Debian 13 (Trixie) / Proxmox LXC (.NET 11 + systemd)
│   ├── swarmdeck.service.template
│   └── Caddyfile.example        # HTTPS automático com Let's Encrypt
├── docs/
│   └── mcp-setup.md             # Guia completo de deploy em Proxmox LXC Debian 13 e conexão MCP
└── src/
    ├── SwarmDeck.Contracts/     # DTOs, enums e contratos SignalR/REST compartilhados
    ├── SwarmDeck.Server/        # ASP.NET Core 11: MCP (/mcp), REST (/api/v1), SignalR (/hubs/board), API Key Auth, SQLite WAL e Lease Reaper
    └── SwarmDeck.Desktop/       # Cliente Avalonia 12.2 conectado ao servidor remoto via HTTP + SignalR com configuração persistente
```

## Execução Rápida

### 1. Deploy do Servidor no container LXC Debian 13 (Proxmox)
Dentro do console/SSH do container LXC Debian 13:
```bash
git clone https://github.com/paulopbomfim/swarmdeck.git /opt/swarmdeck/repo
cd /opt/swarmdeck/repo
bash deploy/deploy-debian.sh
```
O script instala automaticamente as dependências do Debian 13 (`libicu76`, `libssl3t64`, etc.), instala o **.NET 11** caso não exista, gera `SWARMDECK_API_KEY`, configura `swarmdeck.service` no `systemd` (usuário dedicado `swarmdeck`), valida `/health` e exibe a URL do LXC + JSON MCP pronto.

Para **atualizações futuras** (preservando SQLite e API Key):
```bash
bash /opt/swarmdeck/repo/deploy/deploy-debian.sh --update
```

### 2. Cliente Desktop Avalonia (na sua máquina)
```powershell
dotnet run --project src/SwarmDeck.Desktop
```
Clique em **⚙ Config** no rodapé da sidebar para apontar o IP/URL do container LXC e a `SWARMDECK_API_KEY` (salvos automaticamente em `%LocalAppData%\SwarmDeck\client-settings.json`).

Consulte [docs/mcp-setup.md](docs/mcp-setup.md) para detalhes de HTTPS/Caddy, Tailscale e lista completa das 19 ferramentas MCP.
