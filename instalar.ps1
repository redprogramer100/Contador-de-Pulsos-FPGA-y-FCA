<#
  Instala el equipo de agentes y skills .NET en un proyecto o de forma global.

  Uso (desde la carpeta descomprimida):
    powershell -ExecutionPolicy Bypass -File .\instalar.ps1 -Destino "C:\ruta\a\MiProyecto"
    powershell -ExecutionPolicy Bypass -File .\instalar.ps1 -Global
  Opciones:
    -Destino <ruta>              Proyecto donde instalar (por defecto, la carpeta actual).
    -Global                      Instala en %USERPROFILE%\.claude para todos los proyectos.
    -SinOrquestadorPorDefecto    No configura el orquestador como agente principal.
#>
param(
  [string]$Destino = (Get-Location).Path,
  [switch]$Global,
  [switch]$SinOrquestadorPorDefecto
)
$ErrorActionPreference = 'Stop'
$origen = Join-Path $PSScriptRoot '.claude'
if ($Global) { $base = Join-Path $HOME '.claude' } else { $base = Join-Path (Resolve-Path $Destino).Path '.claude' }

foreach ($sub in 'agents', 'skills') {
  $dst = Join-Path $base $sub
  New-Item -ItemType Directory -Force -Path $dst | Out-Null
  Copy-Item -Path (Join-Path $origen "$sub\*") -Destination $dst -Recurse -Force
}
Write-Host "Agentes y skills copiados en $base"

if (-not $Global -and -not $SinOrquestadorPorDefecto) {
  $settings = Join-Path $base 'settings.json'
  $utf8SinBom = New-Object System.Text.UTF8Encoding $false
  if (Test-Path $settings) {
    $json = Get-Content $settings -Raw | ConvertFrom-Json
    if ($json.PSObject.Properties.Name -contains 'agent') {
      Write-Host "settings.json ya define 'agent' = '$($json.agent)'. No se cambia."
    } else {
      $json | Add-Member -NotePropertyName 'agent' -NotePropertyValue 'wpf-project-orchestrator'
      [System.IO.File]::WriteAllText($settings, ($json | ConvertTo-Json -Depth 50), $utf8SinBom)
      Write-Host "Añadido 'agent': 'wpf-project-orchestrator' a $settings"
    }
  } else {
    [System.IO.File]::WriteAllText($settings, "{`n  `"agent`": `"wpf-project-orchestrator`"`n}`n", $utf8SinBom)
    Write-Host "Creado $settings con el orquestador como agente principal"
  }
}
Write-Host "Listo. Abre una terminal en el proyecto y ejecuta: claude"
