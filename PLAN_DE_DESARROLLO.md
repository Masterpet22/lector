# Plan de desarrollo: simplificar los menús con íconos

## Alcance de esta propuesta

Revisión del 29 de noviembre de 2026 de las pantallas Inicio/Biblioteca, Gestión, Configuración y lector de Nebula Reader. Las ubicaciones se comprobaron en [LibraryPage.xaml](NebulaReader/Views/LibraryPage.xaml), [ManagementPage.xaml](NebulaReader/Views/ManagementPage.xaml), [SettingsPage.xaml](NebulaReader/Views/SettingsPage.xaml) y [ReaderPage.xaml](NebulaReader/Views/ReaderPage.xaml), junto con las acciones de sus menús.

**Estado:** se creó una familia de 47 SVG `nebula_*.svg` en `NebulaReader/Resources/Images/`, generada por [generate_nebula_icons.py](tools/generate_nebula_icons.py). Los botones de las cuatro pantallas ya usan estos recursos según la recomendación de cada fila: ícono solo para acciones directas y controles compactos; ícono con texto para respaldos, claves, caché y ajustes con varios estados. Las opciones de los diálogos conservan texto. Los cinco PNG antiguos de vista y dirección se sustituyeron por SVG también en Configuración. La variante oficial AAB aún no se ha compilado con este cambio.

**Criterio:** sustituir primero el texto de acciones frecuentes y visualmente inequívocas. Conservar texto donde el ícono pueda confundir dos acciones, ocultar el estado actual o restar claridad a una operación que afecta datos. En teléfonos, un ícono puede ahorrar ancho; en tabletas y Windows se puede mantener ícono con texto cuando haya espacio.

## Biblioteca e Inicio

| Botón actual | Ícono propuesto y significado visual | Uso recomendado |
| --- | --- | --- |
| **Añadir** (Inicio y cabecera de Biblioteca) | Signo **+** dentro de un círculo: abre las opciones para añadir un archivo o escanear una carpeta. | Solo ícono en la cabecera compacta. Mantener los textos «Abrir archivo» y «Escanear carpeta» dentro del menú que abre. |
| **Actualizar** | Dos flechas curvas formando un círculo: vuelve a revisar la biblioteca. | Solo ícono junto a Añadir; animarlo o desactivarlo mientras se actualiza. |
| **Gestión** | Carpeta o biblioteca con un pequeño engranaje: abre importación, respaldos y opciones de la aplicación. | Solo ícono en la cabecera compacta. No usar un engranaje aislado, reservado para Configuración. |
| **Filtrar** | Embudo: muestra u oculta los filtros de la biblioteca. | Solo ícono junto al campo de búsqueda; indicar visualmente cuando los filtros estén abiertos o activos. |
| **Limpiar filtros** | Embudo con una **×** pequeña: elimina los filtros activos. | Solo ícono junto al resumen de filtros activos; dejar el embudo normal para abrir filtros. |
| **Leer** y **Continuar** | Libro abierto con un pequeño triángulo de reproducción o flecha hacia la derecha: abre o retoma la lectura. | Solo ícono en tarjetas estrechas si el título del documento permanece visible. La acción principal debe seguir destacada. |
| **Acciones** de un libro | Tres puntos **⋯**: abre las acciones del documento. | Solo ícono; ya existe así en varias vistas. Unificar las tarjetas que aún muestran «Acciones». |
| **Abrir grupo** | Carpeta abierta con dos lomos de libros: entra en una serie o saga. | Solo ícono en tarjetas compactas si se diferencia claramente de «Leer». |
| **Editar serie** | Lápiz sobre dos libros o una carpeta: modifica los datos de la serie. | Solo ícono en tarjetas compactas; mantener la descripción accesible «Editar serie». |
| **← Volver** dentro de un grupo | Flecha hacia atrás: regresa a la colección principal. | Solo ícono en la cabecera del grupo, con un objetivo táctil amplio. |
| **Ver biblioteca** en Inicio | Estantería de libros con flecha: cambia a la colección. | Ícono con texto si aparece como única invitación para entrar a Biblioteca; el acceso inferior ya ofrece una versión compacta. |
| **Detalles** durante una importación | Hoja con líneas y lupa: abre Gestión para consultar el progreso. | Solo ícono si permanece pegado al estado de la importación. |
| **Inicio** / **Biblioteca** de la barra inferior | Casa / estantería de libros: cambia entre las dos secciones. | Candidatos a íconos, pero conservar de inicio una etiqueta corta bajo cada uno. Probar la comprensión antes de retirar ambas etiquetas. |

En selección múltiple, «Buscar metadatos» podría representarse mediante una etiqueta con lupa y «Cancelar» con una **×**. **Leídos** y **No leídos** necesitan dos estados muy diferenciados, por ejemplo libro con marca de verificación y libro vacío. «Quitar» debe conservar texto, o al menos combinarlo con un ícono de retirada y una confirmación, porque elimina documentos de la biblioteca aunque no borre los archivos originales.

## Gestión

| Botón actual | Ícono propuesto y significado visual | Uso recomendado |
| --- | --- | --- |
| **← Volver** | Flecha hacia atrás: regresa a Biblioteca. | Solo ícono en la cabecera. |
| **Configuración** | Engranaje simple: abre las preferencias. | Solo ícono si la sección «Aplicación» sigue visible; no reutilizarlo para Gestión. |
| **Pantalla completa / Modo ventana** | Cuatro esquinas que se expanden / cuatro esquinas que se contraen: alterna el espacio de pantalla. | Solo ícono con estado y descripción accesible que cambien al pulsarlo. |
| **Exportar datos** | Bandeja o archivo con flecha saliente: crea un respaldo. | Ícono con texto por ahora; importación y exportación son acciones parecidas y deben distinguirse sin esfuerzo. |
| **Importar respaldo** | La misma bandeja con flecha entrante: recupera datos desde un respaldo. | Ícono con texto por ahora, como pareja visual de Exportar. |
| **Reintentar fallidos** | Flecha circular alrededor de un signo de exclamación: repite las importaciones que fallaron. | Solo ícono si aparece junto al listado de errores y muestra su propósito al pulsar de forma prolongada. |
| **Cancelar escaneo** | Cuadrado de detener: interrumpe la importación en curso. | Solo ícono junto a la barra de progreso; conservar una descripción accesible precisa. |

## Configuración

| Botón actual | Ícono propuesto y significado visual | Uso recomendado |
| --- | --- | --- |
| **Restablecer** escala de la interfaz | Flecha circular alrededor de «100»: vuelve al tamaño predeterminado. | Solo ícono junto al porcentaje y la barra de escala. |
| **Guardar claves** | Llave con marca de verificación: guarda las claves de las fuentes de etiquetas. | Ícono con texto; el formulario tiene varias claves y la confirmación debe ser explícita. |
| **Borrar caché** | Escoba o goma sobre pequeñas miniaturas: libera las páginas y portadas guardadas. | Ícono con texto; evitar un bote de basura genérico que sugiera borrar libros. |
| **Quitar** carpeta importada | Carpeta con signo **−**: retira esa carpeta y sus documentos de la biblioteca. | Ícono con texto o confirmación muy clara; no usar una papelera que sugiera borrar los archivos originales. |
| **Volver** al final de Configuración | Flecha hacia atrás: cierra Configuración. | Solo ícono si se coloca en una cabecera fija; al final del formulario, conservar el texto. |

El botón de Windows **Registrar CBZ, CBR y PDF** debe conservar su texto: ningún ícono explica por sí solo el registro de asociaciones de archivos.

## Lector

| Botón actual | Ícono propuesto y significado visual | Uso recomendado |
| --- | --- | --- |
| **← Volver** en el HUD | Flecha hacia atrás: cierra el lector. | Solo ícono en la barra superior. |
| **Ir a página** | Hoja con número y marcador: abre la navegación por páginas. | Solo ícono en la barra superior. |
| **Opciones de lectura** | Tres deslizadores horizontales: abre ajustes de lectura. | Solo ícono en la barra superior; diferenciarlo del engranaje de Configuración general. |
| **Anterior / Siguiente** | Flechas laterales: cambia de página. | Solo íconos, respetando la dirección visual del modo manga. Mantener el número de página entre ambos. |
| **Guardar marcador / Quitar marcador** | Marcador de contorno / marcador relleno: alterna el estado de la página actual. | Solo ícono con estado visible y descripción accesible que cambie. |
| **Cerrar** opciones | **×**: oculta el panel lateral de lectura. | Solo ícono en la cabecera del panel. |
| **Bloquear lectura** | Candado cerrado: oculta los controles y bloquea la lectura. | Solo ícono si el botón para desbloquear sigue visible y reconocible; ya existe un recurso de candado en la app. |
| **Marcadores / Miniaturas** | Marcador / cuadrícula de cuatro miniaturas: cambia la vista del navegador de páginas. | Íconos en dos pestañas con selección marcada; las etiquetas pueden mantenerse en pantallas amplias. |

En «Opciones de lectura», **Vista**, **Ajuste**, **Dirección**, **Filtro**, **Rotación** y **Pantalla completa** cambian de estado al pulsarse. Se pueden acompañar de pictogramas (páginas, marco de ajuste, flechas de lectura, luna/sepia, giro con candado y esquinas), pero conviene **mantener el nombre y el valor actual**. Los SVG `nebula_layout_single`, `nebula_layout_spread`, `nebula_layout_continuous`, `nebula_direction_comic` y `nebula_direction_manga` representan los estados de Vista y Dirección tanto en Configuración como en el lector. «Restablecer ajustes de este libro» también debe conservar el texto por su alcance específico.

## Reglas para implementar y comprobar

1. Crear una sola familia de pictogramas con tamaño, trazo y colores consistentes con el tema oscuro. Evitar usar emoji o caracteres cuya forma cambie entre Android y Windows.
2. Mantener cada control táctil con un área de al menos **48 × 48 dp**. El dibujo puede ser más pequeño que el área de pulsación.
3. Dar a cada botón sin texto una `SemanticProperties.Description` con su acción completa. Actualizarla cuando cambie el estado, por ejemplo «Guardar marcador» / «Quitar marcador» y «Pantalla completa» / «Modo ventana».
4. Mostrar ayuda al mantener pulsado en Android y al pasar el puntero en Windows cuando el significado no sea inmediato. No depender solo del color para distinguir estados.
5. Probar las cabeceras, tarjetas y barras a 85 %, 100 % y 115 % de escala, en ancho de teléfono y de tableta. Confirmar que no haya recortes ni botones demasiado juntos.
6. Aplicar primero el grupo **Añadir, Actualizar, Gestión, Filtrar, Acciones y controles superiores del lector**; comparar el espacio liberado y la facilidad de uso antes de extender los íconos al resto.

Los diálogos que presentan varias acciones, como «Abrir archivo», «Escanear carpeta», «Editar metadatos», «Marcar como leído» o «Quitar de la biblioteca», deben conservar sus opciones con texto. El menú de tres puntos puede ser compacto; sus decisiones internas necesitan nombres explícitos.
