# F5 — Auditoría antes de escribir

Fecha: 2026-12-08. Alcance: facet (regla, visualización y medición 8/16 + 8/16).
Regla aplicada: lo HECHO se deja tal cual; solo se extiende lo PARCIAL y se agrega lo FALTA.
No se toca `facet.csv`, ni F4 (`TrackResolver`, ranking, `RequiresConfirmation`, `SearchUrl`),
ni el motor A/B, el umbral 0.35, la ventana ±90 s, `MetadataMode` ni el catálogo local.

## 1. `Metadata/FacetRules.cs`

| Requisito | Estado | Evidencia (archivo:línea) |
|---|---|---|
| Ruta del CSV: junto al ejecutable, o `Metadata/facet.csv` | HECHO | `:30-42` |
| Reglas cargadas desde el CSV, 43 filas | HECHO | `Load` `:173-244` (split `;`, regex por fila, fila malformada se salta); `RuleCount` `:45` |
| Prioridad = orden del CSV, gana la primera coincidencia | HECHO | `Resolve` `:58-81`, recorrido en orden `:68-75` |
| Etiqueta vacía o marcador genérico → `"sin determinar"` | HECHO | constante `:18`; `:60-63`; genéricos `:20-24`; `IsGeneric` `:121-133` (`not on label` por prefijo) |
| Etiqueta desconocida → `"sin determinar"`, sin excepción | HECHO | `:79` |
| `EditorLabel` prefiere el sello real sobre `Not On Label` | HECHO | `:86-108` |
| Normalización (minúsculas, sin acentos ni puntuación) | HECHO | `:135-165` |

No se reimplementa nada: la tabla manda y `TrackResolver` ya rellena `TagCandidate.Facet`
con `FacetRules.Resolve` cuando el proveedor no lo trae (`TrackResolver.cs:197-200`).

Observación (fuera de alcance, no se toca): `Load` también carga la cabecera
`patron;facet;grupo;notas` como primera regla, así que los 43 del conteo son 42 patrones +
la cabecera. Ninguna de las 16 etiquetas contiene `patron`, así que no cambia un solo facet;
se anota y se deja, porque `facet.csv` no se modifica en F5.

## 2. `MetadataReviewWindow.cs`

| Requisito | Estado | Evidencia (archivo:línea) |
|---|---|---|
| Facet en la fila de cada candidato | HECHO | `CandidateLine` `:545-556` (`proveedor · sello · facet · match`), usada al construir la fila `:389-421` (línea visible `:410`) |
| Facet en el detalle, como `Facet: …` | HECHO | `:466-473`, clave `TextFacet = "Facet: {0}"` `:50`, fallback a `"sin determinar"` `:470` y `:550` |
| Cargar candidatos deterministas sin red para poder afirmar la UI | FALTA | la lista solo se llena dentro de `Search_Click` `:362-441`; no hay entrada sin red |
| Leer el texto realmente visible (fila y detalle) desde un check | FALTA | la ventana no expone la fila renderizada ni `_detail.Text` |

## 3. Medición (`--resolvertest`, `verify-a6`)

| Requisito | Estado | Evidencia |
|---|---|---|
| Replay de los 16 casos con el fixture pinneado | HECHO | `ResolveCheck.cs:34-118`; ya afirma 12/16, 4/16, 0/16 `:213-228` |
| Bloque `facets` por caso (`id, provider, label, label_source, facet, useful`) | FALTA | el reporte de F4 no tiene bloque de facet; solo `best_*` por fila |
| 8/16 con label real + facet, 8/16 `"sin determinar"` con label genérico | PARCIAL | `IntegrationCheck.cs:294-295` afirma los dos conteos, pero solo como número: no revisa por fila que el `"sin determinar"` venga de un label genérico/vacío |
| 0 facet inventados (`facet == FacetRules.Resolve(label)` en cada fila) | FALTA | nadie compara el facet mostrado con la tabla |
| 0 labels reales con regla que queden `"sin determinar"` | FALTA | sin aserción |
| Segunda corrida: mismos 16 resultados | FALTA | ninguna suite repite el replay |
| Conteos de F4 sin cambios y 0 escrituras | HECHO (F4) | `ResolveCheck.cs:213-228` y `:339`; se dejan y se releen en el bloque de facet |

Fixture: `tools/fixtures/a6_online_16.json` trae `top_sello`/`top_facet` por fila (4 CanZion,
4 Bernal, 8 `Not On Label`); sirve de forma esperada, pero la aserción es el conteo y la
coherencia label→facet, no los nombres.

## 4. Qué se va a tocar (y qué no)

Se extiende:
1. `ResolveCheck`: bloque `facets` por fila + 7 aserciones (8/16, 8/16 genérico, 0 inventados,
   0 label real sin facet, segunda corrida determinista, conteos F4 intactos, 0 escrituras).
2. `MetadataReviewWindow`: extraer la construcción de la fila a `AddCandidateItem` (mismo
   código, sin cambio visible) y agregar entradas internas para cargar candidatos sin red y
   leer el texto visible.
3. Nuevo `Metadata/FacetUiCheck.cs` + `--facetui <reporte> [--png <archivo>]`: dos candidatos
   deterministas (CanZion y `Not On Label`), valor esperado leído del CSV, negativo con label
   desconocido y PNG.
4. `tools/verify-facet.ps1` con `-ExpectUseful` (default 8) para el negativo obligatorio.

No se toca: `FacetRules.cs`, `facet.csv`, `TrackResolver.cs`, ranking, umbral, motor A/B,
`MetadataMode`, catálogo local, `library.json`, el `.gguf`.

## 5. Resultado tras la extensión (2026-12-08)

| Extensión | Dónde | Prueba |
|---|---|---|
| Bloque `facets` por caso (`id, provider, label, label_source, facet, useful, generic_label, shown_facet, rule_ok`) | `ResolveCheck.cs:386-440`, reporte `:514`; `FacetRecord` `:741`, `HasLabel` `:773` | `--resolvertest`: 21/21, `facets 8/16`; 8 filas con `Bernal Christian Recordings x4, CanZion x4` |
| Aserciones de facet: 8/16 + 8/16 genérico, 0 inventados, 0 label real sin facet, segunda corrida idéntica, F4 intacto, 0 escrituras | `ResolveCheck.cs:407`, `:412`, `:418`, `:423`, `:428`, `:435`, `:442` | todas `[OK]`; `deterministic=true`, 16 filas comparadas |
| Cargar candidatos y leer la fila/detalle sin red | `MetadataReviewWindow.cs:529` (`AddCandidateItem`), `:552`, `:570`, `:578`, `:580` | `--facetui` 9/9 |
| `--facetui <reporte> [--png <archivo>]`, valor esperado leído del CSV, negativo de label desconocido | `Metadata/FacetUiCheck.cs:22`, `:28`, `:258`, `:283`; interruptores `App.xaml.cs:101`, `:332`, `:410`; despacho `MainWindow.xaml.cs:161`, `:1551` | `facet Alabanza y Adoración (Latino)`, `Not On Label -> sin determinar`, PNG 70.897 B (980×800) |
| `tools/verify-facet.ps1` con `-ExpectUseful` (default 8) | `tools/verify-facet.ps1:25-28`, conteo `:177` | `VERDICT: PASS 20/20` |
| PNG sin HWND: mide y arregla el contenido de la ventana, no la ventana | `FacetUiCheck.cs:150-196` | PNG 980×800, 72.088 B, legible; `--facetui` ya no crea una ventana |
| Un diagnóstico nunca abre diálogo modal: escribe `crash.log` y sigue | `App.xaml.cs:671-681` | corrida del 14:24: una entrada 1816 en el cierre, sin diálogo, exit 0 y la cadena siguió |

Medición observada: `--resolvertest` 21/21, `edition 12/16`, `recording-only 4/16`,
`nothing 0/16`, `facets 8/16`; las 8 sin facet tienen label genérico o vacío; 0 filas
discrepan de `FacetRules.Resolve`; segunda corrida idéntica; `library.json` y
`settings.json` idénticos y `writes attempted=0`.

Negativo del check: `tools/verify-facet.ps1 -ExpectUseful 16` → `VERDICT: FAIL`,
exit 1, mensaje "facet count is 8/16 with a usable label, expected 16/16", `writes
attempted=0`, `library identical=True`, y el reporte `reports/facet/facet-20261208-140654.json`
como artefacto.

Regresión del mismo turno: `verify-modes` PASS 11/11 (off: `attempts=0 sent=0 candidates=0`),
`verify-ab` PASS 21/21, `verify-resolve` PASS 25/25, `verify-a6` PASS 25/25 (12/16, 4/16,
label+facet 8/16). `facet.csv` `1038a557…|2602`, `library.json` `5f206b02…|2589687` y el
`.gguf` `1adf0b11…|986048768` sin cambios.

Límites declarados: la corrida completa hace dos replays de red (237 s medidos), por eso
las aserciones de conteo solo se agregan cuando el replay es de 16 filas; una corrida parcial
(`--rows N`) reporta el bloque pero no finge un 8/16. El PNG se rinde sin mostrar la ventana
(Measure/Arrange sobre el contenido, sin HWND). La cabecera del CSV se carga como regla
(ver §1) y se deja.

## 6. Cierre del riesgo residual (aceptación final, 2026-12-08)

La cadena de aceptación del 18:02 volvió a dejar dos entradas 1816 en `crash.log`
(18:08:49 y 18:12:21), una al final de `--resolvertest` y otra al final de la corrida de
facet. Eran manejadas (sin diálogo, exit 0), pero incumplían el criterio "`crash.log` no
crece durante los checks". Causa: **toda** corrida de diagnóstico creaba `MainWindow` por
`StartupUri`, aunque el check no la usara; en esta sesión el heap de escritorio rechazó
un mensaje de posición (`HwndTarget.UpdateWindowSettings`, Win32 1816) y el manejador lo
registró. No era un fallo del resolver ni del facet.

Cambios (solo lo que faltaba, sin tocar F1-F5):

| Cambio | Dónde | Efecto |
|---|---|---|
| `App.xaml` sin `StartupUri`; la ventana normal se crea en `OnStartup` | `App.xaml:1-6`, `App.xaml.cs:606-614` | la app normal abre igual; los seis checks no crean HWND |
| Los seis checks se despachan antes de que exista ventana | `Metadata/HeadlessDiagnostic.cs:18-155`; `App.xaml.cs:343-346`, `:618-638` | mismos códigos de salida (1; 2 si `--a6check` lanza) y mismos reportes |
| `ShutdownMode.OnExplicitShutdown` en modo headless | `App.xaml.cs:346` | sin ventana, el proceso termina solo por `Shutdown(code)` |
| `--abui` mide/arregla el contenido y renderiza sin `Show()` | `Metadata/AbUiCheck.cs:234-251`, `:135`, `:54` | PNG 980x800, sin HWND; check renombrado a "built and laid out without showing" |

Evidencia del mismo turno (2026-12-08, 18:40:46 -> 18:55:16, 868 s):

| Gate | Resultado | Artefacto |
|---|---|---|
| `tools\verify-modes.ps1` | PASS 11/11, exit 0 | `reports\modes\modes-20261208-184048.json` |
| `tools\verify-ab.ps1` | PASS 21/21, exit 0 (abui 10/10) | `reports\ab\ab-20261208-184055.json`, `abui-20261208-184055.png` (68.082 B) |
| `tools\verify-facet.ps1` | PASS 20/20, exit 0 | `reports\facet\facet-20261208-184112.json`, PNG 72.088 B |
| `tools\verify-resolve.ps1` | PASS 25/25, exit 0 | `reports\resolve\resolve-20261208-184411.json`, `resolve-ui-20261208-184411.png` (68.903 B) |
| `tools\verify-a6.ps1` | PASS 25/25, exit 0 (12/16, 4/16, 8/16) | `reports\a6\a6-20261208-184734.json` |
| `tools\verify-facet.ps1 -ExpectUseful 16` | FAIL, exit 1, "expected 16/16" | `reports\facet\facet-20261208-184922.json` |
| `tools\verify-facet.ps1` (replay final) | PASS 20/20, exit 0 | `reports\facet\facet-20261208-185218.json` |

`crash.log`: 8 entradas antes y 8 después de la cadena completa (delta 0; 13.390 B sin
cambios). `--modetest` y `--facetui` reportaron `MainWindowHandle=0`; `--abui` corre por el
mismo camino sin `Show()`.

Arranque normal comprobado tras mover la creación de la ventana: el proceso abre con HWND
y título "Reproductor multimedia - iTunes Dark", y `library.json` queda idéntico
(`5f206b02...|2589687`). El smoke se cierra con `Stop-Process` para no escribir ajustes.

Límite declarado: los demás interruptores de diagnóstico que no son los seis de metadatos
siguen abriendo la ventana principal como antes (fuera del alcance de F1-F5); solo los seis
de la aceptación son headless. Los métodos antiguos de `MainWindow` para esos seis quedan
como respaldo no alcanzado; el despacho real es `HeadlessDiagnostic`.
