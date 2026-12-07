# Reglas de diseño · Identidad visual e iconografía (Nebula Reader)

Estas reglas definen el lenguaje visual **Nebula Dark Neon** de **Nebula Reader** en Android y Windows. Todo componente, pantalla, diálogo o ícono nuevo debe seguir este documento para mantener coherencia absoluta con la interfaz existente. Complementa a `REGLAS_DE_DESARROLLO.md` y `REGLAS_DE_COMPILACION.md`.

---

## 1. Principios de la temática visual

- **Tema oscuro permanente (`AppTheme.Dark`):** toda la interfaz descansa sobre un lienzo índigo casi negro (`#08070E`) con superficies elevadas progresivas (`Surface1` → `Surface2` → `Surface3`) y bordes finos de `1 dp`. Nunca mezclar controles blancos o tema claro del sistema.
- **Acento único morado neón con moderación:** el morado neón (`#B026FF` / `#D884FF` / `#7C3AED`) guía la atención hacia la acción principal, encabezados cortos (*eyebrows*), estados activos, foco y detalles mínimos en íconos. No introducir otros colores llamativos (azul, verde chillón, naranja) salvo la paleta destructiva/error oficial o los colores propios de resaltado/dibujo dentro del documento.
- **Lectura sin ruido visual:** en los lectores (`ReaderPage`, `EpubReaderPage`, `PdfAdaptiveReaderPage`), los controles flotan sobre el contenido con fondo translúcido (`HudOverlay`) y se ocultan automáticamente o al tocar fuera.
- **Usar siempre tokens de recursos:** en XAML referenciar `{StaticResource ...}` de `NebulaReader/Resources/Styles/Colors.xaml` y `Styles.xaml` en lugar de escribir colores sueltos; si se añade un token nuevo, mantener sincronizado `Platforms/Android/Resources/values/colors.xml`.

---

## 2. Paleta de colores oficial

### Superficies y estructura (`Resources/Styles/Colors.xaml`)
| Token | Hex | Uso obligatorio |
| --- | --- | --- |
| `BgCanvas` | `#08070E` | Fondo principal de páginas, barras transparentes de Android y ventana de Windows |
| `Surface1` | `#12101E` | Paneles de sección (`SectionPanel`), tarjetas de biblioteca (`DocumentCard`), tarjetas de `NebulaDialog` y barras de navegación |
| `Surface2` | `#1C1830` | Botones secundarios, campos de entrada/selectores, insignias y filas interactivas |
| `Surface3` | `#272142` | Estado *hover* / *focused* / elemento seleccionado o pista inactiva de `Slider` |
| `HudOverlay` | `#E60D0B18` | Barras HUD translúcidas y controles flotantes sobre los lectores |
| `Backdrop` (diálogos) | `#D908070E` | Fondo atenuado detrás de `NebulaDialog` (`#6608070E` para paneles laterales como *Opciones de lectura*) |

### Acentos, bordes y texto
| Token | Hex | Uso obligatorio |
| --- | --- | --- |
| `NeonPurple` / `Primary` | `#B026FF` | Botón primario (`PrimaryNeonButton`), progreso, `Switch` activo y pista activa de `Slider` |
| `NeonPurpleBright` | `#D884FF` | *Eyebrows*, micro-acento de íconos SVG, bordes de foco/hover y `ThumbColor` de `Slider` |
| `NeonPurpleDeep` | `#7C3AED` | Pestaña/sección activa, estado presionado y hover de `HudButton` |
| `SubtleBorder` | `#2A2346` | Borde estándar de `1 dp` para paneles, tarjetas, botones y separadores (`BoxView`) |
| `NeonBorder` | `#9D4EDD` | Borde destacado de `NebulaDialog` (`1.5 dp`) y tarjetas seleccionadas |
| `TextPrimary` | `#F5F3FF` | Títulos, etiquetas principales y trazo base de todos los íconos `nebula_*.svg` |
| `TextSecondary` | `#A99FC8` (`#C8BFE6` en diálogos) | Descripciones, subtítulos y texto explicativo |
| `TextMuted` | `#978BB8` | Notas auxiliares, fechas secundarias, *placeholders* y controles deshabilitados |

### Acciones destructivas y errores (`NebulaDialog`)
| Rol | Hex | Uso |
| --- | --- | --- |
| Fondo destructivo / hover | `#2E1424` / `#421931` | Botones/opciones de *Quitar*, *Eliminar* o *Borrar* |
| Borde / acento destructivo | `#9F1239` / `#FB7185` | Contorno e indicador visual de riesgo |
| Texto destructivo / error | `#FFE4E6` / `#FDA4AF` | Texto sobre botones destructivos y mensajes de validación |

---

## 3. Tipografía y jerarquía

Usar exclusivamente las fuentes registradas en `MauiProgram.cs` (**`OpenSansRegular`** y **`OpenSansSemibold`**) para la interfaz de la app (las fuentes de lectura del libro son independientes):

| Estilo / Rol | Fuente | Tamaño | Color y detalles |
| --- | --- | --- | --- |
| `EyebrowLabel` | `OpenSansSemibold` | `11`–`12` | Mayúsculas, `CharacterSpacing="1.4"` a `"2"`, `NeonPurpleBright` |
| `SectionTitleLabel` | `OpenSansSemibold` | `22`–`26` | `TextPrimary`, títulos de pantalla |
| Título de diálogo / panel | `OpenSansSemibold` (Bold) | `18` | `TextPrimary`, `LineBreakMode="WordWrap"` |
| Subtítulo / cabecera de tarjeta | `OpenSansSemibold` | `14` | `TextPrimary` |
| Cuerpo estándar (`Label`) | `OpenSansRegular` | `14` | `TextPrimary`, `LineBreakMode="WordWrap"` en textos dinámicos |
| Texto descriptivo (`FilterCaption`) | `OpenSansRegular` | `13` | `TextSecondary` |
| Nota / metadato auxiliar | `OpenSansRegular` | `11`–`12` | `TextMuted` |

---

## 4. Componentes, radios y estados interactivos (`Styles.xaml`)

Reutilizar siempre los estilos existentes antes de crear estilos nuevos:

| Componente / Estilo | Fondo | Borde | Radio (`CornerRadius` / `RoundRectangle`) | Tamaño mínimo |
| --- | --- | --- | --- | --- |
| `SectionPanel` | `Surface1` | `SubtleBorder` (`1`) | `16` (`20` en bloques de Configuración) | — |
| `DocumentCard` | `Surface1` | `SubtleBorder` (`1`) | `20` | — |
| `Button` (secundario) | `Surface2` | `SubtleBorder` (`1`) | `14` | `44 × 44` (`48` en controles principales Android) |
| `PrimaryNeonButton` | `NeonPurple` | `NeonPurpleBright` (`1`) | `14` + sombra neón suave (`Opacity="0.22"`) | `44 × 44` |
| `HudButton` | `Surface2` | `SubtleBorder` (`1`) | `12` | `44 × 44` |
| `NebulaIconButton` | `Surface2` | `SubtleBorder` (`1`) | `14` (`Padding="10"`) | `48 × 48` |
| `NebulaPrimaryIconButton` | `NeonPurple` | `NeonPurpleBright` (`1`) | `14` (`Padding="10"`) | `48 × 48` |
| `ReaderIconChip` | `Surface2` | `SubtleBorder` (`1`) | `12` (`Padding="12,8"`) | Alto `40` |
| Insignias / chips compactos | `Surface2` | `SubtleBorder` (`1`) | `12` (`Padding="10,4"`) | — |
| Tarjeta de `NebulaDialog` | `Surface1` | `NeonBorder` (`1.5`) | `20` + sombra neón (`Radius=24`, `Opacity=0.32`) | Ancho máx. `520` |

### Reglas de estados e interacción
- **Botones con texto e ícono:** usar `ContentLayout="Left,8"` (o `Left,6` en HUD compacto). En Android se conserva el mapper `ZeroVerticalInset` de `MauiProgram.cs` para evitar texto recortado en `MaterialButton`.
- **Estados visibles obligatorios:** todo control interactivo debe mantener respuesta clara en `Normal`, `PointerOver` (Windows), `Focused` (borde `2 dp` en `NeonPurpleBright` o `White` para navegación con teclado/D-pad) y `Disabled` (`TextMuted` sobre `Surface1`/`Surface2`).
- **Diálogos siempre con `NebulaDialog`:** prohibido introducir `DisplayAlert`, `DisplayActionSheet` o `DisplayPrompt` nativos como experiencia principal; usar `NebulaDialog.ShowAlertAsync`, `ShowConfirmAsync`, `ShowActionSheetAsync` o `ShowPromptAsync`, garantizando cierre al tocar fuera, con `Escape` (Windows) y botón `Atrás` (Android), respetando áreas seguras y teclado (`SafeAreaLayoutMath`).

---

## 5. Reglas obligatorias para crear íconos (`nebula_*.svg`)

Todos los íconos de interfaz de Nebula Reader siguen un diseño vectorial minimalista de línea limpia con micro-acento neón.

### Especificación técnica del SVG
1. **Ubicación y nomenclatura:**
   - Guardar en `NebulaReader/Resources/Images/` con el prefijo **`nebula_`** y nombre descriptivo en minúsculas y `snake_case` (p. ej. `nebula_shield_check.svg`).
   - En `NebulaReader.csproj`, la regla `<MauiImage Update="Resources\Images\nebula_*.svg" BaseSize="24,24" />` aplica automáticamente a todo `nebula_*.svg`; **en XAML y C# siempre se referencia con extensión `.png`** (p. ej. `ImageSource="nebula_lock.png"`).
   - Antes de crear un ícono nuevo, revisar la lista existente en `NebulaReader/Resources/Images/` para reutilizarlo y evitar duplicados.
2. **Atributos raíz exactos:**
   ```xml
   <svg xmlns="http://www.w3.org/2000/svg" width="32" height="32" viewBox="0 0 32 32" fill="none" stroke="#F5F3FF" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round">
     <!-- Trazo principal en #F5F3FF dentro del área segura (margen ~3–5 px respecto a 0..32) -->
     <!-- Opcional: 1 detalle focal sutil en #D884FF (stroke="#D884FF" o fill="#D884FF") -->
   </svg>
   ```
3. **Reglas estéticas del ícono:**
   - **Lienzo:** exactamente `32 × 32` (`viewBox="0 0 32 32"`), dejando margen interior de `3` a `5` unidades para que el ícono respire y no se recorte al rasterizarse a `24 × 24`.
   - **Estilo de trazo:** siempre contorno geométrico limpio (`fill="none"`, `stroke="#F5F3FF"`, `stroke-width="2.1"`, `stroke-linecap="round"`, `stroke-linejoin="round"`).
   - **Micro-acento Nebula (`#D884FF`):** incluir como máximo **un detalle secundario** en `#D884FF` (un punto central, anillo interior, chispa/estrella o líneas internas, como en `nebula_lock.svg`, `nebula_settings.svg`, `nebula_add.svg` y `nebula_trash.svg`). Si el símbolo es puramente direccional o minimalista (`nebula_refresh.svg`, `nebula_back.svg`, `nebula_close.svg`), puede ir 100 % en `#F5F3FF`.
   - **Acciones destructivas:** el ícono SVG **mantiene** `#F5F3FF` + `#D884FF` (como `nebula_trash.svg`); el carácter destructivo lo comunica el contenedor/botón (`#2E1424` / `#9F1239`), no pintando el SVG de rojo chillón.
4. **Prohibiciones en iconografía:**
   - **Prohibido usar emojis Unicode** (`🔒`, `⚙️`, `🔍`, `❌`) como íconos de botones o cabeceras de UI.
   - **Prohibido** usar íconos sólidos rellenos pesados, degradados complejos, sombras internas en el SVG, múltiples colores ajenos a la paleta o `stroke-width` inconsistentes.
   - **Prohibido** incrustar texto legible dentro de un SVG de `24 × 24` que pierda nitidez en pantallas pequeñas.

---

## 6. Accesibilidad, tactilidad y diseño adaptable

- **Objetivos táctiles:** mínimo `44 × 44 dp` en controles generales y **`48 × 48 dp`** en botones de ícono, filas con `Switch`/`Picker` y acciones principales en Android.
- **Accesibilidad obligatoria:** todo botón que muestre solo ícono (y todo `Switch`, `Slider`, `Picker` o `Entry`) debe definir `SemanticProperties.Description` en español claro.
- **Responsividad Android y Windows:**
  - En pantallas de configuración y gestión, limitar el ancho máximo del contenido centrado (`WidthRequest <= 680`) y adaptar `Padding` en pantallas compactas (`width < 480 || height < 500`).
  - Usar siempre `LineBreakMode="WordWrap"` en textos explicativos y `TailTruncation`/`MiddleTruncation` con `MaxLines="1"` en títulos de barra superior o rutas largas para impedir recortes horizontales.
  - En Android, respetar siempre `SafeAreaEdges` (`SafeAreaRegions.Container`) o `AndroidSafeArea.Current` (vertical, horizontal, muesca y barra de gestos/3 botones) sobre barras transparentes.

---

## 7. Checklist visual rápida antes de terminar cualquier cambio de UI

- [ ] Todos los colores provienen de `Colors.xaml` / `Styles.xaml` (sin colores claros ni acentos fuera de la paleta Nebula).
- [ ] Todos los diálogos usan `NebulaDialog` (sin alertas nativas del SO) y cierran limpiamente al tocar fuera, con `Escape` y botón `Atrás`.
- [ ] Todo ícono nuevo sigue el patrón `nebula_*.svg` (`viewBox="0 0 32 32"`, `stroke="#F5F3FF"`, `stroke-width="2.1"`, bordes redondeados y a lo sumo 1 micro-acento `#D884FF`) y se referencia como `.png`.
- [ ] Todos los controles táctiles cumplen `44`–`48 dp`, `SemanticProperties.Description`, estados de foco/hover y ajuste limpio en móvil vertical, horizontal y Windows.
