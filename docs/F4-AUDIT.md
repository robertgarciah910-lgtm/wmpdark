# F4 — Auditoría antes de escribir

Fecha: 2026-12-08. Alcance: resolver online por pista, facet y ventana de revisión.
Regla aplicada: lo HECHO se deja tal cual; solo se extiende lo PARCIAL y se agrega lo FALTA.
Nada de F5 (no se toca `facet.csv` ni se amplía el facet).

## 1. `Metadata/TrackResolver.cs`

| Requisito | Estado | Evidencia (archivo:línea) |
|---|---|---|
| `SearchAsync` consulta por álbum, por pista y por texto libre | HECHO | `TrackResolver.cs:98` firma; tres formas de consulta `:122-140`; omite formas sin texto `:152-155`; merge por `proveedor\|álbum\|artista\|releaseId` `:157-163` |
| Ranking (evidencia de pista + cobertura de álbum + artista) | HECHO | `:195` `rank = (2 si pista) + 1.5*albumMatch + 0.5*artistMatch`; orden descendente `:199`; `Best` = pista confirmada o álbum ≥ 0.75 `:67-68`; umbral `ProposalMatch = 0.75` `:86` |
| `RequiresConfirmation` | PARCIAL | Declarada y siempre `true`, sin setter (no hay bypass por código): `:64`. Ningún consumidor la lee y ninguna prueba la afirma. **FALTA**: aserción de que vale `true` en las 16 filas, de que la propiedad no se puede escribir, y de que la corrida hace 0 escrituras |
| `RecordingOnly` | HECHO (declarada) | `:71` `Best != null && !HasAlbumMatch && TrackConfirmed`; coherente con `HasAlbumMatch` `:69`. Nota: la ventana no la usa, recuenta con la misma regla en `MetadataReviewWindow.cs:395-403` |
| `SearchUrl` (YouTube, sin scrape) | HECHO | `:287-294`; usado por el botón `Verify on YouTube` en `MetadataReviewWindow.cs:159-160` |
| Errores de proveedor anotados (MusicBrainz 503) | FALTA | `SearchShapeAsync` descarta el error en silencio `:230-236`; `MetadataHttp` no registra el status no-2xx (`MetadataModels.cs:217-231`). Un 503 no aborta (bien) pero no deja nota |
| Proveedores: los 4 online, sin catálogo local | HECHO | `:88-91` MusicBrainz, Discogs, iTunes, Deezer; ninguno local |

## 2. `Metadata/FacetRules.cs`

| Requisito | Estado | Evidencia |
|---|---|---|
| Reglas desde `facet.csv`, primer match gana | HECHO | `Resolve` `:58-81`; recorrido en orden `:68-75`; carga con caché por fecha del archivo `:173-233` |
| `"sin determinar"` como respuesta real | HECHO | constante `:18`; etiqueta vacía o genérica `:60-63`; etiqueta desconocida `:79`; marcadores genéricos `:20-24`, `:112-133` |
| Sello editor preferido sobre "Not On Label" | HECHO | `EditorLabel` `:86-108` |
| Mostrado en la UI (sin ampliar alcance) | HECHO | lista `MetadataReviewWindow.cs:403-408`, detalle `:513-520`, `CandidateLine` `:536-543` |

## 3. `MetadataReviewWindow.cs`

| Requisito | Estado | Evidencia |
|---|---|---|
| "Search online" | HECHO | botón `:147-149`; handler `Search_Click` `:362-441`; gate de modo `:364-368`; estado `:435-441` |
| "Open source" | HECHO (función) / PARCIAL (visual) | `:151-153`; se habilita al seleccionar un candidato con URL `:449-450`; `OpenUrl` `:553-568` |
| "Verify on YouTube" | HECHO (función) / PARCIAL (visual) | `:155-160`, solo en modo `verify` (`MetadataMode.AllowsVerificationLink`, `MetadataMode.cs:74-77`) |
| Botones secundarios deshabilitados legibles en tema oscuro | FALTA | `MakeButton` `:625-638` fija `Foreground/Background/BorderBrush` como valores locales y usa la plantilla por defecto: en `IsEnabled=false` el chrome del tema pinta un rectángulo claro y el texto casi blanco desaparece. No hay `Trigger` de `IsEnabled` |

## 4. Medición F4

| Requisito | Estado | Evidencia |
|---|---|---|
| Replay de los mismos 16 casos (12 edición / 4 solo grabación / 0 nada) | PARCIAL | Existe en `--a6check`: `IntegrationCheck.cs:145-265`, asserts `:268-277`. No hay switch propio, no afirma `nada = 0`, no prueba 4 proveedores, ni el catálogo local aparte, ni 503 anotado, ni 0 escrituras del resolutor |
| `library.json` intacto | PARCIAL | `IntegrationCheck.cs:279-284` compara huellas; no mide `ProfileWrites.Prevented` (prueba de que no se intentó escribir) |
| Negativo con host muerto | FALTA | No existe override de host en `MetadataHttp`; `BlockTransport` simula 503 local, no un host muerto |

## 5. Qué se va a tocar (y qué no)

Se extiende:
1. `MetadataHttp`: `FailHost` (503 local determinista), `HostOverride` (host muerto) y registro de fallos por proveedor — solo diagnóstico.
2. `TrackResolver`: anotar los fallos registrados en `ResolverResult.Notes`; exponer los 4 nombres y limpiar la caché para la prueba. Sin tocar ranking, umbral ni consultas.
3. `MetadataReviewWindow.MakeButton`: `Style` + plantilla propia + `Trigger IsEnabled=false` con `Surface`, `BorderBrush2` y `TextBrush` atenuado (`TextDimBrush`).
4. Nuevo `Metadata/ResolveCheck.cs` + `--resolvertest [--rows N] [--net-host host:puerto]` + `tools/verify-resolve.ps1`.

No se toca: motor A/B (`AudioFingerprint`, umbral 0.35, ventana ±90 s), `AbGolden`, `facet.csv`, `library.json`, el `.gguf`, `eval/`.

Verificación de aceptación del defecto visual: `--abui` bajo modo `search` (los dos botones secundarios deshabilitados de forma determinista) afirma texto, estado y contraste WCAG ≥ 4.5 del primer plano atenuado sobre `Surface`, y rinde el PNG.

## 6. Resultado tras la extensión (2026-12-08)

Las líneas de la §1–§3 son las del estado auditado; las extensiones corrieron varias líneas hacia abajo. Lo agregado:

| Extensión | Dónde | Prueba |
|---|---|---|
| `FailHost` (503 local), `HostOverride` (host muerto), `Failures` (fallos por proveedor) | `MetadataModels.cs:153`, `:159`, `:164`, `:230`, `:244-267`, `:274-303` | `--resolvertest`: 503 de MusicBrainz anotado; negativo con `--net-host 127.0.0.1:9` |
| Fallos anotados en `ResolverResult.Notes`; 4 nombres online; limpiar caché | `TrackResolver.cs:94`, `:97`, `:263-273` | notas con `musicbrainz.org: HTTP 503` y la búsqueda sigue (22 candidatos, mejor = iTunes) |
| Botones: `Style` + plantilla + `Trigger IsEnabled=false` (`Surface` / `BorderBrush2` / `TextDimBrush`) | `MetadataReviewWindow.cs:636-683` | `--abui`: texto intacto, `enabled=False`, contraste 5.9:1, PNG |
| Check headless `--resolvertest [--rows N] [--net-host host:puerto]` | `Metadata/ResolveCheck.cs:34`; interruptores en `App.xaml.cs`; despacho en `MainWindow.xaml.cs` | 14 checks, exit 0; negativo exit 1 |
| `tools/verify-resolve.ps1` (PASS/FAIL, artefacto, negativo, protegidos) | `tools/verify-resolve.ps1` | `VERDICT: PASS 25/25` |

Medición de la corrida: 12/16 edición, 4/16 solo grabación, 0/16 nada; 4 hosts consultados (227 intentos, 225 enviados); `library.json` y `settings.json` idénticos, 0 escrituras intentadas; catálogo local aparte: 4 edición / 8 solo grabación / 4 nada sobre 16 filas, sin mezclarse con el conjunto online.
