# Aceptación final - WmpDark 1.0.0

Fecha: 2026-12-08. Alcance: dejar WmpDark operable de punta a punta desde la UI
(F1 empaquetado de fpcalc, F2 selector de modo, F3/F3.1 comparación A/B con evidencia,
F4 resolutor, F5 facet) y cerrar la aceptación con una corrida completa del mismo turno.

Regla aplicada: auditar antes de escribir, extender solo lo PARCIAL, agregar solo lo FALTA,
no tocar lo HECHO y no bajar el listón para pasar. Ningún archivo protegido se modifica.

## 1. Qué significa "usable"

"100% usable" aquí es **operabilidad**, no exactitud: la app se usa desde la interfaz, sin
instalar nada, sin consola y sin editar archivos a mano. La calidad se mide aparte y se
declara con sus números reales (sección 7). No se declara exactitud que no se midió.

## 2. Cadena ejecutada en este turno

Inicio 2026-12-08T18:40:46, fin 18:55:16 (868 s). Comandos desde la raíz del proyecto:

| Gate | Comando | Resultado | Exit | Artefacto |
|---|---|---|---|---|
| F2 modos | `tools\verify-modes.ps1` | PASS 11/11 | 0 | `reports\modes\modes-20261208-184048.json` |
| F3.1 A/B | `tools\verify-ab.ps1` | PASS 21/21 (abui 10/10) | 0 | `reports\ab\ab-20261208-184055.json`, `abui-20261208-184055.png` (68.082 B) |
| F5 facet | `tools\verify-facet.ps1` | PASS 20/20 | 0 | `reports\facet\facet-20261208-184112.json`, `facet-ui-20261208-184112.png` (72.088 B) |
| F4 resolutor | `tools\verify-resolve.ps1` | PASS 25/25 | 0 | `reports\resolve\resolve-20261208-184411.json`, `resolve-ui-20261208-184411.png` (68.903 B) |
| F1-F5 completo | `tools\verify-a6.ps1` | PASS 25/25 (12/16, 4/16, 8/16) | 0 | `reports\a6\a6-20261208-184734.json` |
| F5 control negativo | `tools\verify-facet.ps1 -ExpectUseful 16` | FAIL, "expected 16/16" | 1 | `reports\facet\facet-20261208-184922.json` |
| F5 replay final | `tools\verify-facet.ps1` | PASS 20/20 | 0 | `reports\facet\facet-20261208-185218.json` |

`reports\<fase>\LAST.txt` quedó en PASS para las cinco fases (modes, ab, facet, resolve, a6).

## 3. Qué quedó cerrado por fase

| Fase | Entrega | Evidencia del mismo turno |
|---|---|---|
| F1 | `fpcalc.exe` 1.6.2 junto al ejecutable (4.148.224 B, SHA-256 `1FFF0E00...27251E`), 3 licencias copiadas, `VerifyChromaprintFpcalc` antes de `BeforeBuild`; hash alterado sale 1 | `verify-modes` y `verify-a6`: `FindFpcalc()` devuelve la copia junto al exe |
| F2 | `MetadataMode` off/search/verify/audio, por defecto off; persiste; compuertas en HTTP/servicio/Freedb/covers/TagExchange/ventana; UI en Ajustes; `--modetest` | `verify-modes` PASS 11/11 (off: 0 solicitudes, 0 candidatos; search: solo catálogo; audio: solo huella; verify: solo enlace) |
| F3 | Motor `AudioFingerprint` + tarjeta Compare, umbral 0.35, ventana de alineación +/-90 s; línea "Same recording (probable): Yes/No" | `verify-ab` PASS 21/21; mismo archivo 1.000, copias 20 s 0.729 @20.5 s y 45 s 0.675 @45.9 s, distinto 0.002; segunda corrida idéntica |
| F3.1 | Fixture determinista `tools\AbFixture`; dos generaciones byte-idénticas; PNG de la tarjeta; contraste del botón deshabilitado 5.9:1 | `verify-ab`: fixture construido, PNG 980x800, checks de botón y de texto |
| F4 | `Metadata/ResolveCheck.cs`, `--resolvertest [--rows N] [--net-host host:puerto]`, ventana de revisión sin mostrar; `tools\verify-resolve.ps1` | PASS 25/25: 12/16 edición, 4/16 solo grabación, 0/16 nada; host muerto FAIL 10/21; UI 10/10; 0 escrituras |
| F5 | `FacetRules` (tabla `facet.csv`, 42 reglas + cabecera = 43), bloque `facets` por fila en `--resolvertest`, `--facetui`, `tools\verify-facet.ps1` | PASS 20/20: 8/16 con sello real + facet, 8/16 "sin determinar", 0 inventados, segunda corrida idéntica, 0 escrituras; UI 9/9 |

## 4. Controles negativos (los checks sí pueden fallar)

| Control | Esperado | Observado |
|---|---|---|
| `verify-facet.ps1 -ExpectUseful 16` | FAIL, exit 1 | FAIL: "8/16 con label usable, esperaba 16/16"; 0 escrituras; `library identical=True` |
| `verify-resolve.ps1` con host muerto | FAIL de red | FAIL 10/21: 0/2 ediciones, nota nombra `127.0.0.1:9`, 0 escrituras, `library.json` idéntico |
| `verify-ab` con el mismo archivo como "distinto" | la corrida interna sale 1 | exit 1, mismo archivo no pasa como pista distinta (el gate global sigue PASS) |

Un check que nunca se vio fallar no es un check; por eso los tres negativos están en el gate.

## 5. Invariantes (sin cambios durante toda la cadena)

| Archivo | SHA-256 \| bytes \| LastWriteTimeUtc ticks |
|---|---|
| `src\WmpDark\Metadata\facet.csv` | `1038a55753a7735f17f0e7684a054703cbf4752a2a92c40cea9922596e23b5fa\|2602\|639322438827005952` |
| `%LOCALAPPDATA%\WmpDark\library.json` | `5f206b02cfd096c0cd5e52f11595a9d27cfee270a0f90d20a24e4f2d716a65ea\|2589687\|639322778667728411` |
| `%LOCALAPPDATA%\WmpDark\models\Qwen2.5-1.5B-Instruct-Q4_K_M.gguf` | `1adf0b11065d8ad2e8123ea110d1ec956dab4ab038eab665614adba04b6c3370\|986048768\|639316076749538095` |

`fpcalc.exe` se invoca como proceso aparte, sin modificar, con SHA-256 fijado:
`1FFF0E00387AE96EB461F9913511E3ADFD4F634CF80C67C761FC88F69027251E` (LGPL-2.1).

## 6. Pureza headless y `crash.log`

- Los seis interruptores de metadatos (`--a6check`, `--modetest`, `--abtest`, `--abui`,
  `--resolvertest`, `--facetui`) se despachan desde `App.OnStartup` antes de crear ventana
  (`Metadata/HeadlessDiagnostic.cs`); `--abui` mide/arregla el contenido y renderiza el PNG
  sin `Show()`. La app normal sigue creando `MainWindow` igual que antes.
- `crash.log`: 8 entradas antes y 8 después de la cadena completa (delta 0; 13.390 B sin
  cambios). `--modetest` y `--facetui` reportaron `MainWindowHandle=0`.
- Arranque normal verificado: abre con HWND y título "Reproductor multimedia - iTunes Dark";
  el smoke se cierra con `Stop-Process` y `library.json` queda idéntico.
- Límite: los interruptores de diagnóstico que no son esos seis siguen abriendo la ventana
  principal, como antes; quedan fuera del alcance de F1-F5.

## 7. Números declarados (medidos, no aspiracionales)

| Capa | Resultado | Universo |
|---|---|---|
| Offline cerrado | 96,1% (v2 + resolutor) | 162 álbumes / 744 casos |
| Overlay de contrato v2 | 99,33% (739/744), 0 regresiones, 5 fuera | mismo universo de 744 casos |
| F4 sobre el fixture de 16 | 12/16 edición, 4/16 solo grabación, 0/16 nada | 16 filas de `a6_online_16.json` |
| F5 sobre el mismo fixture | 8/16 sello real + facet, 8/16 "sin determinar" | 16 filas |
| Capa online | 12/16 edición (7 con pista), 4/16 solo grabación | 16 casos, universo distinto del offline |

El 96,1% es la línea base del producto (v2 + resolutor). El 99,33% es el valor
aceptado del overlay de contrato v2 (`resultados\overlay_v2_2026-12-09.md` y `.json`
en el proyecto de calibración); no se suman ni se sustituyen entre sí.

La capa online se mantiene separada del 96,1% offline; nunca se cita como 16/16.

Biblioteca de prueba al 2026-12-11: 3.446 pistas (`library.json` = 2.589.687 B).
`library.json` solo guarda `Version`, `Folders` y `Tracks`: los álbumes no se
almacenan, se derivan por carpeta de ripeo; todo conteo de álbumes es de UI.

## 8. Cómo reproducir

```powershell
cd C:\Users\adminstrators1\.config\freebuff-desktop\local-projects\ea8c36bc-3c1c-4546-8cda-2ca661042f72
.\build.cmd
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\verify-modes.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\verify-ab.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\verify-facet.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\verify-resolve.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\verify-a6.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\verify-facet.ps1 -ExpectUseful 16   # debe salir 1
```

Cada gate reescribe su `reports\<fase>\LAST.txt` en cada corrida, también cuando falla.

## 9. Veredicto

WmpDark es **usable de punta a punta desde la UI** con la evidencia de la sección 2: PASS en
las cinco fases, control negativo en FAIL exit 1, 0 escrituras, invariantes intactas y
`crash.log` sin crecimiento. No se declara 100% de exactitud: la exactitud medida es la de
la sección 7, con la capa online separada del 96,1% offline.

## 10. Fase B — modelo opcional (F6) y marca local (F7)

Nota de numeración: esta Fase B no es el F6/F7 del prompt original (UX/errores y
privacidad/credenciales); esos números se reutilizaron aquí para el modelo opcional
y la marca local. El mapa completo está en la sección 12.

F6 importa o descarga un .gguf solo cuando el dueño pulsa el botón. El único build aceptado
es el Q4_K_M medido: 986.048.768 bytes y SHA-256
1ADF0B11065D8AD2E8123EA110D1EC956DAB4AB038EAB665614ADBA04B6C3370. La app no trae URL por
defecto ni descarga sola; exige 2 GB libres; escribe en un temporal y solo lo mueve a models\
cuando el tamaño y el hash coinciden. Un archivo que no coincide se borra y no se carga.

F7 guarda la marca "local / no catalogable" por álbum en local-albums.json, junto a
library.json, sin cambiar su esquema. Con la marca activa el asistente no pide ni propone
álbum, artista de álbum, año ni crédito de catálogo, y el resolutor responde con 0 candidatos
y 0 peticiones de proveedor. La marca se puede quitar.

Evidencia (turno 2026-12-09):

- tools\verify-model.ps1 -> VERDICT: PASS 19/19 checks; reports\faseB\LAST.txt.
- Control negativo --modeltest-ignore-hash -> exit 1 y corrupt_import_rejected en FAIL.
- build.cmd exit 0.
- verify-modes, verify-ab, verify-facet, verify-resolve y verify-a6 -> PASS;
  verify-facet -ExpectUseful 16 -> exit 1 (8/16, como debe ser).
- library.json 5F206B02... y Qwen2.5-1.5B-Instruct-Q4_K_M.gguf 1ADF0B11... idénticos.
- crash.log 13.390 B antes y después (delta 0).

Límite declarado: F6 y F7 no agregan un segundo modelo; WmpDark ejecuta el .gguf en proceso.

## 11. Entrega de WmpDark 1.0.0

WmpDark se empaqueta self-contained `win-x64` etiquetado `1.0.0`, fuera del árbol de
fuentes y de la cuantización, en `C:\Users\adminstrators1\source\delivery\entrega`.

- `WmpDark-1.0.0-win-x64\` (518 archivos, self-contained win-x64, 232.444.642 B).
- `LEEME.txt`, `modelo\LEEME-MODELO.txt`, `SHA256SUMS.txt`, `verificar-bundle.ps1`.

El `.gguf` no viaja en la entrega: la app lo importa o lo descarga solo cuando el dueño
pulsa el botón.

Evidencia (turno 2026-12-09):

- `build.cmd` -> exit 0.
- `verificar-bundle.ps1` -> `VERDICT: PASS 522/522 archivos`, exit 0;
  `SHA256SUMS.txt` F3A485CD1EAF2A41CFB3D43831AB92C9627CBCDCBB1E82E2AD8E05E1B4121AED.
- Control negativo: una copia de `SHA256SUMS.txt` con una huella alterada ->
  `VERDICT: FAIL` y exit 1.
- `WmpDark.exe` de la entrega, con perfil scratch y `--modetest` -> exit 0, PASS 11/11,
  `crash.log` 0 B.
- `LEEME` y `LEEME-MODELO` no declaran integración de modelo: la app ejecuta el `.gguf`
  en proceso.

Límite declarado: WmpDark 1.0.0 no está firmado; SmartScreen puede avisar.

## 12. Mapa de fases (reconciliación)

El prompt de trabajo y la entrega usan la misma letra F con significados distintos.
Esta tabla fija la correspondencia y evita citar una fase por su número equivocado.

| Prompt original (`PROMPT_BUFFY_WMPDARK_ES.txt`) | Entrega 1.0.0 | Evidencia |
|---|---|---|
| F1 fpcalc | F1 | `verify-modes` 11/11 |
| F2 selector de modo | F2 | `verify-modes` 11/11 |
| F3/F3.1 comparación A/B | F3/F3.1 | `verify-ab` 21/21 |
| F4 resolutor online | F4 | `verify-resolve` 25/25 |
| F5 sello -> facet | F5 | `verify-facet` 20/20 |
| F6 UX/errores/localización | absorbida en F4/F5 | notas 503 y AcoustID en los gates |
| F7 privacidad/credenciales | absorbida en F2/F4 | modo off = 0 HTTP |
| F8 tests y evidencia | gates `verify-*.ps1` (transversales) | `reports\*\LAST.txt` |
| — | Fase B: modelo opcional + marca local | `verify-model` 19/19 |

Los gates no son una fase: se corren en cada cambio y cada uno tiene su control
negativo. Los artefactos conservan sus nombres (`reports\faseB\`, `facet-*`, etc.);
este documento no los renombra para no romper las rutas de evidencia.