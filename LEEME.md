# Equipo de agentes .NET para Claude Code

10 agentes y 11 skills en español para desarrollar aplicaciones **de escritorio (WPF/Avalonia), web (ASP.NET Core/Blazor) y de control industrial (HMI/SCADA con PLC Siemens, Allen-Bradley, Modbus, OPC UA; estilo LabVIEW o WinCC)**, con planificación, pruebas, seguridad y documentación LaTeX.

## Qué contiene

```
.claude/
├── agents/     10 agentes (.md)
└── skills/     11 skills (carpeta/SKILL.md); latex-technical-docs incluye plantilla-latex/
instalar.ps1    instalador para Windows
instalar.sh     instalador para Linux / macOS / Git Bash
LEEME.md        este archivo
```

| Agente | Rol |
|---|---|
| `wpf-project-orchestrator` | **Jefe de proyecto.** Entiende tu pedido, te muestra un plan con 3+ sugerencias, espera tu "sí" y reparte el trabajo. |
| `requirements-analyst` | Convierte tu idea en historias de usuario con criterios de aceptación y preguntas abiertas. |
| `dotnet-software-architect` | Decide la arquitectura (escritorio, web, mixto), escribe ADR y contratos. |
| `csharp-wpf-developer` | Programa la lógica: dominio, servicios, ViewModels, endpoints. |
| `csharp-wpf-ui-designer` | Diseña las pantallas: XAML, Blazor, HMI industriales. |
| `industrial-automation-engineer` | PLC: tags, alarmas, drivers, simulador, interfaz con el PLC, FAT/SAT. |
| `dotnet-database-engineer` | Modelo de datos, migraciones, histórico, copias. |
| `csharp-wpf-qa-tester` | Prueba e informa problemas por severidad (no corrige código). |
| `dotnet-devops-engineer` | CI/CD, instaladores firmados, contenedores, despliegue en planta. |
| `latex-docs-writer` | Documentación técnica en LaTeX, una por modificación. |

## Instalación (elige una)

**A. En un proyecto (recomendado).** El equipo queda dentro del repositorio y el orquestador se configura como agente principal.

- Windows (PowerShell):
  ```powershell
  powershell -ExecutionPolicy Bypass -File .\instalar.ps1 -Destino "C:\ruta\a\MiProyecto"
  ```
- Linux / macOS / Git Bash:
  ```bash
  ./instalar.sh /ruta/a/MiProyecto
  ```

El instalador copia `.claude/agents` y `.claude/skills` al proyecto. Si ya tienes un `.claude/settings.json`, **no lo reemplaza**: solo le añade `"agent": "wpf-project-orchestrator"` si no tenía agente. Haz commit de la carpeta `.claude/` para que todo tu equipo lo tenga.

**B. Global (todos tus proyectos).**
```powershell
powershell -ExecutionPolicy Bypass -File .\instalar.ps1 -Global
```
```bash
./instalar.sh --global
```
Copia a `~/.claude/` (en Windows `%USERPROFILE%\.claude\`). En modo global **no** se fija el orquestador como principal; arráncalo con `claude --agent wpf-project-orchestrator`.

**C. A mano.** Copia la carpeta `.claude` del zip a la raíz de tu proyecto (o su contenido a `~/.claude/`) y, si quieres el orquestador por defecto, crea `.claude/settings.json` con:
```json
{ "agent": "wpf-project-orchestrator" }
```

## Uso

1. Abre una terminal en tu proyecto y ejecuta `claude`. Con la instalación A, ya hablas con el orquestador.
2. Pide lo que quieras con tus palabras, por ejemplo:
   - "Crea una app de escritorio para registrar lotes de producción."
   - "Haz una pantalla HMI que muestre el nivel del tanque 1 de un S7-1500 y sus alarmas."
   - "Quiero un panel web para ver la planta desde la oficina."
3. Revisa la vista previa y responde "sí", "sí + sugerencias 1 y 3", o cambia lo que quieras.
4. También puedes llamar a un agente directamente: "usa el agente industrial-automation-engineer para revisar el mapa de tags".

Comprobar que se cargaron: dentro de Claude Code escribe `/agents` (lista de agentes); para las skills pregúntale "¿qué skills tienes disponibles?".

## Requisitos

- **Claude Code** (CLI, extensión de VS Code/JetBrains o app de escritorio).
- **.NET 8 SDK o superior** para compilar y probar (`dotnet --info`).
- **git** (recomendado: el orquestador sugiere trabajar en ramas).
- Opcional: **MiKTeX** (Windows) o **TeX Live** + `latexmk` para compilar la documentación PDF.
- Opcional: **Docker** para pruebas de integración (Testcontainers, simulador OPC UA).
- Para WPF hace falta **Windows**; web, servicios y Avalonia funcionan también en Linux/macOS.

## Problemas frecuentes

| Problema | Solución |
|---|---|
| El orquestador no delega ("Agent no disponible") | Se está ejecutando como subagente. Arranca con `claude --agent wpf-project-orchestrator` o usa la instalación A. |
| No aparece un agente en `/agents` | Revisa que el `.md` esté en `.claude/agents/` y reinicia Claude Code. |
| `instalar.ps1` bloqueado | Usa `-ExecutionPolicy Bypass` como en el ejemplo, o "Desbloquear" en Propiedades del archivo. |
| `instalar.sh: Permission denied` | `chmod +x instalar.sh` |
| La documentación no compila | Instala MiKTeX/TeX Live; el agente escribe los `.tex` igual y te avisa. |

## Créditos y licencias

Los agentes se inspiran en [VoltAgent/awesome-claude-code-subagents](https://github.com/VoltAgent/awesome-claude-code-subagents) y [christian289/dotnet-with-claudecode](https://github.com/christian289/dotnet-with-claudecode) (MIT); las skills, en [Aaronontheweb/dotnet-skills](https://github.com/Aaronontheweb/dotnet-skills) (MIT). Cada archivo indica sus fuentes en un comentario al inicio. Las licencias de las librerías recomendadas están en las skills: verifícalas antes de distribuir un producto comercial.
