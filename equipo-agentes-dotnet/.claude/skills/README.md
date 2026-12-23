# Skills del equipo de agentes .NET (escritorio, web e industrial)

Skills de Claude Code en español que dan a los agentes de `agentes/` el conocimiento práctico para construir
**aplicaciones de escritorio (WPF/Avalonia), web (ASP.NET Core/Blazor) y de control industrial (HMI/SCADA con
PLC Siemens, Allen-Bradley, Modbus, OPC UA, integración con LabVIEW y WinCC)**, siempre pensadas para que el
usuario final las entienda sin esfuerzo.

## Instalación

Copia cada carpeta a una de estas rutas (la carpeta debe contener `SKILL.md`):

- Solo este proyecto: `.claude/skills/<nombre>/SKILL.md`
- Todos tus proyectos: `~/.claude/skills/<nombre>/SKILL.md`

```bash
# desde la raíz de tu repositorio
mkdir -p .claude/skills && cp -r ruta/a/skills/*/ .claude/skills/
```

Claude carga una skill cuando la tarea encaja con su `description`, o cuando la nombras ("usa la skill
industrial-hmi-scada"). Además, cada agente declara en su campo `skills:` las que debe cargar siempre al arrancar.

## Catálogo

| Skill | Para qué sirve | La usan |
|---|---|---|
| `dotnet-solution-architecture` | Elegir tipo de app, estructura por capas, Directory.Build.props, CPM, DI con Generic Host, configuración | orquestador, arquitecto, programador, DevOps |
| `wpf-mvvm-patterns` | ViewModels con CommunityToolkit.Mvvm, comandos async, validación, navegación, datos en tiempo real | programador, diseñador, QA |
| `aspnetcore-blazor-web` | APIs Minimal, Blazor, SignalR, autenticación/autorización, ProblemDetails | programador, diseñador, QA |
| `industrial-plc-communication` | Modelo de tags, OPC UA, Modbus, S7, EtherNet/IP, ADS, MQTT, LabVIEW/WinCC, reconexión, escrituras seguras, simuladores | automatización/PLC, programador, QA |
| `industrial-hmi-scada` | Pantallas HMI según ISA-101, alarmas ISA-18.2, faceplates, estilo LabVIEW/WinCC, tendencias e histórico | diseñador, programador, QA |
| `industrial-ot-security` | IEC 62443, roles de operador, auditoría, firma electrónica, límites frente al PLC de seguridad | automatización/PLC, programador, QA |
| `dotnet-security` | OWASP aplicado a C#, secretos, hashing, cripto, deserialización, dependencias | programador, BD, DevOps, QA |
| `dotnet-testing` | xUnit, NSubstitute, Testcontainers, bUnit, Playwright, FlaUI, cobertura y mutación | programador, QA |
| `efcore-data-access` | EF Core: configuración, DbContext en escritorio y web, consultas eficientes, migraciones, histórico | BD, programador, QA |
| `intuitive-ux` | Heurísticas de Nielsen, textos claros, cinco estados de pantalla, formularios, WCAG 2.2 | diseñador, analista de requisitos, QA, orquestador |
| `latex-technical-docs` | Recetas LaTeX con la plantilla del equipo: listados, tablas de tags/alarmas/endpoints, diagramas TikZ (incluye la carpeta `plantilla-latex/`) | documentador LaTeX |

## Origen y licencias

Todas las skills están **escritas desde cero en español** para este equipo. Cada `SKILL.md` indica en un
comentario HTML sus fuentes. Se inspiran en:

- [Aaronontheweb/dotnet-skills](https://github.com/Aaronontheweb/dotnet-skills) — MIT License, (c) 2025 Aaron Stannard
  (temas de estructura de proyecto, paquetes, DI, EF Core y pruebas).
- [anthropics/skills](https://github.com/anthropics/skills) — formato `SKILL.md` de la especificación Agent Skills
  (las skills de ejemplo de ese repositorio son Apache-2.0).
- Documentación oficial de Microsoft (.NET, ASP.NET Core, EF Core, CommunityToolkit.Mvvm).
- OWASP (CC BY-SA 4.0), Nielsen Norman Group, W3C WCAG 2.2, arc42 (CC BY-SA 4.0), C4 (CC BY 4.0).
- Normas industriales ISA-101, ISA-18.2 / IEC 62682, IEC 62443, EEMUA 191, NIST SP 800-82: **solo se resumen
  ideas**; los textos de las normas son de pago y no se reproducen.

Las licencias de librerías citadas (NModbus, S7netplus, OPC Foundation, libplctag, ScottPlot, etc.) se tomaron
de sus repositorios a fecha 2026-11-06: **verifícalas antes de distribuir un producto comercial**.

No se pudieron compilar los ejemplos (sin SDK de .NET ni LaTeX en el entorno donde se escribieron): son
orientativos y los agentes deben verificarlos con `dotnet build` / `latexmk`.
