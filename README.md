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


## Medición en la máquina de desarrollo (ejemplo)

`	ext
engine=12.0.26100.10068 / host=ok / play=state:3 pos:3.2s dur:129.1s native:True

trackCount=3181  visibleRows=3181  artists=256  albums=495  genres=62
scan=finished    elapsedMs=41388        <- reconstrucción completa
scan=finished    elapsedMs=2003         <- en caliente (caché)

metadata: 18 candidates; ranked #1 = iTunes / 100% / Bohemian Rhapsody / Queen /
          A Night At The Opera / 1975
tools:    tools=ok, navItems=10, 1060x780
gapless:  queued=True advanced=1 samples=19200/19200 peak=0.50 silentRuns=0
lang de:  157 keys, 0 missing
lang ar:  157 keys, 0 missing
`

## Notas adicionales

- Las portadas salen de la imagen embebida en las etiquetas del archivo y de archivos de portada en la carpeta (Folder.jpg, Cover.jpg, ront.jpg, o la imagen más grande junto a las pistas). Si existen ambas, gana la escrita más recientemente (útil tras cambiar portada en un tagger como foobar2000; aparece después de **Reconstruir biblioteca**). No se usan miniaturas del catálogo de WMP.
- Compartir medios necesita aprobación de administrador (UAC) para iniciar el servicio.
- La superficie de video es una ventana nativa, por lo que WPF no puede dibujar encima.
