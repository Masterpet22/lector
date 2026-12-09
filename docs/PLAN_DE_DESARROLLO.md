# Plan de desarrollo · Evolución integral de Nebula Reader (Optimización, UI/UX y Nuevas Funciones)

**Estado general:** Fases 1 a 8 completadas; Fase 9 pendiente (base consolidada en `2.2.1` / `versionCode 11`, en revisión en Google Play `Prueba cerrada - Alpha`, con **305/305** pruebas `.NET`, **13/13** pruebas del Worker de Play Integrity, Android 15 borde a borde sin APIs obsoletas y costo operativo **\$0**).

**Base ya completada (cerrada en `2.2.0` / `2.2.1`):**
- **Google Play Integrity (`7/7` servicios activos) + Protección de Play Store (`7/7`) + Protección automática (`1/1`):** backend gratuito en Cloudflare Workers + KV, verificación `ES256` con gracia offline de 7 días y lectura local preservada en modo avión.
- **Conformidad Android 15+ (SDK destino 36, API 24+):** borde a borde transparente (`AndroidEdgeToEdge.Apply`), `0` escrituras `SHORT_EDGES`, `Admite 16 KB`, 4 ABI (`arm64-v8a`, `armeabi-v7a`, `x86`, `x86_64`), R8 Modo completo (`28.36 %` ofuscación, 1 DEX) y 4/4 símbolos nativos.
- **Lector y biblioteca consolidados:** CBZ/CBR/PDF/EPUB, PDF adaptable + OCR local con orden de lectura visual, selección/resaltados/comentarios/dibujo PDF continuo hilo-seguro, catálogo de 10 fuentes mostradas en su propia tipografía, menús Nebula unificados y 3 vistas claras de biblioteca (`Cuadrícula`, `Cuadrícula compacta`, `Lista`).

---

## Principios y restricciones transversales

- **Costo \$0 y lectura 100 % offline:** ninguna optimización ni nueva función puede depender de servicios pagos ni bloquear la lectura local sin conexión.
- **Cero regresiones entre plataformas:** cada fase debe compilar con `0` advertencias y `0` errores en Windows (`net10.0-windows10.0.19041.0`, `Debug` y `Release`) y Android (`net10.0-android` `Release` R8).
- **Convivencia estricta de canales:** toda validación en dispositivo físico se realiza exclusivamente sobre `app.nebulareader.pruebas` (`--artifacts-path releases/pruebas`) siguiendo `docs/REGLAS_DE_COMPILACION.md`, sin desinstalar ni sobrescribir `app.nebulareader.mobile`.
- **Coherencia visual Dark Neon:** todas las mejoras de interfaz deben respetar los tokens de `Colors.xaml`, `Styles.xaml` y `docs/REGLAS_DE_DISEÑO.md` (sin colores duros aislados ni controles nativos discordantes).
- **Verificación por fase:** ninguna fase se marca completada sin pruebas unitarias nuevas/actualizadas, validación manual/visual en Windows y Android cuando aplique, y registro explícito de resultados en este documento.

---

## Mapa de fases y prioridades

| Fase | Enfoque principal | Impacto esperado | Estado |
| --- | --- | --- | --- |
| **Fase 1** | Correcciones críticas inmediatas y limpieza de recursos/APK | Corrige fuentes en PDF adaptable, elimina `WebView` en Ajustes y reduce APK en ~1.12 MB | **Completada** |
| **Fase 2** | Optimización de arranque, I/O, SQLite y biblioteca | Arranque instantáneo, apertura 2× más rápida, importación en 1 pasada y SQLite WAL | **Completada** |
| **Fase 3** | Motor de renderizado, caché de RAM, WebView y archivos RAR sólidos | Menor uso de RAM, cero contención Skia, cambio de estilo sin lag y mejor soporte CBR sólido | **Completada** |
| **Fase 4** | Refactorización arquitectónica y eliminación de duplicación | Menos código duplicado en `LibraryPage`, diálogos unificados y tokens de color centralizados | **Completada** |
| **Fase 5** | Pulido integral de interfaz (UI/UX), ergonomía y accesibilidad | Navegación coherente, búsqueda persistente, tarjetas más limpias y objetivos táctiles ≥ 44 dp | **Completada** |
| **Fase 6** | Paridad de lectura de texto (EPUB y PDF adaptable) | Modo inmersivo, atajos Windows, tema Sepia, interlineado/márgenes y marcadores mejorados | **Completada** |
| **Fase 7** | Nuevas funciones de lectura visual (Cómics, Manga y PDF) | Doble página inteligente, TOC nativo PDF, `.cb7`/`.cbt`, *Smart Crop*, auto-scroll y atenuador OLED | **Completada** |
| **Fase 8** | Organización avanzada, exportación Markdown, TTS offline y estadísticas | Ordenación/Favoritos/Estanterías, exportar notas `.md`, lectura en voz alta y métricas locales | **Completada** |
| **Fase 9** | Verificación integral, auditoría R8/AAB y publicación oficial | Validación completa en Windows/Android, auditoría AAB 4-ABI y preparación de lanzamiento | Pendiente |

---

## Fase 1 · Correcciones críticas inmediatas y limpieza de recursos/tamaño

**Estado:** completada.

### Objetivos y tareas
1. **Corregir bloqueo CSP de fuentes incrustadas en PDF adaptable** (`NebulaReader/Services/PdfAdaptiveHtmlBuilder.cs`):
   - Añadir `font-src data:;` a la directiva `Content-Security-Policy` (alineándola con `EpubBookSource.cs`) para que `Literata`, `Merriweather`, `Inter`, `Atkinson Hyperlegible`, `OpenDyslexic` y `JetBrains Mono` se rendericen realmente en el modo PDF adaptable.
   - Añadir prueba unitaria verificando que el HTML generado por `PdfAdaptiveHtmlBuilder` permita `font-src data:;` e incluya `@font-face` válido cuando la fuente es personalizada.
2. **Eliminar el `WebView` innecesario de Configuración** (`NebulaReader/Views/SettingsPage.xaml`, `NebulaReader/Views/SettingsPage.xaml.cs`, `NebulaReader/ViewModels/SettingsViewModel.cs`):
   - Reemplazar `TextPreviewWeb` por un `Label` nativo dentro de una tarjeta temática (`Light`/`Dark`/`Sepia`), enlazado a `SelectedTextFontUiFamily` y `TextPreviewSize` y usando `TextFontPicker.ApplySystemTypeface` para `Serif`, `Sans-serif` y `Monospace`.
   - Eliminar el arranque de Chromium/WebView2 al abrir Ajustes y la recarga de HTML base64 en cada tick del slider de tamaño de letra.
3. **Retirar activos duplicados o muertos del paquete y optimizar peso de fuentes** (`NebulaReader/NebulaReader.csproj`, `NebulaReader/Resources/`):
   - Eliminar `Resources/Images/nebula_brand.png` (416.5 KB, copia idéntica de `appicon.png` sin referencias en el proyecto).
   - Eliminar `Resources/Images/dotnet_bot.png` (92.5 KB) y su línea `<MauiImage Update="Resources\Images\dotnet_bot.png" ... />` en `NebulaReader.csproj`.
   - Evaluar y aplicar subsetting de glifos (latín básico + español/europeo + puntuación tipográfica) en las fuentes TTF más pesadas (en particular `Inter-Regular.ttf`, actualmente 876 KB) conservando las licencias OFL y actualizando `docs/FUENTES_LICENCIAS.md`.
4. **Corregir pérdida de cabecera en streams no buscables** (`NebulaReader/Services/BookSourceFactory.cs`):
   - Cuando `ReadHeaderBytesAsync` lee los primeros 1024 bytes de un stream con `CanSeek == false` (p. ej. proveedores SAF de Android), anteponer esos bytes leídos al volcar el stream a `stream_cache` para evitar archivos corruptos.
5. **Eliminar asignaciones `SKPaint` por frame en resaltado OCR** (`NebulaReader/Views/ReaderPage.xaml.cs`):
   - Promover los dos `SKPaint` de `DrawOcrHighlight` a campos estáticos reutilizables como `NightInvertPaint` y `PlaceholderFillPaint`.

### Criterio de aceptación
- PDF adaptable muestra las 10 fuentes reales (verificado en pruebas unitarias, Windows y Android).
- `SettingsPage` abre sin instanciar `WebView` y el slider de tamaño responde a 60 fps sin parpadeo.
- `nebula_brand.png` y `dotnet_bot.png` no aparecen en el paquete generado y `BookSourceFactory` cuenta con prueba unitaria para streams no buscables.

**Registro de validación (Fase 1):**
- **CSP de PDF adaptable (`NebulaReader/Services/PdfAdaptiveHtmlBuilder.cs`):** añadido `font-src data:;` a la directiva `Content-Security-Policy`; verificado en `TextFontCatalogTests.BundledFontsExistWithValidHeadersAndEmbedFontFaceCss`.
- **Vista previa nativa en Ajustes (`SettingsPage.xaml`, `SettingsPage.xaml.cs`):** eliminado `TextPreviewWeb` (`WebView`) y reemplazado por `TextPreviewLabel` nativo enlazado a `SelectedTextFontUiFamily`, `TextPreviewSize` y `TextFontCatalog.SampleText`, con `TextFontPicker.ApplySystemTypeface(TextPreviewLabel)` para fuentes de sistema en Android.
- **Activos eliminados y subconjuntos de fuentes (`NebulaReader.csproj`, `Resources/Images/`, `Resources/Fonts/`, `docs/FUENTES_LICENCIAS.md`):** retirados `nebula_brand.png` (`416,527` bytes) y `dotnet_bot.png` (`92,532` bytes + entrada en `.csproj`); optimizadas con `fontTools.subset` (`--layout-features=*`, `--name-IDs=*`, cobertura completa latín/español/europeo/puntuación/código) `Inter-Regular.ttf` (`876,576 → 557,016` B), `Literata-Regular.ttf` (`319,964 → 179,732` B), `Merriweather-Regular.ttf` (`282,844 → 162,780` B) y `JetBrainsMono-Regular.ttf` (`270,224 → 176,840` B), ahorrando `673,240` bytes en fuentes y **`1,176,038` bytes (`-1.12 MB`)** netos en la APK final.
- **Streams no buscables (`SeekableStreamBuffer.cs`, `BookSourceFactory.cs`):** anteposición garantizada de los bytes de cabecera leídos antes de copiar el resto al caché `DeleteOnClose` en `EnsureSeekableAsync` (incluyendo extracción de metadatos PDF sobre streams no buscables); validado en `SeekableStreamBufferTests.cs`.
- **Caché estático de `SKPaint` OCR (`ReaderPage.xaml.cs`):** promovidos `OcrHighlightFillPaint` y `OcrHighlightBorderPaint` a campos `static readonly`.
- **Pruebas y compilaciones (`0` advertencias, `0` errores):** `dotnet test` **268/268** superadas; Windows `Debug` y `Release` correctos; Android `Release` R8 (`app.nebulareader.pruebas` `v1093`, `--artifacts-path releases/pruebas`) generada en `32,125,978` bytes (vs. `33,302,016` en `v1092`), `DEAD_ASSETS_IN_APK=0` y `8/8` fuentes verificadas.

---

## Fase 2 · Optimización de arranque, I/O, SQLite y biblioteca

**Estado:** completada.

### Objetivos y tareas
1. **Arranque no bloqueante de la biblioteca** (`NebulaReader/Views/LibraryPage.xaml.cs`, `NebulaReader/Services/LibrarySyncService.cs`):
   - Ocultar `StartupLoadingOverlay` inmediatamente al completar `LoadLibraryCommand` (lectura rápida desde SQLite).
   - Ejecutar `SynchronizeLibraryAsync()` en segundo plano con un indicador discreto no bloqueante y refrescar la lista solo si realmente hubo cambios (`Added > 0 || Removed > 0 || Updated > 0`), eliminando la doble recarga incondicional.
   - Reemplazar la comprobación pesada `CheckAccessAsync` basada en `_bookSourceFactory.CreateAsync(...)` por una sonda ligera de existencia/permiso (`File.Exists` en ruta local; `ContentResolver.Query(OpenableColumns.Size)` / `OpenFileDescriptor` en `content://` de Android) sin parsear el archivo completo.
2. **Actualización incremental al volver a la biblioteca** (`NebulaReader/Views/LibraryPage.xaml.cs`, `NebulaReader/ViewModels/LibraryViewModel.cs`, `NebulaReader/Services/LibraryService.cs`):
   - Sustituir la recarga completa de SQLite + `File.Exists`/`FileInfo` en cada `OnAppearing()` por actualización puntual del `BookItem` modificado (progreso, página actual, portada o metadatos) mediante evento/notificación ligera.
3. **Apertura de libro en una sola pasada e importación unificada** (`NebulaReader/ViewModels/LibraryViewModel.cs`, `NebulaReader/Services/LibraryService.cs`, `NebulaReader/Services/CoverThumbnailService.cs`):
   - Evitar abrir y descartar `IBookSource` justo antes de navegar al lector: usar sonda ligera de acceso o transferir la instancia abierta.
   - Consolidar validación de páginas, extracción de portada, extracción de metadatos y huella digital ligera en **una sola apertura** del archivo al importar (pasando de hasta 5 aperturas por libro a 1), evitando renderizar PDFs completos a PNG o generar HTML EPUB con base64 solo para calcular SHA-256.
4. **SQLite WAL, transacciones atómicas y exportación sin N+1** (`NebulaReader/Services/LibraryDatabase.cs`, `NebulaReader/Services/LibraryBackupService.cs`):
   - Configurar `PRAGMA journal_mode=WAL;` y `PRAGMA synchronous=NORMAL;` al inicializar la conexión SQLite para evitar bloqueos entre workers de portadas/metadatos y el hilo UI.
   - Envolver `DeleteBookAsync` (7 sentencias `DELETE`) en una sola transacción `RunInTransactionAsync`.
   - Refactorizar `LibraryBackupService.ExportAsync` para leer en 6 consultas masivas agrupadas por `BookId` en lugar de `6 × N` consultas secuenciales.
5. **Fluidez de UI en bibliotecas grandes** (`NebulaReader/ViewModels/LibraryViewModel.cs`, `NebulaReader/Views/LibraryPage.xaml`, `NebulaReader/Views/ReaderNotesPanel.cs`):
   - Añadir debounce (150–250 ms) en `OnSearchTextChanged` antes de reconstruir `DisplayItems`.
   - Agrupar/coalescer eventos `OnBookUpdated` durante la generación masiva de portadas (actualizar la tarjeta puntual o reconstruir como máximo cada ~250 ms).
   - Evaluar y migrar `LibraryCollection` a `ItemSizingStrategy="MeasureFirstItem"` (validando los 3 modos de vista para evitar saltos de scroll).
   - Migrar las listas de notas/resaltados/marcadores/dibujos en `ReaderNotesPanel.cs` de `VerticalStackLayout` a `CollectionView` virtualizado.

### Criterio de aceptación
- La biblioteca muestra los libros al instante sin esperar la sincronización de carpetas.
- Al volver desde cualquier lector o pantalla, no se recarga toda la tabla SQLite ni se re-escanean archivos inalterados.
- `LibraryBackupService.ExportAsync` y `DeleteBookAsync` mantienen 100 % compatibilidad de formato con todas las pruebas existentes y nuevas pruebas de transacción/rendimiento.

**Registro de validación (Fase 2):**
- **Arranque no bloqueante y sonda ligera de acceso (`LibraryPage.xaml.cs`, `LibraryViewModel.cs`, `LibraryService.cs`):** `StartupLoadingOverlay` se oculta inmediatamente tras `LoadLibraryCommand`; `SynchronizeLibraryAsync` corre en segundo plano (`RunBackgroundStartupSyncAsync`) y solo llama a `RefreshBooksAsync()` cuando `Added > 0 || Removed > 0`. `CheckAccessAsync` utiliza sonda directa de existencia/permiso (`OpenFileDescriptor` en `content://` de Android y `FileStream` ligero en rutas locales) sin parsear el archivo completo.
- **Retorno incremental a biblioteca (`LibraryPage.xaml.cs`, `LibraryViewModel.cs`, `ILibraryService.cs`, `LibraryService.cs`):** añadido `CatalogRevision` y `RefreshAfterReturnAsync()`: al regresar de un lector recarga únicamente el libro abierto (`GetBookByIdAsync`), al regresar de Ajustes/Gestión sin cambios globales evita consultar SQLite, y solo recarga todo el catálogo cuando `CatalogRevision` cambia.
- **Importación y portadas en una sola pasada (`LibraryService.cs`, `CoverThumbnailService.cs`, `ICoverThumbnailService.cs`):** `RetryImportFailuresAsync` y `QueueBackgroundCoverGeneration` reutilizan la instancia abierta de `IBookSource` mediante `GenerateCoverFromSourceAsync` y `FingerprintAsync` (con huella ligera sobre texto en EPUB y compatibilidad retroactiva en `RelocateBookAsync`).
- **SQLite WAL, borrado atómico y respaldo sin N+1 (`LibraryDatabase.cs`, `ILibraryDatabase.cs`, `LibraryBackupService.cs`):** activados `EnableWriteAheadLoggingAsync()`, `PRAGMA busy_timeout=5000` (vía `ExecuteScalarAsync<int>`) y `PRAGMA synchronous=NORMAL` con cierre seguro ante errores; `DeleteBookAsync` ejecuta los 7 borrados en una sola `RunInTransactionAsync`; `LibraryBackupService.ExportAsync` reemplazó las `6 × N` consultas por 6 consultas masivas (`GetAll*Async`) agrupadas por `BookId`.
- **Fluidez de UI y virtualización (`LibraryViewModel.cs`, `LibraryPage.xaml.cs`, `ReaderNotesPanel.cs`):** debounce de 180 ms en `OnSearchTextChanged` (inmediato al vaciar), coalescencia de 220 ms en `OnBookUpdated`, `ItemSizingStrategy.MeasureFirstItem` en vistas de altura uniforme (`Cuadrícula compacta` y `Lista`) manteniendo `MeasureAllItems` en `Cuadrícula` para evitar recortes en tarjetas con etiquetas, y `ReaderNotesPanel` migrado a `CollectionView` virtualizado con `NotesTemplateSelector` seguro para reciclado.
- **Pruebas y compilaciones (`0` advertencias, `0` errores):** `dotnet test` **271/271** superadas (incluyendo `PhaseTwoOptimizationTests.cs` verificando WAL, borrado atómico, 0 consultas N+1 en respaldo y 0 reaperturas en `GenerateCoverFromSourceAsync`); Windows `Debug` y `Release` correctos; Android `Release` R8 (`app.nebulareader.pruebas` `v1094`, `--artifacts-path releases/pruebas`) generada correctamente (`32,134,170` bytes).

---

## Fase 3 · Motor de renderizado, caché de RAM, WebView y archivos comprimidos

**Estado:** completada.

### Objetivos y tareas
1. **Eliminar contención de lock durante el pintado Skia** (`NebulaReader/Services/PageCacheService.cs`):
   - En `TryDrawPage`, fijar la entrada (`TryPin()`) dentro de `lock (_syncRoot)`, liberar el lock antes de invocar `drawAction`, y liberar la referencia (`Unpin()`) en `finally`. Así la precarga en segundo plano nunca se bloquea esperando al rasterizado de UI/GL.
2. **Caché de páginas con presupuesto de memoria en MB** (`NebulaReader/Services/PageCacheService.cs`, `NebulaReader/ViewModels/ReaderViewModel.cs`):
   - Contabilizar bytes reales aproximados (`SKBitmap.ByteCount` + `FittedBitmap` + `SKImage` si aplica) y aplicar tope de RAM (p. ej. ~150 MB en móvil, ~350 MB en escritorio) junto con la ventana deslizante de páginas.
   - En Windows (`SKCanvasView`), omitir la creación anticipada de `SKImage.FromBitmap(bitmap)` que el renderizador CPU no utiliza.
3. **Caché LRU de miniaturas en el navegador de páginas** (`NebulaReader/ViewModels/ReaderViewModel.cs`):
   - Conservar miniaturas pequeñas (`160–240 px`) en un caché LRU acotado por sesión de libro (p. ej. 60–80 entradas o ~12 MB) para que reabrir *Ir a página → Miniaturas* sea instantáneo sin re-decodificar páginas.
4. **Eliminar espera activa en escaneo de proporciones PDF** (`NebulaReader/Platforms/Android/PdfBookSource.Android.cs`, `NebulaReader/Platforms/Windows/PdfBookSource.Windows.cs`):
   - Reemplazar el bucle `while (Volatile.Read(ref _activeRenderWaiters) > 0) await Task.Delay(12, ct);` por una compuerta de prioridad basada en señal asíncrona (`SemaphoreSlim` / `TaskCompletionSource`).
5. **Optimizar archivos CBR sólidos (RAR)** (`NebulaReader/Services/CbrBookSource.cs`):
   - Detectar `_archive.IsSolid` y evitar la descompresión `O(N²)` desde la entrada 0 en cada página mediante un buffer secuencial acotado en caché temporal (`stream_cache`) que extraiga en orden las entradas cercanas al leer.
6. **Optimización de WebView en EPUB y PDF adaptable** (`NebulaReader/Views/EpubReaderPage.cs`, `NebulaReader/Views/PdfAdaptiveReaderPage.cs`, `NebulaReader/Services/TextFontCatalog.cs`, `NebulaReader/Services/ReadingTextStyle.cs`):
   - Separar las reglas `@font-face` en un `<style id="nebula-font-face">` independiente del resto de estilos (`<style id="nebula-reader-style">`), evitando re-serializar hasta 1.1 MB de base64 por `EvaluateJavaScriptAsync` al cambiar tamaño, tema o márgenes; evaluar carga directa de fuentes vía `WebViewAssetLoader` (Android) / `SetVirtualHostNameToFolderMapping` (Windows) para eliminar base64 por completo.
   - Ejecutar `_source.BuildChapterHtml(...)` en `Task.Run` para no congelar el hilo UI en capítulos pesados con imágenes.
   - Optimizar el temporizador de progreso de lectura (cada 2 s): registrar `lastScrollY` en JS y omitir el recorrido completo de `document.createTreeWalker` cuando el usuario no se ha desplazado.
   - Cachear texto plano extraído por capítulo/página durante la sesión para que las búsquedas sucesivas no reabran el EPUB/PDF completo desde disco.

### Criterio de aceptación
- `PageCacheService` respeta el presupuesto de memoria y pasa pruebas concurrentes de pin/eviction sin deadlocks ni `ObjectDisposedException`.
- Cambiar tamaño de letra o tema nocturno en EPUB/PDF adaptable no re-envía `@font-face` base64 y ocurre sin tirones.
- Reabrir miniaturas en un PDF/CBZ largo reutiliza miniaturas cacheadas.

**Registro de validación (Fase 3):**
- **Pintado Skia sin contención de lock y presupuesto de RAM (`PageCacheService.cs`, `IPageCacheService.cs`, `ReaderViewModel.cs`):** `TryDrawPage` fija (`TryPin()`) tanto la entrada como `FittedSlot` dentro de `lock (_syncRoot)`, ejecuta `drawAction` fuera del lock y libera referencias en `finally`, eliminando bloqueo de la precarga durante el rasterizado y previniendo `ObjectDisposedException` ante reemplazos concurrentes de `FittedBitmap`. Se añadió presupuesto de RAM (`MaxCachedBytes`: `150 MB` en móvil, `350 MB` en escritorio; `CurrentCachedBytes`), omisión de `SKImage.FromBitmap` en escritorio CPU (`!ANDROID`) reduciendo a la mitad la RAM por página, y pausa automática de precarga especulativa al 85 % del presupuesto en `ReaderViewModel` para evitar ciclos de expulsión/re-decodificación.
- **Caché LRU de miniaturas (`ThumbnailLruCache.cs`, `ReaderViewModel.cs`):** caché LRU hilo-segura acotada por sesión de libro (`80` entradas / `12 MB`, miniaturas a `240 px`), conservada al cerrar el panel de miniaturas y limpiada al cambiar o cerrar libro.
- **Compuerta de prioridad asíncrona en PDF (`AsyncRenderPriorityGate.cs`, `PdfBookSource.cs`, `PdfBookSource.Android.cs`, `PdfBookSource.Windows.cs`):** reemplazados los bucles `Task.Delay(12)` en Android y Windows por señal asíncrona `TaskCompletionSource` sin espera activa (`EnterHighPriority()` / `WaitForIdleAsync()`).
- **Optimización de CBR sólidos (`SolidArchiveDiskCache.cs`, `CbrBookSource.cs`):** detección de `_archive.IsSolid` con extracción secuencial hacia caché temporal LRU en disco (`96 MB` en `nebula_stream_cache/cbr_solid`), evitando descompresión `O(N²)` y eliminando la carpeta temporal en `Dispose()`.
- **WebView en EPUB y PDF adaptable (`ReadingTextStyle.cs`, `EpubBookSource.cs`, `PdfAdaptiveHtmlBuilder.cs`, `EpubReaderPage.cs`, `PdfAdaptiveReaderPage.cs`):** separación de `@font-face` (`<style id="nebula-font-face">`) respecto a tema/tamaño/fuente (`<style id="nebula-reader-style">`) actualizando `#nebula-font-face` únicamente cuando cambia la familia tipográfica (evaluada la alternativa de host virtual local, se priorizó mantener la CSP estricta `default-src 'none'; font-src data:; connect-src 'none'` sin exponer rutas locales); generación HTML en `Task.Run` en EPUB y PDF adaptable; atajo de `scrollY` en JS que omite `document.createTreeWalker` en el temporizador de 2 s cuando no hubo desplazamiento; y caché de texto plano por sesión (`_chapterTextCache` / `_pageTextCache`, con invalidación tras OCR) para evitar reabrir EPUB/PDF desde disco en búsquedas sucesivas.
- **Pruebas y compilaciones (`0` advertencias, `0` errores):** `dotnet test` **277/277** superadas (incluyendo `PhaseThreeOptimizationTests.cs` con pruebas concurrentes de pin/evicción, presupuesto RAM, `ThumbnailLruCache`, `AsyncRenderPriorityGate`, `SolidArchiveDiskCache` y separación CSS); Windows `Debug` y `Release` correctos; Android `Release` R8 (`app.nebulareader.pruebas` `v1095`, `--artifacts-path releases/pruebas`) generada en `32,154,650` bytes.

---

## Fase 4 · Refactorización arquitectónica y reducción de duplicación

**Estado:** completada.

### Objetivos y tareas
1. **Unificar los filtros de la biblioteca en un solo componente** (`NebulaReader/Views/LibraryFilterBar.xaml` + `.cs`, `NebulaReader/Views/LibraryPage.xaml`):
   - Eliminar la triplicación actual de los 4 desplegables (`Formato`, `Estado`, `Etiqueta`, `Organizar por`) en `PrimarySidebar`, `InlineFilters` y `CompactFilterPanel`, reduciendo ~200 líneas de XAML y memoria de árbol visual.
2. **Retirar el sistema paralelo de diálogos inline de `LibraryPage`** (`NebulaReader/Views/LibraryPage.xaml`, `NebulaReader/Views/LibraryPage.xaml.cs`, `NebulaReader/Views/NebulaDialog.cs`):
   - Migrar `NebulaDialogOverlay` y `TagPickerOverlay` a diálogos modulares apoyados en `NebulaDialog.cs` para garantizar áreas seguras, teclado (`Ime`) y estética homogénea en toda la app.
3. **Centralizar tokens de color en vistas construidas por código** (`NebulaReader/Views/EpubReaderPage.cs`, `PdfAdaptiveReaderPage.cs`, `ReaderNotesPanel.cs`, `DocumentSearchPanel.cs`, `TextFontPicker.cs`):
   - Reemplazar hexadecimales dispersos (`#A443EE`, `#1C1830`, `#C9BFE0`, etc.) por un helper tipado (`NebulaTheme`) que resuelva directamente los tokens de `Resources/Styles/Colors.xaml`.
4. **Dividir archivos monolíticos en parciales o servicios cohesivos**:
   - Extraer responsabilidades claras de `LibraryPage.xaml.cs` (1,831 líneas — p. ej. selección/arrastre, gestión de series/etiquetas, layout adaptable), `ReaderPage.xaml.cs` (1,738 líneas — gestos/zoom vs. renderizado de páginas) y `ReaderViewModel.cs` (1,509 líneas — navegación de miniaturas y precarga).

### Criterio de aceptación
- Cero cambios de comportamiento no deseados; disminución medible de líneas duplicadas y consistencia total de paleta con `Colors.xaml`.
- Todas las pruebas unitarias y compilaciones Windows/Android siguen en `0` advertencias y `0` errores.

**Registro de validación (Fase 4):**
- **Filtros unificados (`LibraryFilterBar.xaml`, `LibraryFilterBar.xaml.cs`, `LibraryPage.xaml`):** eliminada la triplicación de los 4 selectores (`Formato`, `Estado`, `Etiqueta`, `Organizar por`) en `PrimarySidebar`, `InlineFilters` (modo 2×2 `UseTwoColumns="True"`) y `CompactFilterPanel` (`ItemMinHeight="48"`, `ChevronSize="18"`), reduciendo `LibraryPage.xaml` de `944` a `675` líneas (`-269` líneas netas).
- **Retiro del sistema paralelo de diálogos inline (`LibraryPage.xaml`, `LibraryPage.MetadataEditor.cs`, `LibraryPage.OnlineMetadata.cs`, `NebulaDialog.cs`, `Phase6DialogTests.cs`):** eliminados `NebulaDialogOverlay`, `TagPickerOverlay` y los wrappers heredados `Display*Async` de `LibraryPage`; ampliado `NebulaDialog` con `ShowCustomAsync<TResult>` (soporte para botón secundario, validación con banner de error, ancho adaptable, áreas seguras Android + `Ime` y `CancellationToken`). `NebulaDialog.cs` queda como único punto autorizado para diálogos en toda la aplicación.
- **Tokens de color centralizados (`Resources/Styles/Colors.xaml`, `Views/NebulaTheme.cs`):** añadidos los tokens semánticos faltantes a `Colors.xaml` y migradas todas las vistas construidas por código (`EpubReaderPage.cs`, `PdfAdaptiveReaderPage.cs`, `ReaderNotesPanel.cs`, `DocumentSearchPanel.cs`, `TextFontPicker.cs`, `TextReaderChrome.cs`, `TextWebInteraction.cs`, `NebulaDialog.cs`, `LibraryPage.MetadataEditor.cs` y `LibraryPage.OnlineMetadata.cs`) a `NebulaTheme`, verificado 1-a-1 contra `Colors.xaml` sin deriva.
- **División de archivos monolíticos en parciales cohesivos:**
  - `LibraryPage`: `1,849 → 288` líneas en `LibraryPage.xaml.cs` + `LibraryPage.Layout.cs` (`270`), `LibraryPage.Selection.cs` (`389`), `LibraryPage.OnlineMetadata.cs` (`615`) y `LibraryPage.MetadataEditor.cs` (`116`).
  - `ReaderPage`: `1,748 → 623` líneas en `ReaderPage.xaml.cs` + `ReaderPage.Rendering.cs` (`511`) y `ReaderPage.Gestures.cs` (`627`).
  - `ReaderViewModel`: `1,532 → 775` líneas en `ReaderViewModel.cs` + `ReaderViewModel.Preload.cs` (`604`) y `ReaderViewModel.Navigation.cs` (`181`).
- **Pruebas y compilaciones (`0` advertencias, `0` errores):** `dotnet test` **281/281** superadas (incluidas 4 pruebas estructurales nuevas en `PhaseFourArchitectureTests.cs` y regla estricta en `Phase6DialogTests.cs`); Windows `Debug` y `Release` correctos; Android `Release` R8 (`app.nebulareader.pruebas` `v1096`, `--artifacts-path releases/pruebas`) generada en `32,138,266` bytes (`-16 KB` frente a `v1095`).

---

## Fase 5 · Pulido integral de interfaz (UI/UX), ergonomía y accesibilidad

**Estado:** completada.

### Objetivos y tareas
1. **Cabecera fija con botón *Volver* en Configuración** (`NebulaReader/Views/SettingsPage.xaml`):
   - Agregar una barra superior fija con botón *Volver* y título (idéntica a `ManagementPage.xaml`) para salir sin tener que desplazarse hasta el final de los 8 paneles.
2. **Coherencia en barras de herramientas y pestañas**:
   - En `ReaderPage.xaml` (barra inferior HUD): convertir `PdfDrawHudButton` a `NebulaIconButton` solo-ícono (con tooltip y `SemanticProperties.Description`) para equilibrar la fila en pantallas estrechas de 360 dp.
   - En `ReaderPage.xaml` (`BookmarksPanel`): añadir etiquetas claras (*Marcadores* / *Miniaturas*) e indicador visual activo (`#7C3AED` + borde `#C084FC`) coherente con `ReaderNotesPanel`.
   - En `ManagementPage.xaml`: añadir `ToolTipProperties.SetText` y `SemanticProperties.Description` completos (y etiquetas consistentes donde proceda) en botones de detener, reintentar, ajustes y pantalla completa.
3. **Experiencia de búsqueda continua sin pérdida de resultados** (`NebulaReader/Views/DocumentSearchPanel.cs`, `ReaderPage.PdfText.cs`, `EpubReaderPage.cs`, `PdfAdaptiveReaderPage.cs`):
   - Al elegir una coincidencia, colapsar la lista completa a una minibarra flotante discreta `< 3 / 14 >  ×` (y botón para reabrir lista) que permita saltar entre resultados sin re-escanear el documento.
   - No limpiar `_items` inmediatamente al teclear antes de que venza el debounce de 300 ms, evitando parpadeos.
4. **Renovación de *Inicio*, tarjetas de *Biblioteca* y estados vacíos** (`NebulaReader/Views/LibraryPage.xaml`):
   - Hacer toda la tarjeta de *Continuar leyendo* tocable para reanudar lectura directamente y sustituir los dos botones apilados (`Continuar` + `Acciones`) por un único botón compacto de menú (`⋮`), logrando tarjetas más elegantes y compactas.
   - Añadir una fina barra de progreso neón (`3 px`) al pie del contenedor de portada en las vistas de *Biblioteca* (y distintivo sutil *Leído* al 100 %).
   - Incorporar botones de acción directa (*Añadir documentos* o *Limpiar filtros*) dentro de la tarjeta de estado vacío de Biblioteca y estilizar el estado vacío de `BookmarksView` en `ReaderPage.xaml` con estética Dark Neon.
5. **Accesibilidad táctil y transparencia en Ajustes** (`NebulaReader/Views/LibraryPage.xaml`, `ReaderNotesPanel.cs`, `SettingsPage.xaml`, `SettingsViewModel.cs`):
   - Garantizar zonas táctiles efectivas ≥ 44–48 dp en badges de selección de biblioteca y swatches de color de resaltado (con `SemanticProperties.Description` en todos).
   - Añadir botón mostrar/ocultar y limpiar en los campos de API Key (`IsPassword`) de `SettingsPage.xaml`.
   - En *Limpiar caché* (`SettingsViewModel.ClearCacheAsync`), mostrar el espacio ocupado actual en MB e incluir la limpieza controlada de `pdf_ocr/` y `stream_cache/` (con confirmación clara si afecta caché OCR).

### Criterio de aceptación
- Verificación visual en teléfono Android (vertical/horizontal) y escritorio Windows comprobando que no hay recortes, solapamientos ni objetivos táctiles diminutos.
- La búsqueda permite recorrer múltiples resultados consecutivos sin re-ejecutar el escaneo.

**Registro de validación (Fase 5):**
- **Cabecera fija en Configuración (`SettingsPage.xaml`, `SettingsPage.xaml.cs`):** añadida barra superior fija (`SettingsHeaderBar` en fila 0 sobre `<ScrollView Grid.Row="1">`) con botón *Volver*, subtítulo `PREFERENCIAS` y título `Configuración`, manteniendo el ancho adaptable sincronizado con `SettingsContainer`.
- **Coherencia en HUD, pestañas y Gestión (`ReaderPage.xaml`, `ManagementPage.xaml`):** convertido `PdfDrawHudButton` a `NebulaIconButton` solo-ícono con tooltip y descripción semántica; etiquetadas las pestañas *Marcadores* y *Miniaturas* en `BookmarksPanel` con estado activo coherente (`NeonPurpleDeep` + `SelectedBorder`); añadidos tooltips, descripciones semánticas y etiquetas consistentes en los botones de detener, reintentar, ajustes y pantalla completa en `ManagementPage.xaml`.
- **Búsqueda continua sin pérdida ni parpadeo (`DocumentSearchPanel.cs`, `DocumentSearchNavigator.cs`, `ReaderPage.PdfText.cs`):** al seleccionar una coincidencia, el panel se colapsa a una minibarra flotante discreta (`‹  3 / 14  ›  ×`) que recorre resultados cíclicamente sin re-escanear y permite reabrir la lista intacta; los resultados previos no se limpian antes de vencer el debounce de 300 ms; `IsPdfAuxiliaryPanelOpen` usa `IsExpanded` para no bloquear la lectura mientras la minibarra está activa.
- **Tarjetas de Inicio, Biblioteca y estados vacíos (`LibraryPage.xaml`, `LibraryDisplayItem.cs`, `LibraryViewModel.cs`, `ReaderPage.xaml`):** tarjetas de *Continuar leyendo* completamente tocables para reanudar lectura con un único botón compacto `⋮`; barra de progreso neón de `3 px` al pie de la portada y distintivo *Leído* al 100 % en las vistas de Biblioteca; botones de acción directa (*Añadir documentos* / *Limpiar filtros*) en el estado vacío de Biblioteca y tarjeta Dark Neon en `BookmarksView.EmptyView`.
- **Accesibilidad táctil ≥ 44 dp y transparencia de caché (`LibraryPage.xaml`, `ReaderNotesPanel.cs`, `TextWebInteraction.cs`, `ReaderPage.PdfText.cs`, `SettingsPage.xaml`, `SettingsPage.xaml.cs`, `SettingsViewModel.cs`, `CacheStorageInspector.cs`):** zonas táctiles `44×44 dp` en todos los badges de selección de biblioteca y swatches de color de resaltado (con `SemanticProperties.Description` y tooltips); botones mostrar/ocultar y limpiar en los 3 campos de API Key (`Metron`, `Comic Vine`, `Google Books`); medición real de caché en MB (`covers/`, `pdf_ocr/`, `stream_cache/` + temporales sólidos) y limpieza controlada con confirmación explícita antes de borrar caché OCR.
- **Pruebas y compilaciones (`0` advertencias, `0` errores):** `dotnet test` **285/285** superadas (incluidas 4 pruebas nuevas en `PhaseFiveUiUxTests.cs`); Windows `Debug` y `Release` correctos; Android `Release` R8 (`app.nebulareader.pruebas` `v1097`, `--artifacts-path releases/pruebas`) generada en `32,150,554` bytes.

---

## Fase 6 · Paridad de lectura de texto (EPUB y PDF adaptable)

**Estado:** completada.

### Objetivos y tareas
1. **Modo inmersivo y atajos de teclado en lectores de texto** (`NebulaReader/Views/EpubReaderPage.cs`, `NebulaReader/Views/PdfAdaptiveReaderPage.cs`, `NebulaReader/Views/TextWebInteraction.cs`):
   - Permitir ocultar y mostrar automáticamente cabecera y barra inferior al tocar la zona central (igual que `ReaderPage`), maximizando el área de lectura especialmente en pantalla completa.
   - Añadir soporte completo de teclado en Windows: `←`/`→` o `RePág`/`AvPág` para capítulo/página, `Ctrl+F` para buscar, `Ctrl+B` para marcador, `F11` para pantalla completa, `Esc` para cerrar paneles/salir.
2. **Marcadores e índice EPUB sin fricciones** (`NebulaReader/Views/EpubReaderPage.cs`, `NebulaReader/Views/ReaderNotesPanel.cs`):
   - Mostrar confirmación visual inmediata (toast breve + estado activo del icono de marcador) al guardar o quitar un marcador EPUB.
   - Presentar cada marcador con porcentaje aproximado o breve extracto del párrafo (en lugar del desplazamiento de caracteres crudo `Capítulo 3 · 14821`).
   - Añadir botón de eliminar marcador en la pestaña *Marcadores* de `ReaderNotesPanel` (paridad con Resaltados, Comentarios y Dibujos).
   - Retirar el límite silencioso `.Take(100)` en el índice EPUB y mostrar la tabla de contenidos completa en una lista virtualizada/filtrable.
3. **Opciones tipográficas editoriales** (`NebulaReader/Services/ReadingTextStyle.cs`, `NebulaReader/Models/BookReaderPreferences.cs`, `NebulaReader/ViewModels/SettingsViewModel.cs`, `SettingsPage.xaml`, `EpubReaderPage.cs`, `PdfAdaptiveReaderPage.cs`):
   - Incorporar tema **Sepia / Cálido** (junto a Oscuro y Claro) con paleta contrastada y descansada.
   - Añadir controles de **interlineado** (Compacto / Cómodo / Amplio) y **márgenes horizontales** (Estrecho / Normal / Amplio), persistidos globalmente y personalizables por libro.

### Criterio de aceptación
- EPUB y PDF adaptable permiten lectura inmersiva a pantalla completa, navegación completa por teclado en Windows y personalización de tema (Oscuro/Claro/Sepia), interlineado y márgenes.
- Pruebas unitarias en `ReadingTextStyle` / `TextFontCatalog` cubren tema Sepia, interlineado y márgenes; el índice EPUB maneja > 100 capítulos sin truncamiento.

**Registro de validación (Fase 6):**
- **Modo inmersivo y atajos de teclado en lectores de texto (`TextWebInteraction.cs`, `EpubReaderPage.cs`, `PdfAdaptiveReaderPage.cs`):** añadido detector de toque central `InstallImmersiveTapHandlerAsync` (`nebula-ui://toggle-chrome`, respetando enlaces, botones y selección de texto) para ocultar/mostrar cabecera y pie en EPUB y PDF adaptable (con restauración al volver); añadido soporte completo de teclado en Windows (`←`/`→`, `RePág`/`AvPág`, `Ctrl+F`, `Ctrl+B`, `F11`, `Esc`).
- **Marcadores e índice EPUB sin fricciones (`EpubBookmarkFormatter.cs`, `EpubReaderPage.cs`, `PdfAdaptiveReaderPage.cs`, `ReaderPage.PdfText.cs`, `ReaderNotesPanel.cs`, `ReaderViewModel.Navigation.cs`):** confirmación visual inmediata con icono activo (`nebula_bookmark_remove.png`/`nebula_bookmark_add.png`) y toast breve (*Marcador guardado* / *Marcador quitado*) al alternar marcadores; etiquetas EPUB formateadas con porcentaje y extracto del párrafo (`Capítulo · XX% · «…»`) sin desplazamientos de caracteres crudos; botón *Eliminar* con confirmación en la pestaña *Marcadores* de `ReaderNotesPanel` conectado a EPUB, PDF adaptable y PDF original; retirado `.Take(100)` del índice EPUB y reemplazado por `CollectionView` virtualizado con búsqueda en vivo (`EpubBookmarkFormatter.FilterToc`).
- **Opciones tipográficas editoriales (`TextTypographyOptions.cs`, `BookReaderPreferences.cs`, `ReadingTextStyle.cs`, `IReaderSettingsService.cs`, `ReaderSettingsService.cs`, `LibraryDatabase.cs`, `LibraryBackup.cs`, `LibraryBackupService.cs`, `SettingsViewModel.cs`, `SettingsPage.xaml`, `SettingsPage.xaml.cs`):** incorporados tema **Sepia** (`#f4ecd8` / `#3b2c1d` / enlaces `#8a4b14`) junto a Claro y Oscuro con retrocompatibilidad sobre `TextNightMode`, controles de **interlineado** (Compacto `1.4` / Cómodo `1.65` / Amplio `1.95`) y **márgenes horizontales** (Estrecho `60rem`/`0.7rem` / Normal `50rem`/`1.4rem` / Amplio `38rem`/`2.2rem`), migración SQLite `ALTER TABLE`, respaldo retrocompatible, vista previa nativa en vivo en Ajustes y personalización por libro en EPUB y PDF adaptable.
- **Pruebas y compilaciones (`0` advertencias, `0` errores):** `dotnet test` **291/291** superadas (incluidas 6 pruebas nuevas en `PhaseSixTextReadingTests.cs`); Windows `Debug` y `Release` correctos; Android `Release` R8 (`app.nebulareader.pruebas` `v1098`, `--artifacts-path releases/pruebas`) generada en `32,166,938` bytes.

---

## Fase 7 · Nuevas funciones de lectura visual (Cómics, Manga y PDF)

**Estado:** completada.

### Objetivos y tareas
1. **Doble página inteligente para cómics y manga** (`NebulaReader/Views/ReaderPage.xaml.cs`, `NebulaReader/ViewModels/ReaderViewModel.cs`, `NebulaReader/Models/BookReaderPreferences.cs`):
   - Añadir opción por libro **Portada individual** (*Cover Solo*) en modo doble página para mostrar la página 1 sola y emparejar correctamente `(2,3)`, `(4,5)`, etc.
   - Detectar automáticamente páginas panorámicas (`aspect < 1.0f`, reutilizando `_pageAspectRatios`) y renderizarlas a ancho completo en una sola ranura sin aplastarlas junto a otra página.
2. **Índice / Tabla de contenidos (TOC) nativo para PDF** (`NebulaReader/Services/PdfTextExtractor.cs`, `NebulaReader/Views/ReaderPage.xaml`, `NebulaReader/Views/ReaderPage.xaml.cs`, `NebulaReader/Views/PdfAdaptiveReaderPage.cs`):
   - Extraer marcadores/esquema nativos del PDF mediante `PdfPig` (`document.TryGetBookmarks(out var bookmarks)`), con jerarquía de niveles y salto directo a página.
   - Exponer la pestaña *Índice* dentro del panel *Ir a página* en `ReaderPage` y en la barra de `PdfAdaptiveReaderPage` cuando el PDF incluya esquema.
3. **Soporte para archivos `.cb7` (7-Zip) y `.cbt` (TAR)** (`NebulaReader/Services/Cb7BookSource.cs`, `CbtBookSource.cs`, `BookSourceFactory.cs`, `DocumentFileTypes.cs`, `BookFormat.cs`, `BookMetadataExtractor.cs`, `AndroidManifest.xml`, `FileAssociationRegistration.cs`):
   - Implementar lectura offline de `.cb7` y `.cbt` aprovechando `SharpCompress 0.50.9` ya incluido (0 KB adicionales en dependencias), con orden natural de páginas, detección de portada y registro de asociaciones en Android y Windows.
4. **Recorte automático de márgenes blancos (*Smart Crop*)** (`NebulaReader/Services/PageMarginCropper.cs`, `NebulaReader/Views/ReaderPage.xaml.cs`, `NebulaReader/Models/BookReaderPreferences.cs`):
   - Calcular en SkiaSharp el rectángulo útil recortando franjas uniformes blancas/claras en escaneos y cómics (con margen de seguridad y caché de `SKRect` por página para coste nulo al repintar).
   - Exponer interruptor por libro *Recortar márgenes* en *Opciones de lectura*.
5. **Auto-scroll continuo y atenuador nocturno cálido OLED** (`NebulaReader/Views/ReaderPage.xaml.cs`, `NebulaReader/Views/ReaderPage.xaml`):
   - En modo vertical continuo (webtoons/manga), añadir control de **auto-scroll** con velocidad ajustable (pausa automática al tocar la pantalla), reutilizando el bucle VSync ya implementado.
   - Añadir filtro/atenuador nocturno suave (reducción de brillo + tinte cálido opcional) que atenúe páginas blancas brillantes en entornos oscuros sin invertir los colores de ilustraciones ni portadas.

### Criterio de aceptación
- Pruebas unitarias cubren emparejamiento de doble página con portada individual y páginas panorámicas, extracción de TOC PDF con `PdfPig`, apertura de archivos `.cb7`/`.cbt` reales de prueba y cálculo de recorte *Smart Crop*.
- Validación visual en Windows y Android confirmando fluidez VSync y ausencia de regresiones en zoom/pan.

**Registro de validación (Fase 7):**
- **Doble página inteligente (`DoublePageSpreadPlanner.cs`, `BookReaderPreferences.cs`, `ReaderViewModel.cs`, `ReaderViewModel.Preferences.cs`, `ReaderViewModel.Preload.cs`, `ReaderPage.Rendering.cs`, `ReaderPage.xaml`):** planificador determinista de pliegos con opción persistida por libro *Portada individual* (*Cover Solo*) y detección automática de páginas panorámicas (`aspect < 1.0`) renderizadas a ancho completo en una ranura; navegación adelante/atrás e indicador de página sincronizados con el pliego real; preferencias del visor extraídas a `ReaderViewModel.Preferences.cs` manteniendo `ReaderViewModel.cs` por debajo de 700 líneas.
- **Índice / TOC nativo para PDF (`PdfTextExtractor.cs`, `ReaderViewModel.Navigation.cs`, `ReaderPage.xaml`, `ReaderPage.xaml.cs`, `PdfAdaptiveReaderPage.cs`):** extracción jerárquica con `PdfPig` (`TryGetBookmarks`) en segundo plano sin bloquear apertura; pestaña *Índice* dinámica en *Ir a página* de `ReaderPage` y diálogo filtrable/virtualizado en la cabecera de `PdfAdaptiveReaderPage` cuando el PDF incluye esquema.
- **Soporte `.cb7` y `.cbt` (`Cb7BookSource.cs`, `CbtBookSource.cs`, `BookFormat.cs`, `BookSourceFactory.cs`, `BookMetadataExtractor.cs`, `DocumentFileTypes.cs`, `FilePickerService.cs`, `FilePickerService.Android.cs`, `FileAssociationRegistration.cs`, `MainActivity.cs`, `Package.appxmanifest`, `LibraryViewModel.cs`, `LibraryBackupService.cs`):** lectura offline con `SharpCompress 0.50.9` (0 KB extra en dependencias), caché temporal para archivos 7z sólidos (`SolidArchiveDiskCache`), detección por *magic bytes* (`7z` y `ustar` en offset 257), orden natural, portada y `ComicInfo.xml`, filtro de biblioteca, respaldo y registro de asociaciones Android/Windows.
- **Recorte automático de márgenes blancos (*Smart Crop*) (`PageMarginCropper.cs`, `BookReaderPreferences.cs`, `LibraryDatabase.cs`, `ReaderViewModel.Preload.cs`, `ReaderPage.Rendering.cs`):** cálculo muestreado en SkiaSharp con tolerancia a ruido y margen de seguridad, caché de rectángulos normalizados por página (coste nulo al repintar y sin copiar bitmaps), reconstrucción de coordenadas completas para mantener alineados los overlays PDF y migración SQLite + respaldo retrocompatible.
- **Auto-scroll continuo VSync y atenuador cálido OLED (`ReaderVisualFilter.cs`, `ReaderPage.Gestures.cs`, `ReaderPage.Rendering.cs`, `ReaderPage.xaml`, `ReaderPage.xaml.cs`, `ReaderPage.Android.cs`, `SettingsViewModel.cs`, `SettingsPage.xaml`):** control flotante compacto de auto-scroll (`0.5×`–`3.0×`, pausa automática al tocar/rueda/fin del documento) integrado en el bucle VSync, y filtro `ReaderVisualFilter.OledWarmDim` (`OledWarmDimPaint`) que atenúa brillo y luz azul sin invertir ilustraciones ni portadas, disponible por libro y en Ajustes.
- **Pruebas y compilaciones (`0` advertencias, `0` errores):** `dotnet test` **298/298** superadas (incluidas 7 pruebas nuevas en `PhaseSevenVisualReadingTests.cs` con fixture real `sample_comic.cb7`, TAR `ustar` real y PDF con `/Outlines` jerárquico); Windows `Debug` y `Release` correctos; Android `Release` R8 (`app.nebulareader.pruebas` `v1100`, `--artifacts-path releases/pruebas`) generada en `32,449,562` bytes y validada en dispositivo físico `moto g stylus 5G` (`ZY22GVP4JR`) con convivencia intacta frente a `app.nebulareader.mobile` (`v11 / 2.2.1`) y `ZERO_APP_ERRORS_IN_LOGCAT` (incluyendo corrección en vivo del posicionamiento dinámico de `AutoScrollPill` sobre `BottomHudBar` y ajuste de tipografía/padding en las 3 pestañas de *Ir a página* para evitar recortes en pantalla angosta).

---

## Fase 8 · Organización avanzada de biblioteca, exportación Markdown, TTS offline y estadísticas

**Estado:** completada.

### Objetivos y tareas
1. **Ordenación flexible, Favoritos y estanterías personalizadas** (`NebulaReader/Services/LibraryBrowseService.cs`, `NebulaReader/Services/LibraryDatabase.cs`, `NebulaReader/ViewModels/LibraryViewModel.cs`, `NebulaReader/Views/LibraryPage.xaml`):
   - Añadir selector de ordenación: *Título (A–Z)*, *Última lectura*, *Añadidos recientemente*, *Progreso (%)*, *Autor* y *Páginas* (ascendente/descendente).
   - Añadir marcado de **Favoritos** (estrella rápida + filtro dedicado) y **Estanterías / Colecciones** personalizadas (p. ej. *Por leer*, *Estudio*, *Terminados*) persistidas en SQLite e incluidas en `LibraryBackupService` (con compatibilidad retroactiva de respaldos anteriores).
   - Enriquecer la pantalla de *Inicio* con una sección **Añadidos recientemente** y acceso rápido a *Favoritos*.
2. **Exportación de resaltados, notas y marcadores a Markdown (`.md`) / texto plano** (`NebulaReader/Services/BookNotesExporter.cs`, `NebulaReader/Views/ReaderNotesPanel.cs`):
   - Añadir botón **Exportar notas (`.md`)** en `ReaderNotesPanel` que genere un documento Markdown limpio con metadatos del libro, citas en bloque (`>`), etiqueta de color, comentarios y ubicación (capítulo/página), guardado mediante `IFilePickerService` o compartido vía `Share.Default` en Android.
3. **Lectura en voz alta offline (TTS) para EPUB y PDF adaptable** (`NebulaReader/Services/OfflineTtsController.cs`, `NebulaReader/Views/EpubReaderPage.cs`, `NebulaReader/Views/PdfAdaptiveReaderPage.cs`):
   - Integrar `TextToSpeech.Default` de MAUI usando las voces locales del sistema (Android y Windows, \$0, 100 % offline).
   - Barra compacta de reproducción (reproducir/pausar, párrafo anterior/siguiente, velocidad `0.75×`–`2.0×`, selector de voz local disponible y detención limpia al salir o bloquear).
4. **Estadísticas locales de lectura y tiempo restante estimado** (`NebulaReader/Models/ReadingSession.cs`, `NebulaReader/Services/LibraryDatabase.cs`, `NebulaReader/Services/ReadingStatsService.cs`, `NebulaReader/Views/LibraryPage.xaml`):
   - Registrar sesiones locales ligeras (`BookId`, fecha, duración activa sin contar inactividad, páginas/avance leído) en SQLite (incluible opcionalmente en respaldo, 100 % local y privado).
   - Calcular racha diaria, tiempo leído hoy/semana, ritmo promedio y tiempo restante estimado del libro/capítulo, mostrándolo en una tarjeta compacta en *Inicio* y en la cabecera de lectura.

### Criterio de aceptación
- Pruebas unitarias cubren todos los criterios de ordenación, Favoritos/Estanterías con exportación/importación de respaldo retrocompatible, generación Markdown de notas y cálculo de estadísticas/tiempo restante.
- TTS funciona offline en Android y Windows sin fugas de recursos al cerrar la página.

**Registro de validación (Fase 8):**
- **Ordenación flexible, Favoritos y Estanterías (`BookItem.cs`, `LibraryBrowseService.cs`, `LibraryDatabase.cs`, `LibraryBackup.cs`, `LibraryBackupService.cs`, `LibraryService.cs`, `LibraryDisplayItem.cs`, `LibraryViewModel.cs`, `LibraryFilterBar.xaml`/`.cs`, `LibraryPage.xaml`, `LibraryPage.OnlineMetadata.cs`, `LibraryPage.MetadataEditor.cs`):** incorporados los 6 criterios de ordenación (*Título*, *Última lectura*, *Añadidos recientemente*, *Progreso*, *Autor*, *Páginas*) con dirección ascendente/descendente, marcado de **Favoritos** (`IsFavorite`) y **Estanterías** personalizadas (`Shelf` con presets *Por leer*, *Estudio*, *Terminados* + creación libre), migraciones SQLite `ALTER TABLE`, respaldo retrocompatible y nuevas secciones en *Inicio* (**Añadidos recientemente** + botón rápido **★ Favoritos**).
- **Exportación de notas a Markdown / texto plano (`BookNotesExporter.cs`, `ReaderNotesPanel.cs`, `IFilePickerService.cs`, `FilePickerService.cs`, `FilePickerService.Windows.cs`, `FilePickerService.Android.cs`):** botón `.md` en `ReaderNotesPanel` que exporta metadatos, resaltados con citas en bloque (`>`) y color, comentarios y marcadores a `.md` o `.txt` mediante `FileSavePicker` en Windows y `Share.Default` en Android (100 % offline).
- **Lectura en voz alta offline TTS (`TtsParagraphSplitter.cs`, `OfflineTtsController.cs`, `OfflineTtsBar.cs`, `EpubReaderPage.cs`, `PdfAdaptiveReaderPage.cs`):** integración 100 % offline sobre `TextToSpeech.Default` con segmentación natural por párrafos/oraciones, barra compacta con reproducir/pausar, párrafo anterior/siguiente, velocidad `0.75×`–`2×`, selector de voces locales del sistema y detención limpia al cambiar capítulo/página o cerrar el lector.
- **Estadísticas locales y tiempo restante estimado (`ReadingSession.cs`, `ReadingStatsService.cs`, `LibraryDatabase.cs`, `LibraryViewModel.cs`, `ReaderViewModel.cs`, `ReaderPage.xaml`, `EpubReaderPage.cs`, `PdfAdaptiveReaderPage.cs`):** tabla `ReadingSessions` en SQLite (incluida opcionalmente en respaldos con retrocompatibilidad), `ReadingSessionTracker` con tope de inactividad de 120 s, tarjeta compacta en *Inicio* (racha diaria, hoy y últimos 7 días) y tiempo restante estimado (`~X min restantes`) en las cabeceras/pie de lectura.
- **Pruebas y compilaciones (`0` advertencias, `0` errores):** `dotnet test` **305/305** superadas (incluidas 7 pruebas nuevas en `PhaseEightFeaturesTests.cs`); Windows `Debug` y `Release` correctos; Android `Release` R8 (`app.nebulareader.pruebas` `v1101`, `--artifacts-path releases/pruebas`) generada en `32,502,810` bytes.

---

## Fase 9 · Verificación integral, auditoría R8/AAB y publicación oficial

**Estado:** pendiente.

### Objetivos y tareas
1. **Batería completa de pruebas automatizadas y compilación limpia**:
   - Ejecutar `dotnet test NebulaReader.Tests/NebulaReader.Tests.csproj` (100 % aprobadas), `node --test` en `backend/play-integrity-worker` (13/13) y compilar Windows `Debug` y `Release` con `0` advertencias y `0` errores.
2. **Validación en dispositivo físico (`app.nebulareader.pruebas`)**:
   - Compilar e instalar APK `Release` R8 de pruebas (`--artifacts-path releases/pruebas`, `ApplicationVersion` incrementado) siguiendo `docs/REGLAS_DE_COMPILACION.md`.
   - Validar en vertical, horizontal y pantalla completa: arranque rápido, filtros/ordenación/favoritos, PDF adaptable con las 10 fuentes + tema Sepia + TTS, doble página inteligente + *Smart Crop* + TOC PDF + `.cb7`/`.cbt`, exportación Markdown, estadísticas en *Inicio* y `logcat` limpio (`ZERO_APP_ERRORS_IN_LOGCAT`) con convivencia intacta frente a `app.nebulareader.mobile`.
3. **Empaquetado, firma y auditoría del AAB oficial**:
   - Incrementar `ApplicationVersion` y `ApplicationDisplayVersion` en `NebulaReader/NebulaReader.csproj`.
   - Ejecutar `dotnet clean` + `dotnet publish` oficial con `-p:RuntimeIdentifier=android-arm64`, 4 ABI y keystore oficial externo.
   - Auditar el AAB exacto con `python scripts/auditar_aab.py`, `jarsigner -verify` y comprobación de las 4 ABI, 4/4 símbolos nativos, `r8.json`, `proguard.map`, R8 ≥ 25 %, `0` escrituras `SHORT_EDGES`, preservación de `EncryptedSharedPreferences$PrefKeyEncryptionScheme` y reducción verificada de activos innecesarios.
4. **Publicación y validación post-Play Store**:
   - Subir el AAB oficial auditado a Google Play Console con notas de versión actualizadas (`<es-419>` y `<en-US>`), actualizar `app.nebulareader.mobile` desde Google Play en dispositivo físico y confirmar `versionCode`/`versionName` y lectura offline sin conexión.

### Criterio de aceptación
- Cero errores y cero advertencias de compilación en Windows y Android, auditoría AAB aprobada al 100 % y actualización verificada desde Google Play Store.
