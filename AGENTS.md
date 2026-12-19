# AGENTS.md

Reglas permanentes para este proyecto. Se leen antes de trabajar.

Este repositorio contiene **solo WmpDark** (el reproductor de música). No se
agregan aquí extensiones de navegador, arneses de prueba de otras máquinas ni
proyectos ajenos: cada producto vive en su propio proyecto. La evidencia de
instalación y pruebas en otras máquinas se conserva fuera del repositorio.

## 1. Verificar antes de decir "listo"

Ninguna tarea se declara terminada sin **una corrida que imprima PASS en este
turno**, con el comando y la ruta del artefacto en el mensaje final.

- Build: `build.cmd` (Release, x64). Salida:
  `src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe`.
- Verificación funcional: los `tools\verify-*.ps1` que correspondan al cambio.
- Prohibido cerrar con "debería funcionar", "ya quedó" o un screenshot sin la
  petición al proveedor detrás.
- Prohibido bajar el listón para pasar: no borres asserts ni cambies datos de
  prueba. Un check que nunca has visto fallar no es un check.
- Un PASS anterior al último cambio no cuenta.

## 2. Alcance del repositorio

- Código: `src\WmpDark\` (app), `tools\` (gates), `docs\` (evidencia).
- Datos del producto: `%LOCALAPPDATA%\WmpDark\` (`library.json`, `models\`).
- No modificar `library.json`, el `.gguf` instalado ni los archivos de
  calibración protegidos.

## 3. Reportar fallos del harness, no esconderlos

Si el entorno falla (build roto, gate caído, archivo bloqueado), dilo con el
mensaje exacto y el paso que lo arregla. Un fallo de infraestructura reportado a
tiempo vale más que un PASS inventado.
