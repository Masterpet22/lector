# Plan de desarrollo de Nebula Reader

## EPUB, herramientas de texto y selección en la biblioteca

**Estado:** planificado al 30 de noviembre de 2026. Alcance inicial en Android y Windows, con lectura local sin conexión.

### Punto de partida

- **EPUB:** el modelo y la lista de extensiones admiten CBZ, CBR y PDF. Añadir EPUB requiere integrarlo tanto en la biblioteca como en el lector. [Formatos](NebulaReader/Models/BookFormat.cs) · [Extensiones](NebulaReader/Services/DocumentFileTypes.cs)
- **Biblioteca:** ya existe la selección por pulsación larga y arrastre. Durante el gesto, el código activa el desplazamiento al detectar el puntero cerca de un borde. El trabajo consiste en exigir un movimiento vertical deliberado antes de desplazar la lista. [Selección en la biblioteca](NebulaReader/Views/LibraryPage.xaml.cs)
- **PDF:** el lector representa páginas como imágenes y el filtro nocturno se aplica a la imagen entera. La búsqueda, la selección y el cambio de tipografía requieren acceso al texto del documento. [Origen PDF](NebulaReader/Services/PdfBookSource.cs) · [Visor](NebulaReader/Views/ReaderPage.xaml.cs)
- **Marcadores:** ya hay una lista de páginas marcadas. El modelo guarda el libro y el número de página, así que todavía falta guardar y recuperar comentarios ligados a un fragmento de texto. [Modelo de marcadores](NebulaReader/Models/BookBookmark.cs)

### Fase 1 · Estabilizar la selección por arrastre

- Al confirmarse la pulsación larga, fijar el desplazamiento de la biblioteca y capturar el puntero para que el gesto continúe al salir de la tarjeta inicial. Mantener el ancla y actualizar únicamente el rango seleccionado mientras el puntero se mueve por la zona central.
- Activar el desplazamiento automático solo cuando coincidan dos condiciones: un recorrido vertical deliberado hacia arriba o abajo y la entrada en la franja del borde en esa dirección. Empezar con un umbral de 24 unidades independientes de la densidad y una franja de 48 a 72, ajustables tras probar con dedo y ratón. Aumentar la velocidad gradualmente según la penetración en el borde.
- Detener el desplazamiento al volver a la zona central, soltar, recibir una cancelación o perder la captura. Revisar también que la barra de acciones múltiples conserve la posición visible al aparecer. Mantener el desplazamiento normal antes de confirmar la pulsación larga y los atajos de selección de Windows.

**Criterio de aceptación.** Un arrastre horizontal, un movimiento corto o una pulsación iniciada junto al borde mantienen la posición. Un arrastre vertical deliberado permite seleccionar tarjetas fuera de pantalla y se detiene al soltar. Verificar en lista y cuadrícula, con grupos, al invertir el sentido del gesto y al llegar al inicio o al final.

### Fase 2 · Incorporar EPUB al lector y a la biblioteca

- Registrar `.epub` y su MIME `application/epub+zip` en los puntos de entrada que correspondan. Cubrir el selector, la importación individual y por carpeta, la apertura externa en Android y las asociaciones de archivo de Windows.
- Leer el paquete del libro, el orden de lectura (`spine`), la tabla de contenido, los metadatos y la portada. Abrir capítulos y sus recursos desde el archivo local, con límites de extracción y aislamiento del contenido. Mantener desactivados los scripts del libro y el acceso automático a recursos remotos. Mostrar un mensaje claro si el EPUB tiene DRM o está dañado.
- Dar prioridad al EPUB ajustable para novelas y libros ilustrados. Añadir un modo de diseño fijo para cómics y otros EPUB maquetados antes de anunciar soporte para ese tipo. Considerar archivos de diseño mixto al probar el lector. [Especificación EPUB 3.3](https://www.w3.org/TR/epub-33/)
- Guardar el progreso y los marcadores de EPUB mediante una ubicación de contenido, por ejemplo capítulo y posición de texto, en lugar del número de página que resulta de la maquetación de la pantalla. Incluir estos datos en el respaldo.

**Criterio de aceptación.** Un EPUB ajustable se importa o se abre desde el sistema, muestra texto e imágenes en el orden correcto y recupera el mismo pasaje al reabrirse. Para EPUB fijo, comprobar que el diseño se conserva en una prueba independiente de la lectura ajustable.

### Fase 3 · Añadir acceso al texto y controles de lectura

- **PDF.** Probar un extractor local que entregue texto, orden de lectura y coordenadas por página en Android y Windows. Comparar precisión en columnas y tablas, consumo de memoria, licencia y cobertura del mínimo de Android del proyecto (API 24). El método de extracción de `PdfRenderer.Page` se introdujo en API 35 y la ruta actual en Windows usa `RenderToStreamAsync`. Confirmar una solución para ambas plataformas antes de cerrar esta fase. [Proyecto MAUI](NebulaReader/NebulaReader.csproj) · [Android PdfRenderer.Page](https://developer.android.com/reference/android/graphics/pdf/PdfRenderer.Page#getTextContents()) · [Windows PdfPage](https://learn.microsoft.com/en-us/uwp/api/windows.data.pdf.pdfpage.rendertostreamasync)
- **Modo nocturno en EPUB.** Ajustar los colores del fondo y del texto mediante estilos del lector. Mantener los colores originales de imágenes, SVG y fondos gráficos. En EPUB fijo, aplicar los cambios donde el texto y el fondo sean distinguibles.
- **Modo nocturno en PDF.** En la vista adaptable, usar la misma regla visual que en EPUB. En la vista original, aplicar el tema al fondo y al texto únicamente si el motor permite separarlos de las ilustraciones. Cuando la página sea una imagen o esa separación falle, conservar la página intacta y oscurecer el entorno del visor.
- **Tamaño y familia tipográfica.** Añadir controles con restablecimiento y preferencias por libro en EPUB ajustable y en una vista adaptable para PDF con texto extraíble. Mantener el pasaje al cambiar tipografía. Conservar el diseño y ofrecer zoom en las vistas de página fija. Permitir volver de la vista adaptable de PDF a la página original correspondiente.

**Criterio de aceptación.** En un EPUB y un PDF que combinen texto con imágenes en color, el tema nocturno modifica texto y fondo donde son separables sin alterar las imágenes. Los cambios tipográficos son visibles en la vista adaptable y conservan el pasaje al reabrir. Un PDF escaneado sin capa de texto sigue siendo legible como documento de páginas.

### Fase 4 · Buscar, seleccionar y compartir texto

- Añadir «Buscar en el documento» con resultados por capítulo o página, fragmento de contexto y navegación a la coincidencia resaltada. Extraer e indexar de forma incremental fuera de la interfaz, cancelar consultas anteriores y acotar la memoria para documentos grandes. Probar mayúsculas, tildes, resultados múltiples y ausencia de coincidencias.
- Permitir seleccionar palabras y rangos de varias líneas con pulsación y tiradores en Android, o con ratón y teclado en Windows. En PDF, alinear la selección con el texto de la página al hacer zoom, girar o desplazar. Mientras se ajusta un rango, dar prioridad a la selección frente al gesto de cambio de página.
- Añadir «Compartir texto» al menú de selección, junto con «Copiar». Invocar el sistema de compartir con el fragmento exacto tras una acción del usuario. Si el sistema no ofrece un destino, mantener disponible la copia al portapapeles. Indicar cuándo una página carece de texto seleccionable.

**Criterio de aceptación.** En ambas plataformas se puede buscar un término, saltar al resultado, seleccionar varias líneas y compartir exactamente ese fragmento. La misma acción funciona en EPUB con texto accesible y en PDF con capa de texto. Buscar en un documento grande mantiene la interfaz operativa y permite cancelar.

### Fase 5 · Guardar comentarios sobre fragmentos

- Añadir «Comentar» al menú de selección. Guardar la cita, el comentario y un anclaje estable en SQLite. Para EPUB, usar capítulo, rango y contexto textual. Para PDF, usar página, coordenadas en el espacio de la página y cita. Permitir varias anotaciones en la misma página o capítulo.
- Reutilizar el panel de navegación con una pestaña «Comentarios». Cada entrada muestra la cita resaltada, el comentario y su ubicación. Al tocarla se abre el pasaje con el resaltado visible. Incluir edición y eliminación, y mostrar la cita guardada si un cambio en el archivo impide localizar el anclaje con confianza.
- Extender el respaldo para exportar y restaurar comentarios y anclajes. Verificar que los respaldos anteriores y los marcadores por página sigan funcionando. Guardar las anotaciones en los datos de la app y conservar el documento original intacto.

**Criterio de aceptación.** Crear dos comentarios en la misma página o capítulo, cerrar y reabrir, cambiar tipografía o zoom y volver a cada fragmento desde la lista. Editar y borrar una anotación y comprobar que exportar e importar conserva las demás junto con los marcadores existentes.

### Validación y entregas

- La fase 1 puede salir en una actualización independiente. Después, entregar EPUB básico y el soporte de diseño fijo según sus respectivas pruebas. La fase 3 establece la base técnica para búsqueda y selección, y la fase 5 depende de la selección y de sus anclajes.
- Ejecutar la validación en Android en una versión anterior a API 35 y en otra con API 35 o superior, y en Windows con ratón y teclado. Usar EPUB de texto, ilustrado y de diseño fijo, además de PDF simple, multicolumna, escaneado y con imágenes. Incluir documentos grandes, archivos dañados, reapertura y respaldo. Comprobar que CBZ y CBR conservan la navegación, los filtros y los marcadores existentes.
- **Mejora opcional posterior.** Añadir OCR bajo demanda para PDFs escaneados. Validar primero precisión y consumo en Android modesto. Si el resultado es suficiente, reutilizarlo para búsqueda, selección y comentarios en esos documentos.
