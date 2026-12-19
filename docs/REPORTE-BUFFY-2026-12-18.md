# Reporte para OpenCode — trabajo de Buffy (2026-12-17/18)

Autor: Buffy (agente Freebuff).
Proyecto: `C:\Users\adminstrators1\.config\freebuff-desktop\local-projects\ea8c36bc-3c1c-4546-8cda-2ca661042f72` (WmpDark, sin git; solo working tree).
Corte: después del cierre registrado de **1.0.0-beta.12** (17 dic 2026, 16:25; `reports\identity\LAST.txt` PASS 13/13). Todo lo de este reporte es posterior a ese cierre.
No se trabajó en el proyecto de calibración ni en el prototipo JS de FM KPAS (salvo los WAV de prueba ya pedidos).

## Estado base que no cambió

- `WmpDark.csproj`: `Version 1.0.0-beta.12`, `FileVersion 1.0.0.12`, `AssemblyVersion 1.0.0.0`.
- Exe compilado: `src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe` (175.104 B, 18 dic 11:18).
- Instalador: **no se reconstruyó**. El último sigue siendo `installer\out\WmpDark-Setup-1.0.0-beta.11.exe` (16 dic).
- Copia instalada `C:\Program Files\WmpDark\WmpDark.exe` (13 dic): **no se tocó**.
- Sin commits (el proyecto no tiene `.git`). No se agregaron tests a `src\WmpDark.Tests\`.

## 1. FM KPAS integrado en WmpDark

El prototipo aislado en `..\be4670c7-18ee-4720-9c3c-6b3e8a6fdc43\fm-kpas` (Node.js, puerto de EffeTune "FM Radio Simulator") se portó a C# dentro de la app, detrás de un botón de la barra. Parámetros fijos: **Emphasis 75 µs, Signal 30 dBµV, Estéreo, Mix 100 %**. No hay controles de parámetros en la UI.

- `src\WmpDark\Playback\FmKpasProcessor.cs` (nuevo, 63 KB): núcleo DSP en C# (preénfasis, limitador, MPX estéreo con piloto de 19 kHz, modulación FM, ruido de antena con semilla fija, filtro de FI, limitador, discriminador, PLL, deénfasis, mezcla). Mismo plan de tasa de muestreo que la referencia.
- `src\WmpDark\Playback\FmKpasSampleProvider.cs` (nuevo): etapa `ISampleProvider` de NAudio después del ecualizador. Apagado = pasa la señal intacta. Encendido = procesa en bloques de hasta 8192 frames y devuelve el mismo número de frames (no cambia duración, búsqueda ni transiciones). Solo estéreo y tasas soportadas por el procesador.
- `src\WmpDark\Playback\NativePlayer.cs`: campo `_fm`, `ApplyFmKpas(bool, FmKpasOptions?)`, propiedades `FmKpasInPath` / `FmKpasEnabled`; la etapa se inserta en la cadena nativa (studio y hi-res); con FM activo y una tasa no soportada se usa la cadena normal con `HiResFallbackReason`.
- `src\WmpDark\Settings.cs`: `FmKpasEnabled` (bool, persistido en `settings.json`).
- `src\WmpDark\MainWindow.xaml`: botón `FmKpasBtn` en la barra (texto `FM`, tooltip con los parámetros). `MainWindow.Tools.cs`: `FmKpas_Click`, `UpdateFmKpasVisual` (color de acento cuando está activo), arranque que aplica el ajuste guardado, línea de estado `FM KPAS on - Signal 30 dBuV, Emphasis 75 us, Stereo, Mix 100%` / `FM KPAS off`, y el diagnóstico `RunFmKpasTest`.
- `src\WmpDark\Localization.cs` y `Localization.Extra.cs`: tooltip y estados en 12 idiomas.
- `tools\verify-fmkpas.ps1` (nuevo, gate) + `--fmtest` (en `App.xaml.cs`/`MainWindow.xaml.cs`): build, perfil scratch, 12 checks.
- `tools\fixtures\fmkpas\` (nuevo): `fm-input-44k.wav` y `fm-ref-30-44k.wav` (referencia JS con Signal 30/75 µs/Estéreo/Mix 100).

Verificación registrada:
- `tools\verify-fmkpas.ps1` → `GATE_EXIT=0`, `VERDICT: PASS`; reporte `reports\fmkpas\fmtest-20261217-184447.txt`, `reports\fmkpas\LAST.txt`.
- Checks del reporte: `buttonInToolbar=PASS` (visible, ancho 37, texto `FM`), `buttonOn=PASS` (clic → `settings.FmKpasEnabled=True`, `native=True`, estado y color de acento), `buttonOff=PASS`, `fixtureFormat=PASS`, `dspMatchesReference=PASS` (`maxDiff=0.0000006`, umbral `0.0002`, 52920 frames), `blockSplitStable=PASS` (`maxDiff8192vs3001=0.0`), `signal40Differs=PASS` (`0.0043463` vs umbral `0.001`), `deterministic=PASS` (bit idéntico), `comparatorRejectsMismatch=PASS` (negativo), `nativeStudioChain=PASS`, `nativeHiResChain=PASS`, `nativeBypass=PASS`, `fmkpas=PASS`.
- Prueba en vivo con el exe compilado y perfil scratch (18 dic 08:20–08:22, `_tmp-live-check.ps1` + UI Automation): `reports\fmkpas\live-report.txt` (ventana `Reproductor multimedia - Midnight`, botón `FM` encontrado, clic 1 → `FmKpasEnabled=True` y estado encendido, clic 2 → `False`, clic 3 → `True`, `crashLog.exists=False`, `exitCode=0`), capturas `window-on.png` / `window-off.png` y `live-fm-on.png` / `live-fm-off.png`.
- El dueño probó el botón en la app real y confirmó: "Funciona.".
- No se evaluó el sonido por oído y no se afirma calidad de audio.

## 2. Marca de la pista actual en la tabla de la biblioteca (panel izquierdo)

La tabla de la biblioteca marca la pista seleccionada en la lista de reproducción (panel derecho), con respaldo en la pista que suena si no hay selección. Se sincroniza al cambiar la selección y hace `ScrollIntoView`.

- `src\WmpDark\LibraryIndex.cs`: `LibraryRow.IsCurrent` (INotifyPropertyChanged).
- `src\WmpDark\Theme.xaml`: `NowPlayingBrush` (`#474CC2FF`, acento al 28 % de alfa) y `DataTrigger` de `IsCurrent` sobre la fila (fondo teñido + borde de acento).
- `src\WmpDark\ThemePalettes.cs`: `NowPlayingBrush` en la lista de recursos de paleta y repintado al cambiar de paleta.
- `src\WmpDark\MainWindow.xaml`: `RowTitle` pasa a acento `SemiBold` y borde/fondo de acento en la fila marcada.
- `src\WmpDark\MainWindow.Library.cs`: `PaneSelectedPath()`, `PlaylistList_SelectionChanged`, `UpdateLibraryNowPlaying(bool reveal)`, `RunNowPlayingHighlightTest`.
- `src\WmpDark\App.xaml.cs` / `MainWindow.xaml.cs`: interruptor `--nowplayingtest <reporte>`.
- `tools\verify-nowplaying.ps1` (nuevo gate; exige `nowplaying=PASS`, `albumOrder=PASS`, PNG junto al reporte y perfil real sin cambios).

Verificación registrada:
- `powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\verify-nowplaying.ps1` → `GATE_EXIT=0`, `VERDICT: PASS`; reporte `reports\nowplaying\nowplaying-20261218-111807.txt`, PNG homónimo, `reports\nowplaying\LAST.txt`.
- Checks del reporte: `rowsReady=PASS`, `noneWhenNothingSelected=PASS`, `selectedRowMarked=PASS`, `rowMarkedAcrossColumns=PASS` (fondo/tinte `#474CC2FF`, marco/acento `#FF4CC2FF`, título `SemiBold`, ancho de fila 668 / contenido 650), `otherRowsPlain=PASS`, `markFollowsSelection=PASS`, `markFollowsPalette=PASS` (iTunes Light `#47007AFF`), `screenshotWritten=PASS` (67.250 B), `albumOrder=PASS`, `nowplaying=PASS`.
- Corrida extra con una copia temporal de la biblioteca real (3477 filas): `rowsReady=PASS rows=3477`, `rowMarkedAcrossColumns=PASS rowWidth=1124 contentWidth=1106`, `albumOrder=PASS`, `nowplaying=PASS`. La copia temporal se borró.
- El dueño confirmó con capturas que la fila marcada es la que suena en DANZA, ESCRITO ESTA y DEJAME QUE TE ALABE.

## 3. Orden de la tabla del álbum igual al de la lista de reproducción

Problema reportado por el dueño: en DANZA (EDGAR ROCHA) la tabla mostraba "El anhelo de mi vida" primero y la playlist lo tenía en la posición 8.

Causa real: `08 EDGAR ROCHA - El anhelo de mi vida.wav` tiene `TrackNumber=0` y `DiscNumber=0` en `library.json`; la tabla ordenaba por etiqueta (Disco, Número, Título) y lo mandaba al inicio (0), mientras la playlist (armada desde el grupo del álbum en orden de `_library` = nombre de archivo) quedaba en 01…10. No era un fallo del motor de reproducción: la playlist sonaba en el orden correcto.

Solución en `src\WmpDark\MainWindow.Library.cs`:
- `AlbumTrackOrder`: disco = `DiscNumber > 0 ? DiscNumber : 1`; luego `TrackNumberOrFileName`; luego título.
- `TrackNumberOrFileName`: usa `TrackNumber` si es > 0; si no, toma el número inicial de 1–3 dígitos del nombre de archivo cuando le sigue espacio, `.`, `-`, `_` o fin; si no hay, `int.MaxValue`.
- `AlbumViewTracks`: aplica ese orden también cuando el usuario ordena la tabla por `Title` (respeta `_sortAscending`).
- `AddSongRows` (modo por álbum) y `TracksInGroup` (vista Álbumes, "Reproducir todo" y grupo) usan el mismo orden, para que tabla, grupo y playlist coincidan.
- `RunNowPlayingHighlightTest`: fixture `Order fixture` en subcarpeta `OrderFixture` (TrackNumber 1, 3, 0 y 4; el 0 con número en el nombre) y chequeo `albumOrder` sobre tabla, grupo, `VisibleTracks` (playlist) y numeración 1..4.
- `tools\verify-nowplaying.ps1` exige `albumOrder=PASS`.

Resultado: `albumOrder=PASS table='First | El anhelo | Third | Fourth' group='First | El anhelo | Third | Fourth' playlist='First | El anhelo | Third | Fourth' numbers=1,2,3,4`.
El dueño lo verificó en la app real en DANZA ("El anhelo de mi vida" en la posición 8), ESCRITO ESTA (empieza por "Vamos a estar de fiesta") y DEJAME QUE TE ALABE (empieza por "Admirable eres tú"); la playlist existente no hubo que rearmarla.

## Archivos tocados en este tramo

Nuevos:
- `src\WmpDark\Playback\FmKpasProcessor.cs`
- `src\WmpDark\Playback\FmKpasSampleProvider.cs`
- `tools\verify-fmkpas.ps1`
- `tools\verify-nowplaying.ps1`
- `tools\fixtures\fmkpas\fm-input-44k.wav`, `fm-ref-30-44k.wav`
- `docs\REPORTE-BUFFY-2026-12-18.md` (este archivo)

Modificados:
- `src\WmpDark\Playback\NativePlayer.cs`
- `src\WmpDark\Settings.cs`
- `src\WmpDark\MainWindow.xaml`
- `src\WmpDark\MainWindow.Tools.cs`
- `src\WmpDark\MainWindow.xaml.cs`
- `src\WmpDark\MainWindow.Library.cs`
- `src\WmpDark\App.xaml.cs`
- `src\WmpDark\LibraryIndex.cs`
- `src\WmpDark\Theme.xaml`
- `src\WmpDark\ThemePalettes.cs`
- `src\WmpDark\Localization.cs`
- `src\WmpDark\Localization.Extra.cs`

Evidencia nueva en `reports\fmkpas\` y `reports\nowplaying\`.

## Lo que no se tocó / invariantes

- `library.json` del perfil real: no lo modificaron los gates (verifican hash antes/después). Al escribir este reporte la app del dueño lo tiene en uso: 2.607.933 B, SHA-256 `8cb0e22f…3202`, 18 dic 11:28; `settings.json` 749 B, `65c2fc1f…f0d3`, 18 dic 12:57. No son cambios de los gates.
- `crash.log`: 13.390 B, del 8 dic, sin crecimiento en las corridas de 18 dic.
- `Metadata\facet.csv`, `models\Qwen2.5-1.5B-Instruct-Q4_K_M.gguf`: intactos.
- Instalador, instalación en `C:\Program Files\WmpDark`, versión de `csproj`, `README.md`, `docs\CHANGES-*.md`: sin tocar.

## Límites y pendientes

- No se ejecutó `dotnet test` en este tramo; la cobertura nueva está en los dos gates `verify-*.ps1`, no en `WmpDark.Tests`.
- No se reconstruyó el instalador ni se instaló nada: la copia instalada sigue en la versión del 13 dic. El exe probado por el dueño es el de `src\WmpDark\bin\x64\Release\net10.0-windows\`.
- FM KPAS solo se aplica en estéreo y en las tasas de muestreo que soporta el procesador; en el resto la reproducción continúa sin FM y el motivo queda en `HiResFallbackReason`.
- No hay controles de UI para los parámetros de FM: son fijos (30 dBµV, 75 µs, Estéreo, Mix 100 %) por decisión del dueño.
- Observación vista en las capturas de ESCRITO ESTA (preexistente, no tocada): algunos títulos muestran `�` por la codificación de las etiquetas del archivo original.
- No hay git: no hay commit ni rama.

## Cómo reproducir

```powershell
cd C:\Users\adminstrators1\.config\freebuff-desktop\local-projects\ea8c36bc-3c1c-4546-8cda-2ca661042f72
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\verify-fmkpas.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\verify-nowplaying.ps1
```

Ambos corren `build.cmd` (Release, x64) y escriben su reporte en `reports\fmkpas\` o `reports\nowplaying\` y su `LAST.txt`.
