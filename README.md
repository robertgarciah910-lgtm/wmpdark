# Media Player — Dark

**WmpDark** es un front-end independiente de terceros que aloja el control ActiveX de Windows Media Player Legacy para la reproducción, y añade un motor de audio WASAPI nativo para el ecualizador, la reproducción sin pausas (gapless) y la nivelación de volumen que ese control no expone. No es un clon ni un complemento de WMP: el control es el propio `wmp.dll` de Microsoft, alojado en la ventana de este programa.

La interfaz es personalizable (skins/temas): la paleta predeterminada **Midnight** puede cambiarse por la apariencia de iTunes, en vivo.

Dos motores, una sola ventana:

| Motor | Se usa para | Lo que habilita |
| --- | --- | --- |
| **Control ActiveX de WMP** (`wmp.dll`) | Video, streams y cualquier formato de audio que el motor nativo no pueda abrir | Los códecs reales de WMP, visualizaciones de WMP, el comportamiento de transporte familiar |
| **Motor WASAPI nativo** (NAudio) | Audio: MP3, WAV, FLAC, M4A/AAC, WMA, OGG/Opus, AIFF | Ecualizador real de 10 bandas, preamp, cambio sin pausas entre pistas, forma de onda en vivo, Auto-DJ |

El control incrustado de WMP no expone ecualizador: sus únicos ajustes de audio por `IDispatch` son volumen, balance y silencio. El motor nativo es lo que hace posible el ecualizador; WMP sigue siendo la ruta de respaldo y la ruta de video.

```
src/WmpDark/          app WPF (.NET 10, x64)
build.cmd             compilación release en un paso
```

## Qué se agregó de cada producto

### Windows Media Player Legacy

| Función de WMP | Estado en esta versión |
| --- | --- |
| Motor de reproducción, códecs, lector de etiquetas | Alojado, sin cambios |
| Biblioteca (Canciones / Artistas / Álbumes / Géneros) | Reconstruida como índice propio de esta app |
| Agregados recientemente / Más reproducidos | Sí: ambos nodos leen el índice y los contadores de reproducción |
| Visualizaciones (Bars, Ambience, Battery, Plenoptic, Spikes) | Funcionando; el selector escribe la misma preferencia que WMP lee y luego recrea el control |
| Ecualizador / SRS | WMP no expone ninguno en esta versión; lo proporciona el motor nativo |
| Listas de reproducción (M3U, WPL) | Abrir y guardar |
| Ubicación del archivo / Propiedades | Clic derecho en cualquier canción o álbum: abrir carpeta, copiar ruta o ver propiedades |
| Uso compartido de medios (DLNA) | El panel controla `WMPNetworkSvc` y `wmpnscfg.exe` |
| Copiar / Grabar / Sincronizar | Detecta hardware y delega a WMP en modo completo (sin cambios) |
| Skins (`.wmz`) | No es posible: Microsoft terminó el soporte de skins en WMP Legacy el 10 nov 2026 para Windows 11 24H2+, y las clases necesarias no están presentes |

### MediaMonkey Standard

| Función | Estado |
| --- | --- |
| Biblioteca para todos los medios | Sí: índice propio, ordenable, buscable, cuadrícula de portadas |
| Auto-etiquetado desde varias fuentes | Sí: MusicBrainz, Discogs, iTunes, Deezer, AcoustID (pista individual y por lotes) |
| Eliminación de duplicados | Sí: por etiquetas y por huella de audio, elimina a la Papelera de reciclaje |
| Organizar archivos en carpetas | Sí: plantilla con vista previa, mover o copiar |
| Ecualizador y DSP | Sí: 10 bandas biquad, preamp, presets (motor nativo) |
| Listas de reproducción | Sí: M3U/M3U8/WPL |
| Reportes | Sí: CSV y HTML oscuro |
| Calificaciones y estadísticas | Sí: 1–5 estrellas por pista (un álbum califica todas sus pistas), conteo y última reproducción |
| Modo fiesta | Sí: bloquea edición/eliminación de la lista |
| Auto-DJ | Sí: continúa con una pista relacionada de la biblioteca |
| Compartir (DLNA / UPnP) | Sí: mediante el servidor propio de Windows |
| Sincronización con dispositivo | Parcial: usa Auto-organizar en modo copia a una carpeta; sin base de datos de dispositivo portátil |
| Podcasts, WiFi sync, nube, servicios en línea | No implementado (ver Límites) |

### MediaMonkey Gold

| Función | Estado |
| --- | --- |
| Organización automática | Por lotes, con vista previa y confirmación explícita |
| Etiquetado automático | Por lotes, hasta 25 pistas por ejecución, mejor coincidencia ≥ 65% |
| Nivelación automática de volumen | Sí: una ganancia medida por pista, aplicada por el motor nativo |
| Conversión/codificación personalizada de alta velocidad | No implementado |
| Grabación profesional de CD | No implementado (se delega a WMP) |
| Colecciones personalizadas | Sí: nombre + reglas AND, guardadas y seleccionables |
| Localizar archivos faltantes | Sí: re-enlaza por nombre, prefiriendo el mismo tamaño |
| Temporizador de apagado | Sí: cuenta regresiva, desvanece los últimos 10 segundos, detiene y restaura volumen |

## La biblioteca

`_wmp.mediaCollection` no se usa a propósito: el catálogo de WMP se bloquea en el primer acceso en versiones actuales y congelaba la app durante la investigación. La app mantiene su propio índice:

1. Recorre **solo las carpetas que indiques** en **Administrar carpetas** — no se agrega nada automáticamente, y cada raíz se indexa recursivamente.
2. En la primera indexación lee la biblioteca de WMP en segundo plano solo para semillas (conteo/reproducción/última vez/rating).
3. Escribe el índice en `%LOCALAPPDATA%\WmpDark\library.json`. Un inicio en caliente carga el caché primero.
4. Muestra Canciones con columnas ordenables y filtro de búsqueda; el panel izquierdo navega Artistas/Álbumes/Géneros/Agregados recientemente/Más reproducidos.
5. Las etiquetas se leen con TagLib#; el conteo/reproducción/última vez viven en `trackstats.json`.

## Reproducción y cola

- **Siguiente / Agregar a la cola.** Menú contextual en Canciones, panel de Álbum o lista de reproducción.
- **Auto-DJ.** Al terminar la cola, encola una pista relacionada de la biblioteca.
- **Gapless (sin pausas).** El motor nativo precarga la siguiente pista conocida.
- **Teclas multimedia.** Reproducir/Pausar, Siguiente, Anterior del teclado.
- **Portadas.** Portada embebida en etiquetas o archivos de portada en la carpeta.

## Ecualizador y visualizaciones

- **Ecualizador de 10 bandas** (motor nativo): preamp + bandas de 31 Hz a 16 kHz, presets (Flat, Rock, Pop, Jazz, etc.), guardar/eliminar presets propios.
- **Visualizaciones de WMP** (control ActiveX): Bars, Ambience, Battery, Plenoptic, Spikes (según disponibilidad del sistema).

## Temas

- **Midnight** (predeterminado) e **iTunes Light**. Cambio en vivo desde Configuración.

## Herramientas (Tools)

Incluye: Administrar carpetas, Etiquetas y metadatos (automático/manual, por pista o lote), Disco faltante (código de barras/matriz/catálogo), Duplicados, Organizar archivos, Nivelar volumen, Reportes, Copiar/Grabar/Sincronizar, Compartir medios (DLNA), Colecciones, Localizar archivos faltantes, Temporizador, Idioma, Asistente de etiquetas con IA local (opcional, modelo GGUF), etc.

## IA local (opcional)

La ayuda de IA para etiquetas usa un modelo GGUF local (LLamaSharp). No se incluye en el instalador normal; el usuario lo importa o descarga por URL. La variante de instalador **AI** puede incluir el modelo. Tokens/claves son por usuario (DPAPI/variables de entorno), nunca en el instalador.

## Compilar

```powershell
dotnet build src\WmpDark\WmpDark.csproj -c Release -p:Platform=x64
```

El exe queda en `src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe`. Mantén junto a él `WmpDark.dll` y `WmpDark.runtimeconfig.json`. x64 coincide con el `C:\Windows\System32\wmp.dll` de 64 bits.

## Diagnóstico

```text
WmpDark.exe --selftest report.txt                  # host del motor + reproducción (motor nativo)
WmpDark.exe --selftest report.txt --play file.mp3  # igual, con una pista
WmpDark.exe --library report.txt                   # lectura de etiquetas sobre la carpeta de música
WmpDark.exe --library-ui report.txt                # ruta completa de biblioteca, luego salir
WmpDark.exe --library-rebuild report.txt           # igual, tras reconstrucción completa
WmpDark.exe --metadata report.txt --title "..." --artist "..." [--album "..."]
WmpDark.exe --tagtest report.txt --file copy.mp3 [--cover URL]
WmpDark.exe --toolstest report.txt                 # construir la ventana de herramientas
WmpDark.exe --rowmenu report.txt                   # abrir menús contextuales de filas de álbum
WmpDark.exe --queuemenu report.txt                 # abrir menú de fila de lista y hacer clic en sus items
WmpDark.exe --windowshot shot.png [--searchtext "..."]   # renderizar la ventana completa a PNG
WmpDark.exe --layouttest report.txt                # maximizado: transporte y estado quedan dentro del área
WmpDark.exe --audiotest report.txt                 # barra de estado muestra contenedor/codec/bit depth/rate/canales/bitrate
WmpDark.exe --separatetest report.txt --separate-file "song.mp3"  # instalar modelo, separar, medir stems
WmpDark.exe --hiratestest report.txt               # salida hi-res: formato exclusivo, bypass DSP, fallback
WmpDark.exe --hosttest report.txt                  # cada host de audio (WASAPI, DirectSound, MME) abre
WmpDark.exe --devicetest report.txt                # Rip/Burn/Sync muestran su panel (PNG por sección)
WmpDark.exe --volumetest report.txt                # volumen/silencio llegan a las muestras en ambas cadenas
WmpDark.exe --transporttest report.txt             # pausa mantiene, reanudar continúa, stop termina
WmpDark.exe --playbacktrace report.txt             # pista real de álbum, cola gapless, teclas multimedia
WmpDark.exe --queuecheck report.txt                # play, Play next, Add to queue, seguir el límite
WmpDark.exe --theme "iTunes Light" --library-ui report.txt   # renderizar paleta y salir
WmpDark.exe --lang de --library-ui report.txt      # renderizar shell traducido y salir
WmpDark.exe --langtest report.txt                  # cambiar todos los idiomas en Tools
WmpDark.exe --tagdump report.txt --roots "C:\a|C:\b"      # bloques de etiquetas y campos de álbum por archivo
WmpDark.exe --albumreport report.txt --roots "C:\a|C:\b"  # álbumes por carpeta: clave vieja vs nueva
WmpDark.exe --albumaudit report.txt [--roots "C:\a|C:\b"] [--limit N]  # auditoría de álbum
```

`--roots` acepta varias carpetas separadas por `|` (no `;`).

Si un menú o popup falla, WmpDark registra la excepción en `%LOCALAPPDATA%\WmpDark\crash.log`, te avisa una vez y sigue ejecutándose.

## Límites

- **Ecualizador, preamp, forma de onda y nivelación solo en motor nativo.** La reproducción por fallback WMP y el video no tienen EQ ni nivelación.
- **La salida hi-res cambia DSP por exactitud.** Con hi-res activo, ecualizador y nivelación no aplican; volumen/silencio siguen funcionando. DSD (`.dsf`/`.dff`) no es compatible.
- **La nivelación mide RMS, no EBU R128.** Es una corrección tipo ReplayGain, no un medidor broadcast; no escribe etiquetas (queda en `leveling.json`).
- **Gapless cubre solo el orden conocido de cola.** Shuffle, Auto-DJ y repeat-one reinician el dispositivo en el límite; nunca se solapan pistas.
- **Reglas de colecciones son solo AND** (sin OR/orden guardado).
- **Calificaciones y conteos se guardan por ruta** en `trackstats.json`, no en etiquetas.
- **Formatos nativos**: MP3, WAV, AIFF, FLAC, M4A/AAC, WMA, OGG/Opus (según soporte del sistema). Lo demás cae a WMP.
- **Discogs** requiere token; **AcoustID** requiere clave de app y `fpcalc.exe`. **freedb/GNUDB** necesita el ID del disco.
- **Skins (`.wmz`)** no compatibles en esta línea de WMP.
- **No implementado:** crossfade, SRS, conversión/codificación, grabación profesional de CD, podcasts, WiFi sync, nube, streaming ilimitado, plugins.
- **DLNA** sirve la biblioteca de WMP, no el índice de esta app.
- La superficie de video es una ventana nativa, por lo que WPF no puede dibujar encima.
- Las portadas vienen de etiquetas embebidas o archivos de carpeta (`Folder.jpg`, `Cover.jpg`, `front.jpg`, etc.). Gana la más reciente; WMP thumbnails no se usan.
- Compartir medios puede requerir aprobación de administrador (UAC).

## Comentarios / Feedback

Issues y comentarios: https://github.com/robertgarciah910-lgtm/wmpdark/issues

## Licencia

MIT License © 2026 Roberto García Pacheco. Ver `LICENSE`.

Este es un programa independiente que aloja el control de Windows Media Player que Microsoft expone en tu propia máquina; no contiene código ni assets de Microsoft y no modifica, parchea ni redistribuye binarios de Microsoft. Componentes de terceros: NAudio (MIT), NAudio.Vorbis (MIT), TagLib# (LGPL-2.1, referenciado como ensamblado NuGet, no modificado), Chromaprint/fpcalc (LGPL-2.1, proceso separado, no modificado).

## Firma de código

Este proyecto aplica al SignPath Foundation para firma de código gratuita para open source (aprobación pendiente). Los artefactos de release pueden estar sin firmar hasta completar la aprobación.

---

## English (original)


# Media Player — Dark

**WmpDark** is an independent, third-party front end that rehosts the Windows Media Player Legacy
ActiveX control for playback, and adds a native WASAPI audio engine for the equalizer, gapless
playback and leveling that control does not expose. It is not a clone and not a WMP plug-in: the
control is Microsoft's own `wmp.dll`, hosted in this program's window.

The shell is skinnable: the default **Midnight** palette can be swapped for the iTunes look, live.

Two engines, one window:

| Engine | Used for | What it unlocks |
| --- | --- | --- |
| **WMP ActiveX control** (`wmp.dll`) | Video, streams, and any audio format the native engine cannot open | The real WMP codecs, WMP visualisations, the familiar transport behaviour |
| **Native WASAPI engine** (NAudio) | Audio: MP3, WAV, FLAC, M4A/AAC, WMA, OGG/Opus, AIFF | A genuine 10-band equalizer, preamp, gapless track hand-off, live waveform, Auto-DJ |

WMP's embedded control exposes no equalizer at all — its only audio settings through `IDispatch`
are volume, balance and mute. The native engine is what makes an equalizer possible; WMP remains
the fallback and the video path.

```
src/WmpDark/          WPF app (.NET 10, x64)
build.cmd             one-step release build
```

## What was added from each product

### Windows Media Player Legacy

| WMP feature | State in this build |
| --- | --- |
| Playback engine, codecs, tag parser | Hosted, unchanged |
| Library browse (Songs / Artists / Albums / Genres) | Rebuilt as this app's own index |
| Recently added / Most played | Yes: both nodes read the index and the play counters |
| Visualisations (Bars, Ambience, Battery, Plenoptic, Spikes) | Working; picker writes the same preference WMP reads, then recreates the control |
| Equalizer / SRS | WMP exposes none on this build; provided by the native engine instead |
| Playlists (M3U, WPL) | Open and save |
| File location / Properties | Right-click any song or album: open its folder, copy the path, or read the properties sheet |
| Media sharing (DLNA) | Panel drives `WMPNetworkSvc` and `wmpnscfg.exe` |
| Rip / Burn / Sync | Detect hardware and hand off to full-mode WMP (unchanged) |
| Skins (`.wmz`) | Not possible: Microsoft ended skin support in WMP Legacy on 10 Nov 2026 for Windows 11 24H2+, and the skin class factories are absent on this build |

### MediaMonkey Standard

| Feature | State |
| --- | --- |
| Library for all media | Yes: own index, sortable, searchable, cover grid |
| Auto-tag from multiple sources | Yes: MusicBrainz, Discogs, iTunes, Deezer, AcoustID (single track and batch) |
| Duplicate removal | Yes: tag-based and audio-hash based, deletes to the Recycle Bin |
| Organize files into folders | Yes: template with preview, move or copy |
| Equalizer and DSP | Yes: 10 biquad bands, preamp, presets (native engine) |
| Playlists | Yes: M3U/M3U8/WPL |
| Reports | Yes: CSV and dark HTML |
| Ratings and play statistics | Yes: 1–5 stars per track (an album rates all its tracks), play count and last played, in the library and the properties sheet |
| Party mode | Yes: locks playlist editing and deletion |
| Auto-DJ | Yes: continues with a related track from the library |
| Share (DLNA / UPnP) | Yes: through Windows' own server |
| Device sync | Partial: use Auto-organize in copy mode to a device folder; no portable-device database |
| Podcasts, WiFi sync, cloud storage, online services | Not implemented (see Limits) |

### MediaMonkey Gold

| Feature | State |
| --- | --- |
| Automatic organization | Batch, with an explicit preview and confirm |
| Automatic tagging | Batch, up to 25 tracks per run, best match ≥ 65% |
| Automatic volume leveling | Yes: one measured gain per track, applied by the native engine |
| Custom auto-conversion / high-speed encoding | Not implemented |
| Professional CD recording | Not implemented (hand-off to WMP) |
| Custom collections | Yes: a name plus AND-joined rules, saved and selectable from the library header |
| Locate missing files | Yes: relinks by filename, preferring the same byte size |
| Sleep timer | Yes: counts down, fades the last ten seconds, stops and restores volume |

## The library

`_wmp.mediaCollection` is deliberately not used: WMP's catalog blocks on first access on current
builds and froze the app during investigation. The app keeps its own index instead:

1. Walk **only the folders you list** under **Manage folders** — nothing is added automatically, and
   each root is indexed recursively.
2. Read title / artist / album / genre / year / duration through **WMP's own tag parser**
   (`newMedia().getItemInfo(...)`), so values match what WMP shows, and fill any field WMP
   leaves empty from **TagLib#**. That matters for WAVs: WMP reports a title and a length but
   reads no artist or album out of their ID3 block, so without the second read a properly
   tagged rip indexes with a folder-name guess instead of its own tags.
3. Cache to `%LOCALAPPDATA%\WmpDark\library.json` with size and timestamp. Later starts re-read
   only new or changed files.

Scans are time-budgeted (60 ms per UI tick) so the window stays responsive. Measured on a 3181-file
library: **41 s full re-read, 2 s warm**.

The album table ends with three technical columns — **Sample rate**, **Bits** and **Channels** —
read once per file at scan time by the same reader the status bar uses, so a 24-bit / 96 kHz rip
shows what it is without opening its properties. They are optional like every other column: a
column collapses when no file in the view carries that fact, and an MP3 carries no bit depth, so
**Bits** simply disappears there. The catalog gained these fields, so the first start after this
change re-reads the files once.

Audio ripped by WMP often has no album or artist tag; folder layout (`Artist\Album\01 Title.wav`)
fills the gaps, and a tag always wins. The folder parser expects that `Artist - Album` order, so a
folder named `Album - Artist (Year)` with untagged files is read backwards — tag those files (or
name the folder `Artist - Album`) rather than rely on the guess. **Rebuild library** discards the
index and covers and re-reads everything.

### How albums are grouped

An album is **one rip folder**, never the track artist. Keying by performer was what made a
compilation show one tile per artist; keying by the album artist tag was what made a single rip show
two tiles, because that tag is not reliable across the files of one folder (some tracks carry it,
others do not, a few carry it with a track number glued on — `05. Paulino Bernal` — or in a broken
encoding):

- **Title**: trimmed, whitespace collapsed, accents and case folded, curly and straight apostrophes
  unified, and the different dash characters unified. `Música Cristiana 3` and `musica cristiana 3`
  are the same album. The title shown is the one most of the folder's files carry.
- **Group**: the file's folder — or that folder's parent when the folder is `Disc 1` / `CD 2` /
  `Disco 3`. Files that sit loose in a container such as `CD Rips` have no release folder, so they
  fall back to the album artist (`WM/AlbumArtist`, Vorbis `ALBUMARTIST`, MP4 `aART`). The track artist
  is never part of the key, so **Pistas** and **Artistas** are unchanged.
- **Performer under the album**: the album artist most of the files name (a leading track number is
  stripped); otherwise `Various artists` when the compilation flag is set (ID3v2 `TCMP`, Vorbis
  `COMPILATION`, MP4 `cpil`, ASF `WM/IsCompilation`) or the tracks name more than one performer;
  otherwise that one performer.
- **Two folders are two albums**, even with the same title and album artist: a `Con Manos Vacías`
  beside a `Con Manos Vacías (1)` is two rips, and the album check links them as versions when they
  share most of their songs.
- **Multi-disc**: disc number is not part of the key, and a track inside a `Disc N` folder takes the
  release folder's name as its album title, so a set whose discs are tagged differently still lands
  in one album. Titles that differ only by a `, Disc N` suffix inside one folder are also reported by
  `--albumreport`, so the tags can be tidied even though the tiles are already one.

**Add folder** indexes one more root. **Manage folders** lists every root with its track count and a
**Remove** button; removing a root drops its tracks from the library (the files stay on disk, and a
file still covered by another root stays indexed). The library starts empty on a new install, so the
first thing to do is add the folders you actually want — nothing under `Music` is picked up by itself.

The header trail (`Library \u203A Albums \u203A Search \u201Crock\u201D \u203A <album>`) is clickable: **Library**
returns to Songs, the section name lists that section's top level, and the arrow / `Alt+Left` /
`Esc` step back one level (album, then search, then the whole library). A search counts as a level,
so Back clears it; the `\u2715` in the search box does the same. Clicking the already-highlighted
sidebar entry also resets its drill-down or search.

## Tags, covers and metadata sources

**Tools → Tag & metadata** (or `Ctrl+T`) reads and writes tags with **TagLib#**, so ID3, Vorbis
comments, MP4 atoms and WAV chunks all work. Fields: title, artist, album artist, album, genre,
year, track, disc. Cover art is embedded and, when enabled, also written as `Folder.jpg` beside
the track.

| Source | Key needed | Notes |
| --- | --- | --- |
| **MusicBrainz** | No | Recording search plus Cover Art Archive. Rate-limited to one request per second, as required. |
| **Discogs** | Yes — free personal token | Release search; the top few releases are inspected for the matching track, number and duration. Add the token under Tools → Settings. |
| **iTunes Search** | No | Strong commercial catalogue, 600×600 artwork. |
| **Deezer** | No | Public API, high-resolution covers. |
| **AcoustID** | Yes — application key, plus `fpcalc.exe` | Audio fingerprint lookup. Put `fpcalc.exe` beside the app or on `PATH`; set the key in Settings. |
| **GNUDB / freedb** | No | CDDB disc lookup on its own panel. freedb shut down in 2020; GNUDB runs the same protocol. It is keyed by the disc's 8-character freedb ID, not by artist or title. |

Results are re-ranked: title/artist/album agreement is blended with the provider score, and karaoke,
tribute, backing-track and (unless you asked for them) live/remix versions are demoted. On the test
machine a MusicBrainz recording search for *Bohemian Rhapsody* returned 18 candidates; after ranking,
the iTunes studio original (*A Night at the Opera*, 1975) is first at 100%, and the Deezer live cuts
fall to 56–70%.

**Auto-tag selection** runs MusicBrainz + iTunes over the selected library tracks (maximum 25 per
run), applies the best match at ≥ 65% with a matching title, and reports how many were updated.

The **CD metadata (freedb)** panel looks up a disc ID, shows its artist / album / year / track list,
and can write that information to the playlist files when the playlist has exactly the disc's track
count. A freedb ID is produced by ripping tools; this app does not read the CD's table of contents.

## Tag assistant and the local model

**Tools → Tag assistant** builds suggestions from the library index and the file names only — no
server is asked and no source is forced on you. Each row says why it was suggested (a missing
title, `Track 07`, an artist that differs from its folder, and so on), and nothing is written until
you tick the rows and press **Apply selected**. A refused write is reported per file; when Windows
Controlled folder access is what stopped it, a banner offers **Allow this app** (the elevation
prompt) and a shortcut to Windows Security.

**Take an album to your AI…** turns one album into a JSON prompt and shows the answer it gets back:

- **Copy prompt** puts the prompt on the clipboard for whatever AI you already use, free or paid.
  Paste its answer into the box and **Check answer** validates it with the same parser that builds
  the review rows.
- **Ask local AI** runs a model on this PC. Put a GGUF file in `%LOCALAPPDATA%\WmpDark\models`
  (the largest file there is used); the app loads it once with LLamaSharp/llama.cpp, CPU only, and
  keeps it in memory for the session. On the test machine with Qwen2.5-1.5B-Instruct Q4_K_M, a
  whole 10-track album prompt came back as 441 tokens in 15.7 s (28.1 tok/s); the probe run peaked
  at about 1.2 GB of working set.
- **Ask my AI** posts the same prompt to an OpenAI-compatible endpoint set in that window; the URL,
  model id and key are saved in `settings.json` with the rest of the settings.

The window never writes tags: an answer becomes review rows, and Apply still needs your tick. The
optional local model is the only part of the app that expects a download (about 940 MB).

## Equalizer

The native engine runs a real DSP chain:

```
file → decode → stereo → 48 kHz → 10 peaking biquads → preamp → fade-in → volume → WASAPI
(next track pre-queued into the same chain, so the device never stops between tracks)
```

- 10 bands: 31, 62, 125, 250, 500, 1k, 2k, 4k, 8k, 16k Hz; ±15 dB
- preamp ±15 dB to make room for boosts
- presets: Flat, Rock, Pop, Jazz, Classical, Dance, Bass boost, Treble boost, Vocal, Loudness,
  Headphones; one custom curve is remembered
- coefficients are rebuilt on the audio thread when the UI publishes a new curve, so dragging a
  slider does not lock playback

The setting is stored in `%LOCALAPPDATA%\WmpDark\settings.json` and applied to every native track.
Video and WMP-fallback audio bypass it.

The 220 ms fade-in is applied only when *you* start a track. When one track hands over to the
next there is no ramp and no device restart: the following track is decoded and queued into the
same stream while the current one plays, so a live album runs straight through. See
[Gapless playback](#gapless-playback).

**Not provided:** SRS WOW, crossfade (tracks never overlap), convolution or VST effects.

## Hi-res output

Off by default. Tools → Settings → Playback → *Hi-res output* takes the output device
exclusively at the file's own sample rate:

```
file → decode → stereo → WASAPI exclusive (the device converts float 32 to its own width)
```

- no 48 kHz stage: a 44.1 kHz album stays 44.1 kHz, a 96 kHz FLAC stays 96 kHz, and 192 kHz
  material is taken at 192 kHz when the endpoint advertises it;
- the equaliser, preamp, fade and leveling are **not** in the path; the transport's volume and
  mute still are, applied in software at the file's rate, because exclusive mode leaves
  Windows' per-app mixer out of reach. At 100% the gain is exactly 1.0, so the samples reach the
  DAC unchanged;
- if the endpoint refuses the rate in exclusive mode, the same untouched stream is tried through
  shared WASAPI at the file's rate; if that is refused too, playback falls back to the normal
  48 kHz chain and the engine line reports the reason instead of pretending the device took it;
- gapless still works while consecutive tracks share a format; a track at another rate is opened
  at the boundary, which restarts the device;
- playback uses the Windows **default** output device, so a USB DAC has to be selected as default
  in Windows; there is no per-app device picker.

`--hiratestest` plays generated WAVs and records the negotiated format: exclusive 44.1, 96 and
192 kHz with `dsp=False`, the normal engine still at 48 kHz, and a refused 768 kHz falling back
with a reason.

## Audio host: WASAPI, DirectSound and MME

Tools → Settings → Playback → *Audio host* chooses which Windows API the native engine hands the
samples to. They are the same three hosts Audacity lists on Windows:

- **WASAPI (shared)** — default; the modern endpoint, with the Windows mixer in the path;
- **DirectSound** — the DirectX secondary buffer, fed as 16-bit PCM;
- **MME (WinMM)** — the waveOut mapper.

The choice saves itself in `settings.json` (`AudioHost`) and applies to the next track; the
engine line in the status bar names the host that actually opened. If the chosen host refuses
the stream, the engine line reports it and the same chain continues through MME instead of
going silent. *Hi-res output* is exclusive WASAPI only, so with DirectSound or MME selected the
switch is shown disabled: those hosts always run the shared 48 kHz chain.

`--hosttest` opens one generated WAV through each of the three hosts and fails when the device
did not take the chosen one; `--toolstest` walks the Settings list and checks that each choice
reaches `settings.json`, the player and the hi-res switch's enabled state, then restores yours.

## Windows Security and Controlled folder access

Windows' Controlled folder access (Windows Security → Virus & threat protection → Ransomware
protection) protects Music, Documents, Pictures, Videos and Desktop. A program it does not know
is refused when it writes there, and the tags and `Folder.jpg` of a library that lives in Music
are exactly that kind of write: the file is not read-only, nothing else has it open, and the
save still fails.

The player recognises that failure (`Metadata/FolderAccess.cs`): the tag assistant shows a banner
before Apply, and a refused save says *Windows blocked the write in that folder* instead of a raw
error. Tools → Settings → **Windows Security** shows whether the protection is on and whether this
`.exe` can write in the library's folder — a throwaway file is created and deleted there, so no
track is touched — and offers the two fixes Microsoft supports, both behind the administrator
prompt:

- **Allow this app** runs `Add-MpPreference -ControlledFolderAccessAllowedApplications` with this
  executable, which keeps the protection on for every other program. The allow list is per path,
  so a copy of the player moved somewhere else has to be allowed again;
- **Turn it off** runs `Set-MpPreference -EnableControlledFolderAccess Disabled` after asking for
  confirmation, because it disables the protection for the whole PC. The same card switches it
  back on, and Windows Security keeps its own copy of the switch.

The installer does the first fix for you. When the protection is on, setup adds the installed
`WmpDark.exe` to the allow list after it copies the files, and the uninstaller takes that entry out
again. The install is silent about it and the setup log records the result. An install for one user
without administrator rights cannot write the list, so there the button in Settings is the way in.

`--cfatest` proves the write path: it tries to create a file in the Music folder and in the first
folders of the library, writes the probed paths and the protection's state to the report, and
exits with 1 if any of them is refused. `--toolstest` checks the card exists and names the real
state, without pressing either administrator prompt.

`--transporttest` drives the Play/Pause, Stop and resume handlers and checks that pause holds
the position, resume continues and stop ends playback.

`--playbacktrace` repeats that with a real album track through the same route a library
double-click takes (the whole album queued, gapless hand-offs, hi-res exclusive) and covers the
cases that show up in use: when the transport reports "not playing" with the file still loaded
(a finished track, a device reset, the WMP control), Play continues from the current position
instead of restarting the song at 0:00; and the keyboard media keys (play/pause, stop, next,
previous) arrive as `WM_APPCOMMAND` and drive the same handlers. The report ends with a per-event
trace of the transport and the device.

The same trace is kept between sessions at `%LOCALAPPDATA%\WmpDark\transport.log`, capped at
128 KB with one `.old` file, so a failure in a real listening session can be read afterwards
without reproducing it. `SimulateStateForDiagnostics` — the hook the trace uses to fake an
`ended`/`stopped` state — refuses to run unless the process was started with `--playbacktrace`.

Only one copy of the player runs: launching the .exe again brings the running window forward
and exits instead of starting a second audio stream that the visible transport cannot control.

A maximized window stops at the monitor work area (`WM_GETMINMAXINFO`), so the transport and the
`Playing … / Engine:` line stay above the taskbar instead of running underneath it. `--layouttest`
maximizes the real window, reports the window, screen, work-area and row rects, and exits with 1
if any of those rows falls outside the area the screen actually shows.

Between `Playing …` and the engine label the status bar carries the playing file's own technical
facts, in the order a collector reads them: container, codec, bit depth, sample rate, channels and
bitrate — `FLAC | 24-bit | 96 kHz | Stereo | 2850 kbps`, or `WAV | PCM | 16-bit | 44.1 kHz | Stereo |
1411 kbps`. They come from the file header through TagLib#, with a plain RIFF/WAVE reader as the
fallback, and a fact the file does not carry is left out instead of printed as zero: an MP3 shows
no bit depth. The tooltip adds the path and the audio host the samples go through — WASAPI
exclusive on the hi-res path, the host chosen in Settings (WASAPI shared, DirectSound or MME) on
the studio chain, and the WMP engine when native audio is off. `--audiotest` writes WAVs whose headers it knows to the
byte, reads them back through the same reader and checks the status line against them; it exits
with 1 if the line is missing, stale or wrong.

## Gapless playback

WMP Legacy itself inserts a short silence between tracks. The native engine does not:

- when a track starts, the next track in the queue is opened ahead of time and handed to the
  running audio stream, so the last sample of one track is followed immediately by the first
  sample of the next — no device stop, no silence, no fade;
- the now-playing title, art and progress bar switch at the boundary, and the leveling gain for
  the incoming track is applied at that moment;
- the finished decoder is closed immediately, so a long queue holds at most two files open.

Gapless is used when the queue order is already known: a normal album or playlist run. Shuffle,
Auto-DJ and repeat-one choose their next track only when the current one ends, so those
boundaries restart the device and carry no fade. WMP-fallback audio and video are never gapless.

## Right-click on a row

The row menu works on songs and on albums, artists and genres:

- **Play next** — inserts the row right after the track that is playing. With nothing playing it
  starts there. A multi-row selection queues every selected row, group rows expanded to their
  songs. The engine's pre-queued track is dropped first, so the queue itself decides the next
  boundary and the new order still runs gapless.
- **Add to queue** — appends the row (or the selection) to the end of the playlist instead. Queue
  additions keep duplicates, unlike *Add to list*, which skips a track that is already listed.
- **Open folder location** — Explorer opens with the file selected. For an album the first track is
  selected, and the status bar says so when the album's tracks live in more than one folder (for
  example the same album in *CD Rips* and in *WAVs*).
- **Copy folder path** / **Copy file path** — the folder (or every file) the row stands for, one path
  per line.
- **Properties** — a sheet with the tags, total size, date added, rating, play count, last played and
  every folder the files live in, plus **Open folder** and **Copy paths**.
- **Rating** — 1–5 stars, or clear the rating. Rating an album rates all its tracks; album and
  artist rows show the average of their rated tracks. The library and tiles views sort by the
  **Rating** header, and the album list also sorts by **Title**, **Artist** and **Time**.

Ratings and play counts are kept in `%LOCALAPPDATA%\WmpDark\trackstats.json`, keyed by file path.
They survive **Rebuild library**, because that file is not the index; moving a file does lose its
entry, so relink with **Locate Files** before rating or expect to rate again.

## Right-click in the playlist

The **PLAYLIST** pane has its own menu, in the shape of the one Windows Media Player shows on a
queue row:

- **Play** — starts that row.
- **Remove from list** / **Move up** / **Move down** / **Move to top** / **Move to end** — the same
  edits as the toolbar buttons and `Alt+↑` / `Alt+↓`, on the row you right-clicked rather than on
  whatever was selected.
- **Separate vocals (AI)...** — the offline separator, described under *Vocal remover (AI)* below.
- **Rating** — 1–5 stars or clear, written to `trackstats.json` like the library menu does.
- **Open file location** — Explorer with the file selected.
- **Copy file path** — that one file, not the whole album.
- **Properties** — the same sheet the library rows show, for a single queue entry.

A right-click selects the row it lands on, and that selection stays: the pane only follows the
playing track when playback moves to another one, so it no longer takes the highlight back.

In party mode the queue edits are refused with the usual message; playing and the read-only items
still work.

## Vocal remover (AI)

Right-click a queue row and choose **Separate vocals (AI)...**. It runs UVR's
MDX-Net instrumental model on this machine through sherpa-onnx: no upload, no account, no key. The
first run downloads the 64 MB model (verified against its published SHA-256) into
`%LOCALAPPDATA%\WmpDark\models`; after that the tool works offline. A three minute song takes about
a minute and a half on a CPU (real time factor around 0.5 here), and the window reports what it
took.

- Stems are written to `%LOCALAPPDATA%\WmpDark\stems` as 44.1 kHz stereo WAV, named
  `<file> - instrumental.wav` and `<file> - vocals.wav`. **Your original file is never modified**,
  and nothing is written inside a music folder. Separating the same file again replaces its stems.
- The window offers **Play instrumental**, **Add both to playlist** and **Open stems folder**.
- The model isolates the instrumental and returns the voice as the residual, so the voice stem is
  the weaker of the two on dense mixes.
- A run cannot be interrupted in the middle: **Cancel** takes effect when the model returns.

## Colour palettes

The palette button in the title bar (left of the minimise button) and **Tools → Settings →
Appearance** both switch the whole shell instantly, including the library, playlist, transport,
menus, dialogs and the now-playing backdrop. The choice is saved in `settings.json`.

| Palette | Look |
| --- | --- |
| **Midnight** | The original WmpDark shell: near-black panels, ice-blue accent |
| **iTunes Light** | iTunes 12 for Windows: white content, pale grey chrome, system blue |
| **iTunes Silver** | The brushed-metal graphite of iTunes 8 to 10 |
| **iTunes Aqua** | Early-2000s Aqua: pale glass panels, deep blue highlights |
| **iTunes Dark** | Apple Music dark: near-black panels, pink-red accent |
| **RealPlayer** | RealPlayer 10: navy chrome, steel-blue edges, the Real blue transport |
| **Winamp** | Winamp 2: graphite metal, silver bevels, green LCD accent |
| **Spotify** | Spotify: near-black panels, `#121212`, the green accent |

Every colour comes from one palette object in `ThemePalettes.cs`, so the whole window recolours by
editing brush colours in place — no restart and no rebuilt windows. `--theme "iTunes Light"` starts a
session in a palette without saving it, which is how the light palettes are rendered for checks.

## Interface language

**Tools → Settings → Language** picks the interface language inside the app: Windows language,
English, Deutsch, Français, Español, Italiano, Português (Brasil), Русский, Українська, 中文（简体）,
العربية, العربية (فلسطين) and فارسی. Switching retranslates the title bar, transport, library,
playlist, row menus, Tools navigation, panels and buttons in place — no restart, and **no change to
the Windows display language**.

Arabic and Persian also mirror the layout, so the sidebar and transport controls sit on the right.
Chinese is Simplified; Palestinian Arabic is written like the Arabic entry and differs only in the
locale tag. Language names are always shown in their own script.

On first run the app follows the Windows display language when this build speaks it, otherwise it
stays English. The choice is stored as `Language` in `settings.json`; an empty value means "follow
Windows".

Every string is looked up from the English text in `Localization.cs`, so untranslated text simply
stays English rather than showing a key. Only strings the app itself sets are touched: data-bound
text such as track, album and artist names is never altered, and status messages the app wrote at
run time are left as they are. `--lang de` starts one session in a language without saving it.

## Library tools

- **Auto-organize** — pattern such as `{Artist}/{Album}/{Track:00} - {Title}`; tokens include
  `{AlbumArtist}`, `{Genre}`, `{Year}`, `{Disc}`. Always previews conflicts and unchanged files
  first; then move or copy.
- **Album check (auto-tag)** — after every scan each album is looked up on MusicBrainz (release
  search) and, when that misses, the iTunes Search API. Both are free and need no account, key or
  token. Results are cached in `%LOCALAPPDATA%\WmpDark\albumaudit.json`; an unchanged album is not
  queried again for 30 days. Albums that share most of their songs (a reissue, a live disc, a
  "pistas originales" set) are linked as versions of each other rather than treated as duplicates.
  Nothing is written automatically: *Apply album details* writes only album, album artist and year
  to that album's files, after a confirmation. Turn the post-scan check off with
  `AlbumAuditOnScan` in `settings.json`.
- **Duplicate finder** — groups by tag identity (title, artist, duration within ~2 s) and by audio
  identity (file length plus a SHA-256 of the first and last 64 KB). Anything spanning differently
  titled albums — the same song on a reissue, a live disc or an instrumental set, or identical
  audio on two releases — is listed as reference only and cannot be deleted, because it is a
  different version rather than a stray copy. Within one album, tag and audio matches are real
  duplicates, and so is the same album twice in two folders. Tick copies and send them to the
  Recycle Bin; the library index is updated.
- **Playlists** — *Save* / *Load* in the playlist pane; M3U, M3U8 and WPL, with relative paths
  resolved against the playlist file.
- **Reports** — Tools → Settings → Export CSV or HTML of the current index.
- **Auto-DJ** — when a track ends, picks a track sharing its genre or artist (random otherwise),
  appends it and plays it. Enable under Settings.
- **Party mode** — disables Remove / Clear / Delete so guests cannot edit the queue.
- **Waveform view** — native playback shows a large cover and a live waveform tapped after the EQ.

## Leveling, collections, missing files and the sleep timer

Four more MediaMonkey Gold features now live in **Tools**:

- **Volume leveling** (*Automatic Leveling*). *Analyze library* or *Analyze selected* decodes each file,
  measures its RMS level and peak, and stores one gain in `%LOCALAPPDATA%\WmpDark\leveling.json`.
  The target is a −18 dBFS average, no peak above −1 dBFS, boost capped at +12 dB and cut at
  −24 dB, so a loud master is turned down and a quiet rip is turned up without clipping. The stored
  gain is applied by the native engine when the track starts; a re-encoded or re-tagged file is
  measured again because the result is tied to its size and timestamp. Analysis runs on a
  background thread with a progress bar and **Cancel**, and saving happens as it goes.
- **Custom collections** (*Custom Collections*). A collection is a name and a list of rules joined
  with AND — field, operator and value. Fields: title, artist, album, album artist, genre, year,
  filename, folder. Operators: contains, is, is not, starts with, ends with, at least, at most
  (the last two compare numbers, so `Year at least 1970` works). The **Collection** button in the
  library header picks one, the trail shows its name, and every section, search and *Play all*
  respects it. Collections are saved to `%LOCALAPPDATA%\WmpDark\collections.json`.
- **Locate missing files** (*Locate Files*). Lists index entries whose path no longer exists. Choose
  the folder the files moved to and the app relinks them, matching by filename and preferring the
  same byte size, so a same-named different recording is not swapped in. **Remove from library**
  drops the stale entries; it never deletes a file.
- **Sleep timer** (*Sleep Timer*, in Settings). Minutes, **Start**, **Cancel**; the countdown shows in
  the status bar, the volume fades over the final ten seconds, then playback stops and the volume
  returns to where it was.

## Reels

**Share reel** in the library sidebar records the wall you are looking at as a portrait video,
so a collection can be posted without a screen recorder. The recording runs in a second copy of
the app with its own off-screen window: the player keeps playing and never loses focus.

| Setting | Value |
| --- | --- |
| Frame | 1440 × 2560, 60 fps, no audio |
| Length | 30, 60 or 90 seconds |
| Wall | Albums, Artists or Songs |
| Codec | H.264 (libx264, CRF 17, preset slow), `+faststart` |

```
WmpDark.exe --reel out.mp4 --reel-seconds 30 --reel-view albums|artists|songs [--reel-fps 60]
```

**Where the file goes.** The dialog proposes the Videos folder. Windows protects Videos,
Documents, Pictures, Music and Desktop with *Controlled Folder Access*, which blocks this app
there unless it has been allowed. The destination is tested before anything is rendered: when
the folder refuses the write, the reel goes to `%LOCALAPPDATA%\WmpDark\Reels` instead, the
status bar names the real path, and the recording still finishes. Allow `WmpDark.exe` under
Windows Security → Ransomware protection if you want the original folder to work.

**Reports.** One report per run — view, frame size, wall height, frames, seconds, bytes — is
appended to `%LOCALAPPDATA%\WmpDark\reel.log`. It is deliberately not written beside the MP4: a
protected folder refuses that write and records the app as blocked.

## Media sharing

The DLNA server is Windows' own `wmpnetwk.exe` behind **`WMPNetworkSvc`**. The panel reports the
service state, starts it through the standard UAC prompt, opens the official sharing configuration
(`wmpnscfg.exe`) and the Network Sharing Center, and counts the firewall rules that reference WMP.

It streams **WMP's library**, not this app's `library.json`. Add the same folders in WMP Legacy
before sharing.

## Visualisations

WMP renders its own effects in the video surface when `uiMode="none"` and audio is playing. The
effect is read from `HKCU\Software\Microsoft\MediaPlayer\Preferences` (`CurrentEffectType`,
`CurrentEffectPreset`) when the control is created. Tools → Settings writes those values and
recreates the control, so the picker takes effect immediately. Effects compiled into this build's
`wmp.dll`: Bars, Ambience, Battery, Plenoptic, Spikes; presets 0–3.

## Rip, Burn, Sync

These remain full-mode WMP operations: ripping needs the disc session and encoder, burning the burn
session, sync the portable-device stack. Each section says so in its own panel, lists the optical or
removable drives actually present and hands the job to Windows Media Player Legacy. There is no fake
progress bar, and `--devicetest` fails when one of those panels is filled but not on screen.

## Keyboard

| Key | Action |
| --- | --- |
| Space | Play / pause |
| ← / → | Seek −5 s / +5 s |
| ↑ / ↓ | Volume |
| M | Mute |
| F11 | Fullscreen (Esc exits) |
| Del | Remove selected playlist item |
| Ctrl+O | Open files |
| Ctrl+Shift+O | Add folder |
| Ctrl+U | Open URL |
| Ctrl+T | Tools |
| Ctrl+E | Equalizer |
| Alt+Left / Esc | Back: album → search → section list |
| Alt+Up / Alt+Down | Move the selected queue row up / down (queue focused) |

## Build and run

Requires the .NET 10 SDK and the **Windows Media Player Legacy** optional feature. NuGet packages
(NAudio 3.3, NAudio.Vorbis 3.0, TagLibSharp 2.3) are referenced by `WmpDark.csproj`.

```
build.cmd
```

or

```
dotnet build src\WmpDark\WmpDark.csproj -c Release -p:Platform=x64
```

The exe lands in `src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe`. Keep it in that folder —
it needs `WmpDark.dll` and `WmpDark.runtimeconfig.json` beside it. x64 matches the 64-bit
`C:\Windows\System32\wmp.dll`.

## Diagnostics

```
WmpDark.exe --selftest report.txt                  # engine host + playback (native engine)
WmpDark.exe --selftest report.txt --play file.mp3  # same, with a track
WmpDark.exe --library report.txt                   # tag reading over the music folder
WmpDark.exe --library-ui report.txt                # full library path, then exit
WmpDark.exe --library-rebuild report.txt           # same, after a full rebuild
WmpDark.exe --metadata report.txt --title "..." --artist "..." [--album "..."]
WmpDark.exe --tagtest report.txt --file copy.mp3 [--cover URL]
WmpDark.exe --toolstest report.txt                 # construct the Tools window
WmpDark.exe --rowmenu report.txt                   # open the album row context menus (exit 1 if a menu cannot resolve its row)
WmpDark.exe --queuemenu report.txt                 # open the playlist row menu and click its items
WmpDark.exe --windowshot shot.png [--searchtext "..."]   # render the whole window to a PNG
WmpDark.exe --layouttest report.txt                # maximized: transport and status rows stay in the work area
WmpDark.exe --audiotest report.txt                 # status bar names the playing file's container, codec, bit depth, rate, channels, bitrate
WmpDark.exe --separatetest report.txt --separate-file "song.mp3"  # install the model, separate, measure the stems
WmpDark.exe --hiratestest report.txt               # hi-res output: exclusive format, DSP bypass, fallback
WmpDark.exe --hosttest report.txt                  # each audio host (WASAPI, DirectSound, MME) actually opens
WmpDark.exe --devicetest report.txt                # Rip / Burn / Sync really put their panel on screen (PNG per section)
WmpDark.exe --volumetest report.txt                # volume/mute reach the samples on both chains
WmpDark.exe --transporttest report.txt             # pause holds, resume continues, stop ends
WmpDark.exe --playbacktrace report.txt             # real album track, gapless queue, media keys, no restart on Play
WmpDark.exe --queuecheck report.txt                # play, Play next, Add to queue, follow the boundary
WmpDark.exe --theme "iTunes Light" --library-ui report.txt   # render a palette, then exit
WmpDark.exe --lang de --library-ui report.txt      # render a translated shell, then exit
WmpDark.exe --langtest report.txt                  # switch every language in the Tools window
WmpDark.exe --tagdump report.txt --roots "C:\a|C:\b"      # every file's tag blocks and album fields
WmpDark.exe --albumreport report.txt --roots "C:\a|C:\b"  # albums per folder: old key vs album-group key
WmpDark.exe --albumaudit report.txt [--roots "C:\a|C:\b"] [--limit N]  # album check, keyless sources
```

`--roots` takes several folders separated by `|` (not `;`, which folder names such as
`"World's Best Praise & Worship; Praise & Worship"` contain).

If a menu or popup ever fails, WmpDark logs the exception to
`%LOCALAPPDATA%\WmpDark\crash.log`, tells you once, and keeps running instead of closing.

Measured on the build machine:

```
engine=12.0.26100.10068 / host=ok / play=state:3 pos:3.2s dur:129.1s native:True

trackCount=3181  visibleRows=3181  artists=256  albums=495  genres=62
scan=finished    elapsedMs=41388        <- full rebuild
scan=finished    elapsedMs=2003         <- warm (cache)

metadata: 18 candidates; ranked #1 = iTunes / 100% / Bohemian Rhapsody / Queen /
          A Night At The Opera / 1975
tagtest:  writeError= (none), after=... / Probe / 2026 / track 7 / disc 1 /
          cover True, folderCover=True, result=ok
tools:    tools=ok, navItems=10, 1060x780
leveling: gain -8.97 dB peak -6.02 dB silent=False      <- 1 kHz sine at half scale
collections: match True reject True
relink:   1 unmatched=0 found=True                    <- moved file, nested folder
sleep:    True 1:00 left / cancel True
gapless:  queued=True advanced=1 samples=19200/19200 peak=0.50 silentRuns=0
stats:       rating 4 plays 1 stars='*****' saved=True file=trackstats.json
rowPaths:    folders 1 openable=True clipboard=True
queuecheck:  clickedPlayNext=True secondIsNext=True preQueued=True thirdIsLast=True
             advanced=True playingSecond=True movedWhilePlaying=True sameTrack=True
recentRows:  2980 newestFirst=True section='Recently added'
mostPlayed:  2980 topPlays=1 section='Most played'
theme:    11 background setters, 0 invalid
lang de:  157 keys, 0 missing, nav 'Tags & Metadaten'
lang ar:  157 keys, 0 missing, nav 'الوسوم والبيانات الوصفية'
```

## Limits

- **Equalizer, preamp, waveform and volume leveling are native-engine only.** WMP-fallback
  playback and video have no EQ or leveling; WMP's ActiveX object exposes neither.
- **Hi-res output trades the DSP for exactness.** With it on, the equaliser and leveling do
  nothing; the volume slider and Mute still work, as software gain at the file's rate (1.0 at
  100%). DSD (`.dsf`/`.dff`) is still unsupported.
- **Leveling measures RMS, not EBU R128 loudness.** It is a ReplayGain-style correction, not a
  broadcast loudness meter, and it writes no tags — results stay in this app's `leveling.json`.
- **Gapless playback covers the known queue order only.** Shuffle, Auto-DJ and repeat-one pick
  their next track at the boundary, so they restart the audio device between tracks. Tracks never
  overlap: this is gapless, not crossfade.
- **Collection rules are AND-only** and there is no OR grouping or saved sort order.
- **Ratings and play counts are keyed by file path** and live in `trackstats.json`, not in the tags.
  Rebuilding the library keeps them; moving a file outside the app loses them.
- **Native formats** are those NAudio/Media Foundation/`NAudio.Vorbis` decode: MP3, WAV, AIFF, FLAC,
  M4A/AAC, WMA, OGG/Opus. Anything else falls back to WMP. FLAC support through Media Foundation
  depends on the Windows build; if it fails, WMP still plays it.
- **Discogs** needs a token; **AcoustID** needs an application key and `fpcalc.exe`.
- **freedb/GNUDB** needs the disc ID and does not read the CD itself.
- **Skins (`.wmz`)** are not supported. Microsoft ended skin support in WMP Legacy on
  10 November 2026 for Windows 11 24H2+; the required class factories are absent.
- **Not implemented:** crossfade, SRS, conversion/encoding, professional CD recording, podcast
  subscriptions, WiFi sync, cloud storage, unlimited streaming, plugin extensions.
- **DLNA** serves WMP's library, not this app's index.
- The video surface is a native child window, so WPF content cannot be drawn over it.
- Album art comes from the picture embedded in the file's tags and from cover files in the folder
  (`Folder.jpg`, `Cover.jpg`, `front.jpg`, or the largest image beside the tracks). When both exist
  the one written last wins, so a cover replaced in a tagger such as foobar2000 appears after
  **Rebuild library** even if the old `Folder.jpg` is still in the folder. WMP's catalog thumbnails
  are not used.
- Media sharing needs administrator approval (UAC) to start the service.

## Feedback

Issues and feedback: https://github.com/robertgarciah910-lgtm/wmpdark/issues

## License

MIT License © 2026 Roberto García Pacheco. See `LICENSE`.

This is an independent program that hosts the Windows Media Player control Microsoft exposes on your own
machine; it contains no Microsoft code or assets and does not modify, patch or redistribute any Microsoft
binary. Third-party components: NAudio (MIT), NAudio.Vorbis (MIT), TagLib# (LGPL-2.1, referenced as a
NuGet assembly, not modified), Chromaprint/fpcalc (LGPL-2.1, separate process, not modified).

