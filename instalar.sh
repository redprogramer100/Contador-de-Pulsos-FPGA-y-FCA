#!/usr/bin/env bash
# Instala el equipo de agentes y skills .NET en un proyecto o de forma global.
# Uso:  ./instalar.sh /ruta/a/MiProyecto        (por defecto: carpeta actual)
#       ./instalar.sh --global                  (en ~/.claude, para todos los proyectos)
#       ./instalar.sh /ruta --sin-orquestador   (no fija el orquestador como agente principal)
set -euo pipefail
ORIGEN="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/.claude"
DESTINO="$(pwd)"; GLOBAL=0; ORQ=1
for a in "$@"; do
  case "$a" in
    --global) GLOBAL=1 ;;
    --sin-orquestador) ORQ=0 ;;
    *) DESTINO="$a" ;;
  esac
done
if [ "$GLOBAL" = 1 ]; then BASE="$HOME/.claude"; else BASE="$(cd "$DESTINO" && pwd)/.claude"; fi
mkdir -p "$BASE/agents" "$BASE/skills"
cp -R "$ORIGEN/agents/." "$BASE/agents/"
cp -R "$ORIGEN/skills/." "$BASE/skills/"
echo "Agentes y skills copiados en $BASE"

if [ "$GLOBAL" = 0 ] && [ "$ORQ" = 1 ]; then
  S="$BASE/settings.json"
  if [ ! -f "$S" ]; then
    printf '{\n  "agent": "wpf-project-orchestrator"\n}\n' > "$S"
    echo "Creado $S con el orquestador como agente principal"
  elif command -v python3 >/dev/null 2>&1; then
    python3 - "$S" <<'PY'
import json, sys
p = sys.argv[1]
d = json.load(open(p, encoding="utf-8"))
if "agent" in d:
    print(f"settings.json ya define 'agent' = '{d['agent']}'. No se cambia.")
else:
    d["agent"] = "wpf-project-orchestrator"
    json.dump(d, open(p, "w", encoding="utf-8"), indent=2, ensure_ascii=False)
    print(f"Añadido 'agent': 'wpf-project-orchestrator' a {p}")
PY
  else
    echo "Ya existe $S: añade a mano  \"agent\": \"wpf-project-orchestrator\""
  fi
fi
echo "Listo. Abre una terminal en el proyecto y ejecuta: claude"
