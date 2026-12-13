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
│   ├── deploy-remote.ps1        # Publica e faz deploy do Windows via SSH no runtime .NET 11 (systemd)
│   ├── install-linux.sh         # Instalador direto na máquina Linux remota (.NET 11 + systemd)
│   ├── swarmdeck.service.template
│   └── Caddyfile.example        # HTTPS automático com Let's Encrypt
├── docs/
│   └── mcp-setup.md             # Guia de deploy remoto (.NET 11/systemd/HTTPS/Tailscale) e configuração MCP
└── src/
    ├── SwarmDeck.Contracts/     # DTOs, enums e contratos SignalR/REST compartilhados
    ├── SwarmDeck.Server/        # ASP.NET Core 11: MCP (/mcp), REST (/api/v1), SignalR (/hubs/board), API Key Auth, SQLite WAL e Lease Reaper
    └── SwarmDeck.Desktop/       # Cliente Avalonia 12.2 conectado ao servidor remoto via HTTP + SignalR com configuração persistente
```

## Execução Rápida

### 1. Deploy remoto em 1 comando (do seu Windows via SSH → runtime .NET 11)
Pré-requisito na máquina remota Linux: **ASP.NET Core Runtime 11** (`dotnet --list-runtimes` contendo `Microsoft.AspNetCore.App 11.x`).

```powershell
# Publica framework-dependent, envia via SSH, configura systemd + SWARMDECK_API_KEY e valida /health
.\deploy\deploy-remote.ps1 -HostName 192.168.1.50 -User ubuntu

# Com chave SSH e domínio HTTPS
.\deploy\deploy-remote.ps1 -HostName vps.seudominio.com -User root -IdentityFile ~/.ssh/id_ed25519 -PublicUrl https://swarmdeck.seudominio.com
```
Ou rodando direto dentro da máquina Linux remota:
```bash
chmod +x deploy/install-linux.sh
./deploy/install-linux.sh
```

### 2. Cliente Desktop Avalonia (na sua máquina)
```powershell
dotnet run --project src/SwarmDeck.Desktop
```
Clique em **⚙ Config** no rodapé da sidebar para apontar a **URL do servidor remoto** e a **API Key** (salvos automaticamente em `%LocalAppData%\SwarmDeck\client-settings.json`).

Consulte [docs/mcp-setup.md](docs/mcp-setup.md) para detalhes de proxy reverso HTTPS, Tailscale, Windows remoto e configuração de agentes MCP.
