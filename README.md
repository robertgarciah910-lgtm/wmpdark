# Media Player — Dark

**WmpDark** es un front-end independiente de terceros que aloja el control ActiveX de Windows Media Player Legacy para la reproducción, y añade un motor de audio WASAPI nativo para el ecualizador, la reproducción sin pausas (gapless) y la nivelación de volumen que ese control no expone. No es un clon ni un complemento de WMP: el control es el propio `wmp.dll` de Microsoft, alojado en la ventana de este programa.

La interfaz es personalizable (skins/temas): la paleta predeterminada **Midnight** puede cambiarse por la apariencia de iTunes, en vivo.

> **Pensado para el coleccionista cristiano y la coleccionista cristiana:** WmpDark se desarrolla con la música y las colecciones cristianas en mente (alabanzas, congregacional, predicaciones, compilaciones, rips de CD), con cuidado en cómo se agrupan los álbumes, las etiquetas y las portadas para que la biblioteca refleje tu colección real.

**Desarrollo:** este proyecto se está desarrollando con **OpenCode**, **Buffy**, y de vez en cuando con la ayuda de **Claude**.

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

## Capturas

Capturas reales de **WmpDark beta.13** (interfaz en español, tema Midnight) usando la biblioteca del autor: 295 álbumes, 3473 pistas, 150 GB. Están en `docs/capturas/beta13/`.

| Vista | Captura |
| --- | --- |
| Biblioteca → Pistas, con la cola de reproducción | ![Biblioteca, vista Pistas](docs/capturas/beta13/01-biblioteca-pistas.png) |
| Biblioteca → Álbumes en mosaicos (portadas reales) | ![Álbumes en mosaicos](docs/capturas/beta13/02-albumes-mosaicos.png) |
| Biblioteca → Álbumes en detalles | ![Álbumes en detalles](docs/capturas/beta13/03-albumes-detalles.png) |
| Álbum abierto: portada, ficha y pistas | ![Álbum abierto](docs/capturas/beta13/04-album-abierto.png) |
| Reproduciendo una pista (Ahora reproduciendo y fila resaltada) | ![Reproduciendo](docs/capturas/beta13/05-reproduciendo.png) |
| Herramientas → Ecualizador de 10 bandas (preajuste Jazz) | ![Ecualizador](docs/capturas/beta13/06-ecualizador.png) |
| Herramientas → Etiquetas, portadas y fuentes de metadatos | ![Etiquetas y metadatos](docs/capturas/beta13/07-etiquetas-metadatos.png) |
| Herramientas → Album check (revisión de álbumes) | ![Album check](docs/capturas/beta13/08-album-check.png) |
| Herramientas → Configuración (paleta e idioma) | ![Configuración](docs/capturas/beta13/09-configuracion.png) |
| Efecto FM KPAS activado (botón FM de la barra superior) | ![FM KPAS](docs/capturas/beta13/10-fm-kpas.png) |

Las capturas anteriores (UI 2.0, noviembre de 2026) se conservan en `docs/capturas/`.

**Pantalla completa (corregida en beta.14):** la biblioteca ocupa todo el monitor, sin franjas negras ni una columna vacía a la derecha, y la salida queda siempre visible arriba a la derecha (`Esc`, `F11` o el botón **Salir de pantalla completa**), incluso con un álbum abierto.

| Vista | Captura |
| --- | --- |
| Pantalla completa con un álbum abierto (beta.14) | ![Pantalla completa](docs/capturas/beta14/01-pantalla-completa.png) |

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
2. Lee título / artista / álbum / género / año / duración con el **propio lector de etiquetas de WMP** (`newMedia().getItemInfo(...)`), para que los valores coincidan con lo que WMP muestra, y completa cualquier campo que WMP deje vacío con **TagLib#**. Esto importa en WAV: WMP reporta título y duración pero no lee artista ni álbum de su bloque ID3, así que sin la segunda lectura un rip bien etiquetado se indexaría con una suposición por nombre de carpeta en vez de sus propias etiquetas.
3. Guarda caché en `%LOCALAPPDATA%\WmpDark\library.json` con tamaño y marca de tiempo. Los inicios siguientes solo releen archivos nuevos o cambiados.

Los escaneos se hacen por presupuesto de tiempo (60 ms por tick de UI) para que la ventana siga respondiendo. Medido en una biblioteca de 3181 archivos: **41 s relectura completa, 2 s en caliente**.

La tabla de álbum termina con tres columnas técnicas — **Frecuencia de muestreo**, **Bits** y **Canales** — leídas una vez por archivo al escanear, por el mismo lector que usa la barra de estado. Se colapsan cuando ningún archivo de la vista trae ese dato (un MP3 no trae bit depth, así que **Bits** desaparece ahí). Al agregar estos campos al catálogo, el primer inicio tras el cambio relee los archivos una vez.

El audio ripeado por WMP a veces no trae etiqueta de álbum o artista; el diseño de carpetas (`Artista\Álbum\01 Título.wav`) llena los huecos, y una etiqueta siempre gana. El parser de carpetas espera el orden `Artista - Álbum`, así que una carpeta llamada `Álbum - Artista (Año)` con archivos sin etiquetar se lee al revés: etiqueta esos archivos (o nombra la carpeta `Artista - Álbum`) en vez de depender de la suposición. **Reconstruir biblioteca** descarta el índice y portadas y relee todo.

### Cómo se agrupan los álbumes

Un álbum es **una carpeta de rip**, nunca el artista de la pista. Agrupar por intérprete era lo que hacía que una compilación mostrara una tarjeta por artista; agrupar por la etiqueta de artista del álbum hacía que un solo rip mostrara dos tarjetas, porque esa etiqueta no es confiable entre archivos de una misma carpeta (algunas pistas la traen, otras no, algunas la traen con número de pista pegado — `05. Paulino Bernal` — o en codificación rota):

- **Título**: recortado, espacios colapsados, acentos y mayúsculas normalizados, apóstrofes rectas/curvas unificadas y guiones unificados. `Música Cristiana 3` y `musica cristiana 3` son el mismo álbum. El título mostrado es el que trae la mayoría de los archivos de la carpeta.
- **Grupo**: la carpeta del archivo — o la carpeta padre cuando la carpeta es `Disc 1` / `CD 2` / `Disco 3`. Los archivos sueltos en un contenedor como `CD Rips` no tienen carpeta de lanzamiento, así que caen al artista del álbum (`WM/AlbumArtist`, Vorbis `ALBUMARTIST`, MP4 `aART`). El artista de la pista nunca forma parte de la clave, así que **Pistas** y **Artistas** no cambian.
- **Intérprete bajo el álbum**: el artista del álbum que nombra la mayoría de los archivos (se quita un número de pista inicial); si no, `Various artists` cuando la bandera de compilación está activa (ID3v2 `TCMP`, Vorbis `COMPILATION`, MP4 `cpil`, ASF `WM/IsCompilation`) o las pistas nombran más de un intérprete; si no, ese único intérprete.
- **Dos carpetas son dos álbumes**, aunque tengan el mismo título y artista de álbum: un `Con Manos Vacías` junto a `Con Manos Vacías (1)` son dos rips, y la revisión de álbum los enlaza como versiones cuando comparten la mayoría de sus canciones.
- **Multi-disco**: el número de disco no forma parte de la clave, y una pista dentro de una carpeta `Disc N` toma el nombre de la carpeta de lanzamiento como título de álbum, así que un set cuyos discos están etiquetados distinto igual queda en un solo álbum. Títulos que difieren solo por un sufijo `, Disc N` dentro de una misma carpeta también se reportan por `--albumreport`, para poder limpiar etiquetas aunque las tarjetas ya estén unidas.
- **Orden de pistas**: la tabla del álbum, su grupo y la cola usan el mismo orden. Respeta el disco por etiqueta o por carpeta `Disc N` cuando falta la etiqueta, los lados de casete `A1`/`B1` aunque los tags reinicien o falten, la secuencia numérica de los nombres cuando los tags chocan y, en una carpeta compartida por varios artistas que numeran desde `01`, agrupa la secuencia de cada artista.

**Agregar carpeta** indexa una raíz más. **Administrar carpetas** lista cada raíz con su conteo de pistas y un botón **Quitar**; quitar una raíz elimina sus pistas de la biblioteca (los archivos quedan en disco, y un archivo cubierto por otra raíz sigue indexado). La biblioteca inicia vacía en una instalación nueva, así que lo primero es agregar las carpetas que realmente quieres — nada bajo `Music` se toma por sí solo.

La ruta del encabezado (`Library › Albums › Search “rock” › <álbum>`) es clickeable: **Library** vuelve a Canciones, el nombre de sección lista el nivel superior de esa sección, y la flecha / `Alt+Left` / `Esc` retroceden un nivel (álbum, luego búsqueda, luego toda la biblioteca). Una búsqueda cuenta como nivel, así que Atrás la limpia; la `✕` en el cuadro de búsqueda hace lo mismo. Hacer clic en la entrada ya resaltada del panel lateral también reinicia su drill-down o búsqueda.

## Etiquetas, portadas y fuentes de metadatos

**Herramientas → Etiquetas y metadatos** (o `Ctrl+T`) lee y escribe etiquetas con **TagLib#** (ID3, Vorbis comments, MP4 atoms y chunks WAV). Campos: título, artista, artista del álbum, álbum, género, año, pista, disco. La portada se incrusta y, si está habilitado, también se escribe como `Folder.jpg` junto a la pista.

| Fuente | Clave necesaria | Notas |
| --- | --- | --- |
| **MusicBrainz** | No | Búsqueda de grabación + Cover Art Archive. Limitado a 1 solicitud/segundo. |
| **Discogs** | Sí — token personal gratuito | Búsqueda de releases; se inspeccionan los mejores releases para coincidir pista/número/duración. Agrega el token en Herramientas → Configuración. |
| **iTunes Search** | No | Catálogo comercial fuerte, arte 600x600. |
| **Deezer** | No | API pública, portadas de alta resolución. |
| **AcoustID** | Sí — clave de aplicación + `fpcalc.exe` | Huella de audio. Pon `fpcalc.exe` junto a la app o en `PATH`; configura la clave en Ajustes. |
| **GNUDB / freedb** | No | Búsqueda por ID de disco (panel propio). freedb cerró en 2020; GNUDB usa el mismo protocolo. Se busca por ID freedb de 8 caracteres, no por artista/título. |
## Reproducción y cola

- **Siguiente / Agregar a la cola.** Menú contextual en Canciones, panel de Álbum o lista de reproducción.
- **Auto-DJ.** Al terminar la cola, encola una pista relacionada de la biblioteca.
- **Gapless (sin pausas).** El motor nativo precarga la siguiente pista conocida.
- **Teclas multimedia.** Reproducir/Pausar, Siguiente, Anterior del teclado.
- **Portadas.** Portada embebida en etiquetas o archivos de portada en la carpeta.

## Efecto FM (FM KPAS, opcional)

WmpDark incluye un efecto **FM** (port en C# del “FM Radio Simulator” de EffeTune), desactivado por defecto. Es un efecto de escucha pensado para evocar la **nostalgia de la radio FM** de los **70s hasta principios de los 2000s**: ese color y textura de “sonó en la radio” (con su carácter de transmisión), sin pretender ser una simulación técnica exacta de una emisora.

- Se activa/desactiva con el botón **FM** de la barra superior (junto a Herramientas); el ajuste se guarda y el botón se marca en color de acento.
- Parámetros fijos: pre-énfasis 75 µs, nivel 30 dBµV, estéreo, mezcla 100%.
- Solo aplica cuando la salida/cadena de audio lo soporta (tasas/canales compatibles); si no, no altera la reproducción.
- Es opcional y estético: no es procesamiento de masterización ni reemplaza la señal original.

## Efecto AM Radio (opcional)

WmpDark incluye un efecto **AM Radio** original (DSP propio en C#), desactivado por defecto y pensado para evocar la escucha de una radio AM de mesa, portátil o auto. No usa código, presets, muestras, IRs ni interfaz de terceros: el ruido, zumbido, desvanecimientos y la deriva de sintonía son procedurales y deterministas.

- Se activa/desactiva con el botón **AM** de la barra superior; el ajuste se guarda y el botón se marca en color de acento. Clic derecho abre sus ajustes.
- Ajustes: sintonía (`0` centrado, `1` fuera de estación), mezcla, sala/distancia y perfil **Table**, **Portable** o **Car**.
- Es mutuamente excluyente con el efecto FM KPAS: activar uno apaga el otro.
- Solo aplica en el motor nativo cuando la salida soporta la tasa de muestreo; si no, no altera la reproducción.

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

Para el instalador, `tools\build-installer.ps1` publica la app **self-contained** (`dotnet publish -c Release -r win-x64 --self-contained true`): el setup incluye el runtime .NET 10 x64 junto a `WmpDark.exe`, así que en la PC del usuario no hace falta instalar .NET por separado. El script se niega a compilar un payload que todavía dependa del runtime compartido.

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
WmpDark.exe --fullscreentest report.txt            # pantalla completa: filas/columna a 0, salida visible, Esc sale primero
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
WmpDark.exe --amtest report.txt                    # botón AM, exclusión con FM, DSP procedural y troceado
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




