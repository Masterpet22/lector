# Plan de desarrollo · lectura PDF y EPUB

**Estado general:** fases 1 y 2 completadas el 3 de diciembre de 2026 y fases 3 y 4 completadas el 4 de diciembre de 2026; fases 5 y 6 pendientes. Implementar por fases en Android y Windows, con lectura local sin conexión y sin modificar los documentos originales. Orden recomendado: imágenes del PDF adaptable → OCR → herramientas de texto del PDF normal → navegación → tipografía → interfaz.

## Punto de partida

- El [PDF adaptable](NebulaReader/Views/PdfAdaptiveReaderPage.cs) ya ofrece búsqueda, selección, copia, compartir, comentarios, tema nocturno y tipografía. El [extractor](NebulaReader/Services/PdfTextExtractor.cs) obtiene imágenes y coordenadas con límites de memoria; el [HTML](NebulaReader/Services/PdfAdaptiveHtmlBuilder.cs) las ordena respecto a los bloques de texto. Las páginas sin texto muestran una representación acotada de la página completa como imagen.
- El [PDF normal](NebulaReader/Views/ReaderPage.xaml) conserva el diseño, zoom, marcadores, miniaturas y barra de páginas. Desde la fase 3 ofrece también búsqueda, selección, copia, compartir y comentarios sobre texto nativo u OCR.
- EPUB y PDF adaptable usan cabeceras y barras distintas del visor normal. «Fuente» recorre tres familias sin mostrarlas. La fuente y tamaño se guardan [por libro](NebulaReader/Models/BookReaderPreferences.cs), pero faltan valores tipográficos en los [ajustes generales](NebulaReader/Services/ReaderSettingsService.cs).
- Para el PDF normal, las funciones de texto previstas son **buscar, seleccionar, copiar, compartir y comentar**. La tipografía de la página original no cambiará porque alteraría su maquetación. El OCR local aportará texto a páginas escaneadas; si no se ejecuta o falla, la página original seguirá visible.

## Fase 1 · Imágenes en el PDF adaptable

**Estado:** completada el 3 de diciembre de 2026.

- Revisar imágenes incrustadas, máscaras, transparencia, orientación y páginas con varias imágenes. Identificar por qué se omite cada recurso, mantener límites de memoria y extraer una página a la vez.
- Ordenar texto e imágenes mediante sus coordenadas, considerando columnas, ilustraciones antes/entre/después de párrafos y recursos decorativos. Mantener color, proporción y orden de lectura; evitar imágenes duplicadas. Para gráficos relevantes que no se puedan extraer, evaluar una representación acotada de la región original y conservar siempre el acceso a «Página original».
- Probar tema nocturno, selección de texto y documentos largos con imágenes. Las páginas sin capa de texto entran también en el modo adaptable y muestran sus imágenes; «Página original» permanece disponible. Solo se vuelve automáticamente a la vista original si no se puede mostrar ninguna imagen.

**Criterio de aceptación.** Un PDF con texto e ilustraciones en color muestra las ilustraciones en el lugar correcto en Android y Windows. Un PDF compuesto solo por imágenes también entra en el modo adaptable y muestra la imagen correspondiente a cada página. Una imagen no compatible no oculta el texto ni bloquea la página original; el consumo de memoria permanece acotado al avanzar por muchas páginas.

**Implementación y verificación.** Se admiten JPEG incrustados además de PNG y se conserva la transparencia de máscaras decodificables. El texto se separa por líneas cuando una ilustración queda entre ellas; las imágenes se insertan por coordenadas y columna, sin repetir una misma colocación. En páginas con texto se limitan a 16 imágenes, 8 MB de datos por página, 3 MB por imagen y 8 millones de píxeles por imagen. En páginas sin texto, una representación nativa de toda la página, limitada a 1600 píxeles en su dimensión mayor, conserva las imágenes y su disposición aunque superen los límites del extractor. Los recursos no decodificables se omiten sin perder texto y «Página original» sigue disponible. Las pruebas automatizadas cubren JPEG, color, orden, columnas, duplicados, límites, tema nocturno y página escaneada. La compilación Windows terminó sin advertencias y la variante Android de pruebas se verificó en un teléfono con imagen en color, tema nocturno y navegación hacia una página compuesta solo por imágenes sin salir del modo adaptable. La inspección visual de Windows queda pendiente porque la herramienta de control de la interfaz no pudo iniciarse.

## Fase 2 · OCR local para páginas escaneadas

**Estado:** completada el 3 de diciembre de 2026.

- Evaluar y elegir un motor OCR que funcione **sin conexión** en Android desde API 24 y en Windows. Comparar licencia, tamaño de la app y de los modelos, precisión en español e inglés, acentos, tiempos y memoria. Definir cómo se distribuyen los idiomas y una alternativa clara si un modelo no está disponible.
- Detectar páginas sin capa de texto o con texto insuficiente sin repetir OCR sobre páginas que ya tienen texto válido. Ofrecer «Reconocer texto» para la página actual y, opcionalmente, para el documento con progreso y cancelación. Procesar páginas de una en una fuera del hilo de interfaz y limitar resolución, memoria y trabajo simultáneo.
- Convertir las palabras y líneas reconocidas en texto ordenado y rectángulos de coordenadas PDF. Corregir orientación de la página y contemplar columnas; conservar la confianza de reconocimiento para evitar resaltados o anclajes engañosos. Integrar el resultado con el PDF adaptable sin duplicar como ilustración la imagen completa de la página escaneada.
- Guardar los resultados derivados en una caché privada y acotada, identificada por documento, página, idioma y versión del OCR. Invalidarla si cambia el archivo o el modelo. No modificar el PDF original ni incluir la caché reconstruible en el respaldo; los comentarios creados sobre texto OCR sí se respaldan con sus anclajes.
- Mantener las imágenes visibles en el modo adaptable y «Página original» como salida inmediata cuando el OCR no encuentre texto, se cancele o falle. Mostrar al usuario el estado y las limitaciones del resultado reconocido.

**Criterio de aceptación.** Sin Internet, una página escaneada en español y otra en inglés producen texto legible y seleccionable en Android y Windows; búsqueda, copia y navegación llegan al mismo pasaje. Los resaltados coinciden con la página original incluso tras giro y zoom. Un documento largo puede cancelarse sin bloquear la interfaz y no se vuelve a reconocer una página cuyo resultado válido esté en caché.

**Implementación y verificación.** Android utiliza [ML Kit Text Recognition v2 con el modelo latino incluido](https://developers.google.com/ml-kit/vision/text-recognition/v2/android), disponible desde API 23 y sin descarga al reconocer; el modelo aumenta la app aproximadamente 4 MB por arquitectura. El [enlace .NET](https://www.nuget.org/packages/Xamarin.Google.MLKit.TextRecognition) es MIT y la biblioteca Java se rige por los términos de ML Kit. Windows usa `Windows.Media.Ocr` y los paquetes OCR de idioma instalados; si falta el idioma elegido, se informa cómo instalarlo o elegir otro. Las páginas sin texto suficiente se reconocen de una en una, con imagen de hasta 1800 píxeles, progreso y cancelación. Las líneas y palabras guardan coordenadas PDF; las columnas claramente separadas se leen en orden, y el resaltado en la página original usa la misma transformación de zoom y desplazamiento del visor. Los motores usados no entregan una confianza comparable para cada palabra: no se inventa una puntuación y se advierte que el texto puede contener errores. Si no se obtiene texto, permanece la imagen y siempre está disponible «Página original»; cuando el OCR encuentra solo unas pocas palabras sobre una portada ilustrada, conserva la imagen completa antes de la transcripción. Los escaneos de texto extenso reemplazan la imagen completa con texto adaptable para no duplicar toda la página. Los resultados se guardan en caché privada de 32 MB, por SHA-256 del archivo, página, idioma y versión del OCR; el cambio a `pdf-ocr-v2` invalida resultados anteriores y los respaldos no incluyen esta caché. Los comentarios sí conservan sus anclajes PDF en la base de datos respaldada.

**Pruebas.** Pasan 191 pruebas automatizadas; Android y Windows compilan sin advertencias. En el teléfono, sin Wi-Fi ni datos, se reconocieron páginas escaneadas en español e inglés; la búsqueda sin acento de «capítulo» y la búsqueda inglesa llegaron al pasaje. Se verificó visualmente el resaltado sobre la página original en vertical, con zoom, desplazamiento y giro horizontal. Un OCR de 40 páginas se canceló tras 34 sin bloquear los controles. La caché anterior dejó de ofrecer texto al instalar la versión nueva; la caché `pdf-ocr-v2` volvió a mostrar una página reconocida al salir y entrar sin repetir OCR. Se corrigió y comprobó el regreso inmediato desde un resultado de búsqueda de la página 4 mientras el lector original estaba en la 3: se abre la página 4 con el resaltado correcto. El botón Atrás también conserva la página 5 elegida en el modo adaptable. En Windows, se ejecutó el motor local con `es-MX` y `en-US` sobre ambas páginas de prueba y se obtuvieron líneas legibles; una muestra inglesa con letra diminuta mostró errores, como límite de precisión. Con el PDF «El Señor de los Anillos» abierto en la app Windows, el OCR español reconoció el título de la portada, la búsqueda de «TOLKIEN» abrió la coincidencia y «Página original» resaltó la palabra sobre la imagen. Se corrigió además la pérdida de portadas tras OCR: si hay poco texto reconocido, la ilustración se muestra antes de la transcripción; se verificó visualmente al reabrir la página desde la caché.

## Fase 3 · Funciones de texto en el PDF normal

**Estado:** completada el 4 de diciembre de 2026.

- Reutilizar la búsqueda local incremental sobre la capa de texto PDF y los resultados OCR disponibles para mostrar contexto y saltar a coincidencias resaltadas en la página original, con cancelación y límite de resultados. Permitir iniciar OCR de las páginas aún no reconocidas cuando una búsqueda deba abarcar un PDF escaneado.
- Alinear una capa de texto seleccionable con las coordenadas PDF mientras se ajusta, amplía, desplaza o gira la página. Permitir pulsación y tiradores en Android, ratón y teclado en Windows, sin interferir con los gestos de página cuando no hay selección.
- Ofrecer Copiar, Compartir texto y Comentar con el fragmento exacto. Reutilizar los comentarios existentes y mostrar sus resaltados en el PDF normal.
- Si una página carece de capa de texto y de OCR, ofrecer «Reconocer texto» y mantener zoom, marcadores y lectura visual. No aplicar cambios de fuente a la página original.

**Criterio de aceptación.** Se puede buscar, seleccionar varias líneas, copiar, compartir y comentar directamente en un PDF con capa de texto o con OCR completado. Coincidencias y comentarios permanecen alineados tras zoom, giro y desplazamiento. Un PDF escaneado sigue siendo legible antes y después de reconocer su texto.

**Implementación y verificación.** La página normal extrae palabras y rectángulos en coordenadas PDF y reutiliza los resultados OCR en caché. La búsqueda local recorre una página a la vez, presenta contexto y progreso, admite cancelación y limita los resultados a 200; «OCR documento» permite reconocer páginas escaneadas pendientes. La selección por arrastre y tiradores en Android, y por ratón o teclado en Windows, usa la misma transformación que dibuja la página. Copiar, Compartir y Comentar usan el fragmento seleccionado; los comentarios se guardan con su anclaje y se resaltan en la página original. Si falta texto se ofrece «Reconocer texto» sin ocultar la imagen ni alterar la fuente del PDF. La barra de herramientas y los paneles de búsqueda y notas quedan por delante de las barras de navegación.

**Pruebas.** Pasan 193 pruebas automatizadas. La aplicación compiló para Windows y Android ARM64; la compilación Android terminó sin advertencias y la de Windows solo mostró la advertencia NU1801 por no poder consultar nuget.org. En Windows, con «El Señor de los Anillos», la búsqueda incremental encontró y resaltó «Mordor»; la selección de varias líneas quedó alineada, se verificó el texto copiado al pegarlo, se abrió el panel Compartir y se guardó, visualizó y eliminó un comentario de prueba. En el teléfono, la variante de pruebas reconoció el PDF escaneado en español: se buscó «capitulo», se seleccionaron dos líneas, se copió su texto y se guardó y eliminó un comentario con resaltado. Tras el ajuste final de capas, se reinstaló la APK de pruebas y se comprobó otra vez la legibilidad del escaneo, la selección de dos líneas y la barra de herramientas.

## Fase 4 · Barra para navegar en PDF adaptable y EPUB

**Estado:** completada el 4 de diciembre de 2026.

- Adaptar la barra del visor normal al PDF adaptable: rango de 1 al total de páginas, vista previa del número durante el arrastre y salto al soltar. Sincronizar con Anterior/Siguiente, búsqueda, marcadores, comentarios y retorno a «Página original».
- Añadir al EPUB ajustable navegación por capítulo y avance dentro del capítulo, mostrando título y porcentaje. No presentar capítulos como páginas fijas: su paginación cambia con la tipografía. En EPUB fijo, navegar por las unidades del orden de lectura y conservar el zoom.
- Evitar recargas por cada movimiento de la barra, cancelar saltos anteriores y guardar el pasaje al cerrar. Considerar pantalla estrecha, orientación horizontal y teclado.

**Criterio de aceptación.** La barra permite llegar al principio, a un punto intermedio y al final; indicador y contenido coinciden. Al reabrir se recupera el pasaje y un documento grande responde durante el arrastre.

**Implementación y verificación.** El PDF adaptable muestra una barra del 1 al total de páginas con vista previa del número; al soltar el control se extrae solo la página elegida. Los saltos anteriores se cancelan y la barra se sincroniza con Anterior/Siguiente, búsqueda, marcadores, comentarios y el regreso a la página original. En EPUB ajustable hay una barra para unidades del índice y otra para el porcentaje dentro del capítulo, con título y porcentaje visibles; el cambio de porcentaje desplaza el WebView sin reconstruir el capítulo. En EPUB fijo se muestra solo la barra de unidades y se conserva el zoom existente. Los saltos de teclado se agrupan con una breve espera y el pasaje se guarda al salir. En Windows, el PDF de 1304 páginas llegó al inicio, a la mitad y al final con indicador y contenido concordantes; el EPUB ajustable llegó al 49 % y recuperó el mismo pasaje al reabrir, y la barra cambió a la unidad fija. En Android, la variante de pruebas `app.nebulareader.pruebas` abrió un PDF de una página con la barra desactivada y un PDF de dos páginas: la barra saltó de la página escaneada 2/2 a la página ilustrada 1/2. En el EPUB de prueba, el avance llegó al 50 % y la barra de unidades abrió la página fija 2/2; los controles quedaron visibles en pantalla vertical. Pasan 193 pruebas automatizadas. Windows y Android ARM64 compilaron; Android terminó con 0 advertencias y 0 errores, y Windows solo mostró NU1801 al consultar nuget.org sin conexión.

## Fase 5 · Lista de fuentes y valores generales

**Estado:** pendiente.

- Hacer que «Fuente» abra una lista accesible con nombre y muestra renderizada en cada familia. Señalar la fuente activa y aplicarla al tocarla. Definir fuentes integradas o equivalencias fiables en Android y Windows, con alternativa visible si alguna falta.
- Añadir en Configuración fuente y tamaño iniciales para PDF adaptable y EPUB ajustable, con vista previa y restablecimiento. Un libro nuevo hereda esos valores; el cambio dentro de un libro se guarda como excepción. «Restablecer este libro» adopta los valores generales actuales.
- Mantener el rango de tamaños admitido y conservar la ubicación al cambiar tipografía. El EPUB fijo y el PDF original preservan su diseño.
- Exportar e importar los nuevos valores generales en el respaldo, aceptando respaldos anteriores sin esos campos y manteniendo las excepciones por libro.

**Criterio de aceptación.** La lista permite comparar fuentes antes de elegir. Un libro nuevo hereda los ajustes generales, una excepción sobrevive al reinicio y al respaldo, y restablecer vuelve a los valores generales sin perder el pasaje.

## Fase 6 · Interfaz coherente e iconos compactos

**Estado:** pendiente.

- Rediseñar PDF adaptable y EPUB con una cabecera compacta, área de lectura prioritaria, navegación y panel de opciones similares al visor PDF/CBR/CBZ. Reutilizar colores, espaciado, tamaños táctiles, pantalla completa y áreas seguras; mantener accesibles las acciones secundarias.
- Crear iconos SVG del estilo existente para acciones frecuentes donde ahorren espacio: volver, buscar, índice/notas, marcador, noche, tamaño de letra, anterior/siguiente, restablecer y página original. Mantener texto o ayuda contextual cuando un icono pueda resultar ambiguo; «Fuente» debe seguir siendo reconocible.
- Dar a cada icono nombre accesible, estado y contraste adecuados. Verificar táctil, ratón, teclado, lector de pantalla y orientación horizontal. La barra de selección debe mantener claras Copiar, Compartir texto y Comentar.
- Compartir componentes visuales entre EPUB y PDF adaptable sin confundir capítulos con páginas ni alterar el EPUB de diseño fijo.

**Criterio de aceptación.** Las vistas se reconocen como parte del mismo lector y dejan más espacio al contenido sin perder funciones. Los paneles no tapan el fragmento seleccionado ni el indicador; todas las acciones son comprensibles y utilizables en Android y Windows.

## Validación y cierre

- Completar cada fase con pruebas de la lógica susceptible de regresión: orden de texto e imágenes, OCR y caché, coordenadas, resaltados, navegación, precedencia de preferencias y compatibilidad de respaldos.
- Compilar Android y Windows y verificar con EPUB ajustable y fijo; PDF con texto e imágenes en color, columnas, páginas escaneadas en español e inglés y muchas páginas. Comparar el modo adaptable y los resultados OCR con la página original.
- Revisar zoom, giro, tema nocturno, gestos, ratón/teclado, cambios de fuente, interrupción y reapertura. Confirmar que los documentos originales permanecen intactos.
- Marcar cada fase como completada solo tras cumplir su criterio de aceptación, anotando aquí las pruebas realizadas y las limitaciones observadas.
