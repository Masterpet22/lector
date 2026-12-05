# Plan de desarrollo · lectura PDF y EPUB

**Estado general:** fase 1 completada; fases 2 a 6 pendientes. Orden recomendado: fidelidad de imágenes → selección directa → resaltado → dibujo → interfaz y tipografía → diálogos. Mantener lectura local sin conexión y conservar intactos los documentos originales.

## Fase 1 · Orden de imágenes pequeñas en PDF adaptable

**Estado:** completada.

- Reproducir con la página 181 de «El Señor de los Anillos» mostrada en las capturas: registrar coordenadas, tamaño, matriz de transformación y orden de los tres símbolos pequeños, del texto vecino y de sus posiciones en la página original. Añadir una muestra de regresión que conserve estos casos sin depender del libro completo.
- Distinguir ilustraciones de bloque de imágenes pequeñas integradas en una línea, como símbolos o marcas. Insertar estas últimas junto al fragmento y la línea correspondientes, según su posición y línea base; respetar columnas y el orden real de lectura cuando varias imágenes comparten altura.
- Revisar la extracción y `PdfAdaptiveHtmlBuilder.FindInsertionIndex` para que la asociación no dependa solo de la distancia al bloque ni de ordenar por altura. Conservar transparencia, proporción y límites de memoria; no descartar automáticamente una imagen pequeña por su tamaño.

**Criterio de aceptación.** Los tres símbolos aparecen en el mismo orden y junto al mismo pasaje que en la página original, en Windows y Android. Otras páginas con imágenes en línea, ilustraciones grandes, columnas o solo imágenes conservan su orden, sin duplicados ni texto oculto.

**Registro de validación (Fase 1).**
- **Reproducción (pág. 181, `595.28 × 841.89 pt`):** CTM base `0.719877 0 0 -0.720179 50 841.8898 cm` + `1 0 0 1 -4816 0 cm` y tres invocaciones `/Image0 Do` (`17×15 px` JPEG, `12.24 × 11.52 pt`): `IMG[0]` (`17 0 0 -16 5401 88 cm`, caja `471.13, 778.51, 483.37, 790.04`) tras `¡No viajes de noche!`; `IMG[1]` (`17 0 0 -16 5306 140 cm`, caja `402.74, 741.06, 414.98, 752.59`) tras `...es Aragorn.`; `IMG[2]` (`17 0 0 -16 5467 480 cm`, caja `518.64, 496.20, 530.88, 507.73`) tras `¡Adiós!`. También se corrigieron fragmentos en una misma línea base (caso pág. 32 con dos runas en medio de la línea) y la transparencia de máscaras suaves (`SKAlphaType.Unpremul`, casos págs. 3 y 58).
- **Muestra y pruebas:** se añadió `NebulaReader.Tests/Fixtures/inline_symbols_regression.pdf` (generado por `generate_inline_symbols_pdf.py`) y 6 pruebas nuevas en `PdfTextExtractorTests.cs` (incluido reescalado acotado de mapas/ilustraciones de alta resolución como la pág. 7, `3046×4096` / `4.4 MB` → `1523×2048` / `1.1 MB` JPEG conservando proporción). `dotnet test NebulaReader.Tests/NebulaReader.Tests.csproj` superó **199/199** pruebas; además se validaron 15 páginas representativas del libro real sin pérdida ni duplicación de imágenes ni deriva de texto, junto con vista previa HTML de las págs. 7, 181, 32 y 58 (modo nocturno).
- **Compilación y plataformas:** Windows (`net10.0-windows10.0.19041.0`, `0` advertencias / `0` errores, compilado con `--artifacts-path` para no interferir con la instancia abierta) y Android Release R8 (`app.nebulareader.pruebas`, `versionCode=1063`, `android-arm64`), instalado con `adb install -r` coexistiendo con `app.nebulareader.mobile`.
- **Limitaciones observadas:** se conserva un techo de seguridad de `64 M` muestras / `32 MB` brutos para evitar agotamiento de memoria ante PDFs corruptos o extremos; las ilustraciones legítimas de alta resolución por encima de `8 M` muestras o `3 MB` se reescalan de forma proporcional en lugar de omitirse.

## Fase 2 · Selección directa y acciones según contexto

**Estado:** pendiente.

- En el PDF normal, iniciar selección sobre texto con pulsación prolongada en Android y arrastre de ratón en Windows, sin activar «Seleccionar» ni abrir antes «Buscar y seleccionar texto». Mantener tiradores táctiles, selección de varias líneas, teclado y posibilidad de cancelar; los gestos de cambio de página deben seguir funcionando cuando no se inicia una selección.
- Mostrar junto a la selección un menú compacto con Copiar, Compartir texto, Comentar y Resaltar; ocultarlo al borrar la selección, cambiar de página o abrir otro panel. Reutilizar el fragmento exacto y las coordenadas de texto nativo u OCR. En PDF adaptable y EPUB ajustable, armonizar la barra contextual con el mismo comportamiento, sin duplicar el menú nativo del sistema.
- Dar acceso independiente y visible a Buscar, Reconocer texto de la página, OCR del documento y Notas o marcadores, según proceda. Quitar la ventana general «Buscar y seleccionar texto» y el botón «Seleccionar», conservando búsqueda y OCR utilizables sin selección.

**Criterio de aceptación.** Desde una página PDF normal se puede seleccionar por gesto y usar las cuatro acciones contextuales sin abrir una ventana previa. Buscar y OCR funcionan sin selección. La selección y sus acciones siguen alineadas después de zoom, desplazamiento y giro, tanto con texto nativo como reconocido.

## Fase 3 · Resaltado persistente de texto

**Estado:** pendiente.

- Guardar resaltados por libro, página y anclaje de texto con rectángulos PDF, color y contexto suficiente para recuperar el pasaje. Aceptar una o varias líneas de texto nativo u OCR y mostrar el resaltado en la página normal y en el modo adaptable cuando corresponda.
- Ofrecer crear, cambiar color y quitar un resaltado desde el menú contextual y desde una lista de anotaciones. Evitar que el color tape el texto; distinguir selección temporal, resultado de búsqueda, comentario y resaltado guardado.
- Incluir los resaltados en respaldo e importación, con compatibilidad para respaldos antiguos. Mantener intacto el PDF original y conservar los anclajes al cambiar zoom, orientación o dispositivo.

**Criterio de aceptación.** Un resaltado de varias líneas reaparece en el mismo pasaje tras cerrar, reabrir y restaurar un respaldo; se puede editar o eliminar y coincide visualmente con el texto original y OCR en Android y Windows.

## Fase 4 · Dibujo sobre páginas PDF

**Estado:** pendiente.

- Añadir un modo Lápiz con color, grosor, borrador y Deshacer/Rehacer. Dibujar mediante tacto, lápiz o ratón sobre la página original, con trazos fluidos y sin activar selección ni navegación durante un trazo. Mostrar claramente cuándo está activo y cómo salir.
- Guardar los trazos en coordenadas de la página PDF, separados del archivo original, para que permanezcan alineados con zoom, desplazamiento, ajuste y rotación. Limitar memoria y frecuencia de guardado en documentos largos; permitir eliminar trazos de la página.
- Integrar los dibujos en la lista de anotaciones y en el respaldo, con restauración y compatibilidad con datos anteriores. Al entrar al modo adaptable, conservar los dibujos para la página original y ofrecer volver a ella para verlos o editarlos.

**Criterio de aceptación.** Se puede dibujar, borrar, deshacer y rehacer en Android y Windows. Los trazos se mantienen sobre el mismo lugar al girar, ampliar, salir y reabrir; se recuperan del respaldo y nunca alteran el PDF fuente.

## Fase 5 · Fuentes, navegación e interfaz de anotación

**Estado:** pendiente.

- Cambiar el selector de fuente de PDF adaptable y EPUB ajustable por un desplegable con las familias disponibles y una sola muestra de texto. La muestra cambia al recorrer opciones; Aplicar confirma la elegida y Cancelar conserva la anterior y la posición de lectura. Indicar visualmente y mediante accesibilidad la opción activa.
- Quitar la barra «Avance» **dentro del capítulo EPUB ajustable**, ya que el desplazamiento lateral del contenido cumple esa función. Mantener el porcentaje y la posición guardada calculados desde el desplazamiento, así como la barra para elegir capítulo. Conservar la barra de páginas del PDF y la navegación por unidades del EPUB fijo.
- Rediseñar búsqueda, OCR, selección, resaltado, dibujo, notas y opciones con el lenguaje visual actual: cabecera compacta, prioridad al contenido, controles táctiles, área segura y paneles que no cubran el pasaje ni el indicador. Crear iconos SVG a partir del estilo de los recursos existentes para las acciones que sigan siendo inequívocas; mantener etiquetas o ayuda contextual para Lápiz, Resaltar, OCR y acciones ambiguas.

**Criterio de aceptación.** La muestra única permite comparar fuentes sin varias líneas repetidas; el cambio no pierde el pasaje. EPUB ajustable conserva avance y restauración sin la segunda barra. Las herramientas nuevas se entienden y se usan en pantalla estrecha, horizontal, con ratón, teclado y lector de pantalla.

## Fase 6 · Diálogos y recursos del sistema

**Estado:** pendiente.

- Inventariar cuadros de confirmación, menús de acciones, selector de idioma OCR, compartir, selección nativa de texto, elección de archivos, permisos y avisos en Android y Windows. Unificar los diálogos que pertenecen a la app con sus colores, tipografía, bordes, iconos y estados de foco, y reutilizar componentes en biblioteca y lectores.
- Para ventanas cuyo aspecto controla el sistema operativo, aplicar el tema oscuro y color de acento cuando la plataforma lo permita. Mantener el selector de archivos, permisos, hoja de compartir y ayudas de accesibilidad nativos; acompañarlos con una entrada o resultado dentro de la app cuando su aspecto no pueda personalizarse.
- Comprobar contraste, tamaño táctil, teclado, foco, lectores de pantalla, cancelación y regreso al lector sin perder selección o progreso. Evitar dos menús de selección superpuestos entre Android, WebView y la app.

**Criterio de aceptación.** Los diálogos propios mantienen la apariencia de Nebula Reader y las ventanas obligatorias del sistema se presentan con el tema permitido por Android o Windows. Cancelar o completar cada flujo devuelve al lector sin estados colgados ni pérdida del pasaje.

## Validación y cierre

- Completar cada fase con pruebas de la lógica susceptible de regresión: orden de texto e imágenes, OCR y caché, coordenadas, resaltados, navegación, precedencia de preferencias y compatibilidad de respaldos.
- Compilar Android y Windows y verificar con EPUB ajustable y fijo; PDF con texto e imágenes en color, columnas, páginas escaneadas en español e inglés y muchas páginas. Comparar el modo adaptable y los resultados OCR con la página original.
- Revisar zoom, giro, tema nocturno, gestos, ratón/teclado, cambios de fuente, interrupción y reapertura. Confirmar que los documentos originales permanecen intactos.
- Marcar cada fase como completada solo tras cumplir su criterio de aceptación, anotando aquí las pruebas realizadas y las limitaciones observadas.
