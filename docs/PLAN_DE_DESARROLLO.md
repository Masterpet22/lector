# Plan de desarrollo · Recomendaciones «Para tu próxima versión» (borde a borde Android 15+) y cierre de publicación

**Estado general:** fases 1 a 4 completadas y validadas en dispositivo físico (`10 / 2.2.0` en Prueba interna, lista para promoción a `alpha` / Producción cuando el desarrollador lo autorice; costo operativo **\$0**, sin facturación ni tarjeta).  
**Base ya completada (retirada de este plan):**
- **Google Play Integrity (7 de 7 servicios activos):** backend gratuito en Cloudflare Workers + KV (`https://nebula-play-integrity.zerickdevs.workers.dev`), SDK Android (`Xamarin.Google.Android.Play.Integrity` 1.6.0.4 + R8), motor `ES256` con gracia offline de 7 días, diálogos de remediación y sección *Seguridad e integridad* en `SettingsPage`.
- **Protección de Play Store (`7 de 7` servicios activos) y Protección automática (`1 de 1`):** verificaciones de dispositivos de la ficha de Play Store (`MEETS_DEVICE_INTEGRITY`) activadas y alineadas con cliente/backend (**247/247** pruebas `.NET`, **13/13** pruebas backend).
- **Requisitos técnicos ya conformes en v9 (`2.1.4`):** tamaño de página de memoria de **16 KB** (`Admite 16 KB`), **SDK de destino 36** (API 24+), 4 ABI (`arm64-v8a`, `armeabi-v7a`, `x86`, `x86_64`), `r8.json`, `proguard.map` y símbolos nativos.

## Alcance: recomendaciones detectadas en «Para tu próxima versión» (Play Console)

Inspección directa en Google Play Console (`test-and-release`, versión actual en pista `9 (2.1.4)`):

| # | Recomendación en Play Console | Categoría | Hallazgo técnico inicial en el repositorio |
| --- | --- | --- | --- |
| 1 | **Es posible que la pantalla de borde a borde no se muestre para todos los usuarios** | Experiencia del usuario (Android 15 / SDK 35+) | `MainActivity.OnCreate` ya invoca `EdgeToEdge.Enable(...)`, pero pasa un color opaco (`Rgb(8, 7, 14)`) en `SystemBarStyle.Dark(...)` en lugar de barras transparentes; requiere auditar inserciones (`SafeAreaEdges`, `AndroidSafeArea`, `FullScreenService`, `NebulaDialog`) en todas las vistas, muescas y orientaciones. |
| 2 | **Tu app usa APIs o parámetros obsoletos para la pantalla de borde a borde** (`LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES` en `d1.s`) | Experiencia del usuario (Android 15 / SDK 35+) | El código propio de `NebulaReader/` no declara `shortEdges` ni `LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES`; en `mapping.txt` la referencia aparece vía `androidx.activity.EdgeToEdgeApi28.adjustLayoutInDisplayCutoutMode(Window)` (API 28–29) y debe auditarse el DEX final del AAB para confirmar si existe alguna otra fuente AAR/MAUI. |

## Principios y restricciones

- **Cero regresiones visuales ni en Windows:** las correcciones de borde a borde aplican únicamente a `net10.0-android`; la compilación de Windows (`net10.0-windows10.0.19041.0`) debe mantenerse intacta con `0` advertencias y `0` errores.
- **Convivencia de canales:** toda prueba local en dispositivo físico se compila exclusivamente con `app.nebulareader.pruebas` (`--artifacts-path releases/pruebas`) según `REGLAS_DE_COMPILACION.md`, sin alterar `app.nebulareader.mobile`.
- **Lectura local sin conexión preservada:** ningún ajuste de pantalla completa, inserciones o Play Integrity debe interferir con la apertura ni el progreso de lectura de PDF, EPUB, CBZ o CBR locales.

---

## Fase 1 · Auditoría DEX/R8 del origen exacto de `LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES` y estado edge-to-edge

**Estado:** completada.

- Inspeccionar el bytecode DEX (`classes*.dex`) y los recursos combinados del AAB `2.1.5` (`ApplicationVersion = 10`) para listar **todas** las clases/recursos que referencian `LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES`, `setStatusBarColor`, `setNavigationBarColor` o `windowLayoutInDisplayCutoutMode` (confirmando exactamente el origen de `d1.s`, `androidx.activity.EdgeToEdgeApi28` y cualquier dependencia AndroidX/MAUI).
- Comprobar si existen versiones estables más recientes de `Xamarin.AndroidX.Activity.Ktx` / `Microsoft.Maui.Controls` que actualicen o eliminen el uso obsoleto en Android 15+, y comparar las dos estrategias posibles:
  1. Mantener `EdgeToEdge.Enable` con `SystemBarStyle.Dark(Color.Transparent)` + actualización de AndroidX (máxima compatibilidad oficial con el escáner de recomendación #1).
  2. Reemplazar la configuración de ventana con `WindowCompat.SetDecorFitsSystemWindows(window, false)` + `WindowInsetsControllerCompat` + `LayoutInDisplayCutoutMode.Always` en API 30–34 (evitando `EdgeToEdgeApi28` y `SHORT_EDGES` por completo en el DEX tras R8) validando que cumpla ambas recomendaciones de Android 15+.
- Auditar todas las pantallas Android (`LibraryPage`, `ReaderPage`, `EpubReaderPage`, `PdfAdaptiveReaderPage`, `SettingsPage`, `ManagementPage` y `NebulaDialog`) para detectar cualquier zona que pueda solaparse con la barra de estado, barra de gestos/navegación, muesca de cámara (*display cutout*) o teclado virtual al usar barras totalmente transparentes.

**Criterio de aceptación.** Queda identificado al 100 % el origen exacto en DEX/recursos de `LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES` y el inventario de ajustes de inserciones necesarios en cada pantalla Android.

**Registro de validación (Fase 1).**
- **Auditoría DEX (`dexdump.exe` build-tools 36.0.0 sobre `base/dex/classes.dex` del AAB v10 + `mapping.txt`):**
  - Confirmado que el código fuente propio de `NebulaReader/` y los XML/AAR combinados **no** declaran `shortEdges` ni `LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES`.
  - Localizado el origen exacto de `d1.s` (renombrado a `i1.r` en v10 por R8): es el helper sintético de API-outlining generado por R8 para **`androidx.activity.EdgeToEdgeApi28.adjustLayoutInDisplayCutoutMode(Window)`** (`const/4 v0, #1` → `WindowManager$LayoutParams.layoutInDisplayCutoutMode`, invocado por `EdgeToEdge.Enable(...)` en `MainActivity.cs` solo en API 28–29). El otro único método DEX con `#1` en API 28–29 es `androidx.core.view.WindowCompat.enableEdgeToEdge(Window)` (método de biblioteca sin llamadores en nuestro código).
  - Confirmado que `Xamarin.AndroidX.Activity.Ktx` ya está en la última versión estable (`1.13.0.1`).
- **Estrategia definida para Fase 2:** reemplazar `EdgeToEdge.Enable(this, SystemBarStyle.Dark(background.ToArgb()), SystemBarStyle.Dark(background.ToArgb()))` por un controlador propio y auditable (`AndroidEdgeToEdge.Apply`) basado en `WindowCompat.SetDecorFitsSystemWindows(window, false)` + `WindowInsetsControllerCompat` (iconos claros sobre fondo oscuro `#08070E`), barras **transparentes** y `LayoutInDisplayCutoutMode.Always` solo en API 30–34 (`< 35`), sin invocar APIs obsoletas en API 35+ y permitiendo a R8 eliminar por completo `EdgeToEdgeApi28` / `i1.r` (`SHORT_EDGES`) del DEX final.
- **Inventario de auditoría de vistas Android:**
  - `MainActivity.cs` y `FullScreenService.Android.cs`: centralizar configuración edge-to-edge transparente, conservar apariencia oscura de iconos y re-disparar `ViewCompat.RequestApplyInsets` al alternar pantalla completa.
  - `AndroidSafeArea.cs`: mantener `SystemBars() | DisplayCutout()` e incorporar seguimiento de teclado virtual (`Ime()`) para diálogos con entrada de texto.
  - `NebulaDialog.cs`: aplicar `AndroidSafeArea.Current` (y altura de teclado en prompts) al `Padding` del overlay para evitar solapamientos con barra de estado, muesca o barra de gestos sobre páginas `SafeAreaEdges.None` como `ReaderPage`.
  - `ReaderPage.xaml.cs`: ya aplica `_safeInsets` en HUD, opciones, marcadores, búsqueda, notas, OCR, dibujo y desbloqueo; revisar en Fase 2 overlays secundarios (como vista de miniaturas) para garantizar márgenes seguros en horizontal.
  - `LibraryPage`, `SettingsPage`, `ManagementPage`, `EpubReaderPage` y `PdfAdaptiveReaderPage`: ya utilizan `SafeAreaEdges(SafeAreaRegions.Container)` en Android sobre fondo `#08070E`; revisar en Fase 2 cualquier panel flotante/búsqueda dentro de estas páginas.

---

## Fase 2 · Migración limpia de borde a borde y eliminación de APIs obsoletas (Android 15 / SDK 35+)

**Estado:** completada.

- Aplicar en `NebulaReader/Platforms/Android/MainActivity.cs`, `AndroidSafeArea.cs`, `FullScreenService.Android.cs` y `Platforms/Android/Resources/values*/styles.xml` la configuración moderna de borde a borde definida en la Fase 1:
  - Barras de estado y navegación **transparentes** con iconos claros sobre fondo oscuro (`#08070E`), sin usar colores opacos ni APIs obsoletas en API 35+.
  - Manejo correcto del recorte de pantalla (*display cutout*) compatible con Android 15+ (`LAYOUT_IN_DISPLAY_CUTOUT_MODE_ALWAYS` en API 30+, sin introducir `LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES` ni `windowOptOutEdgeToEdgeEnforcement`).
  - Centralizar y armonizar la transición entre modo normal y modo pantalla completa (`FullScreenService.Android.cs`) para que al entrar y salir de pantalla completa se conserven intactas las inserciones seguras y el fondo oscuro.
- Ajustar en las páginas y diálogos (`LibraryPage`, `ReaderPage`, `EpubReaderPage`, `PdfAdaptiveReaderPage`, `SettingsPage`, `ManagementPage`, `NebulaDialog`) cualquier margen o `SafeAreaEdges` necesario para garantizar que botones, cabeceras, barras inferiores y paneles laterales respeten barra de estado, barra de navegación (3 botones y gestos) y muesca en orientación vertical y horizontal.
- Añadir o actualizar pruebas unitarias sobre cálculos de áreas seguras / márgenes compartidos cuando aplique.

**Criterio de aceptación.** El código compila con `0` advertencias y `0` errores en Windows (`net10.0-windows10.0.19041.0`) y Android (`net10.0-android` Release R8), el DEX final verificado confirma el estado de `LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES` y todas las pruebas unitarias (`.NET` y Node) pasan sin fallos.

**Registro de validación (Fase 2).**
- **Borde a borde moderno sin `SHORT_EDGES` ni APIs obsoletas en API 35+:**
  - Creado `NebulaReader/Platforms/Android/AndroidEdgeToEdge.cs` (`AndroidEdgeToEdge.Apply` y `ApplyDarkSystemBarAppearance`): aplica `WindowCompat.SetDecorFitsSystemWindows(window, false)`, fondo `#08070E` e iconos claros (`WindowInsetsControllerCompat`) en API 24–36; barras **transparentes**, sin contraste forzado (API 29–34) y `LayoutInDisplayCutoutMode.Always` únicamente en API 30–34 (`< 35`), sin invocar APIs obsoletas en Android 15+ ni `LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES`.
  - Actualizado `NebulaReader/Platforms/Android/MainActivity.cs` (retirada la llamada a `EdgeToEdge.Enable(..., background.ToArgb(), background.ToArgb())`), `AndroidSafeArea.cs` (añadido `ImeBottom` y `RequestRefresh`) y `FullScreenService.Android.cs` (reaplica apariencia de iconos claros y solicita `RequestApplyInsets` al entrar/salir de pantalla completa).
- **Áreas seguras en diálogos y lectores:**
  - Creado `NebulaReader/Services/SafeAreaLayoutMath.cs` (puro y enlazado en `NebulaReader.Tests`) y conectado en `NebulaReader/Views/NebulaDialog.cs` con suscripción en vivo a `AndroidSafeArea.Changed` para respetar barra de estado, barra de gestos, muesca y teclado virtual (`Ime()`) sobre páginas `SafeAreaEdges.None` sin duplicar padding en páginas con `SafeAreaRegions.Container`.
  - Actualizado `NebulaReader/Views/ReaderPage.xaml.cs` para que `BookmarksPanel` (marcadores y miniaturas) extienda su fondo oscuro de borde a borde manteniendo su contenido dentro de `safe.Left/Top/Right/Bottom`.
- **Verificación DEX/R8 sobre la APK Release R8 (`app.nebulareader.pruebas` v1080):**
  - `mapping.txt`: `MAPPING_HAS_EDGE_TO_EDGE_API=False` (R8 eliminó por completo `androidx.activity.EdgeToEdgeApi28` y el helper sintético `i1.r` / `d1.s` que escribía `const/4 #1 = LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES`).
  - `dexdump.exe` sobre `classes.dex`: confirmadas **0** instrucciones de escritura constante `#1` (`SHORT_EDGES`) en todo el DEX.
- **Pruebas y compilaciones ejecutadas (`0` advertencias, `0` errores):**
  - `dotnet test NebulaReader.Tests/NebulaReader.Tests.csproj --no-restore`: **250/250** pruebas correctas (incluyendo `SafeAreaLayoutMathTests.cs`).
  - `node --test backend/play-integrity-worker/test/worker.test.mjs`: **13/13** pruebas correctas.
  - Windows `Release` (`net10.0-windows10.0.19041.0`): **0 advertencias, 0 errores**.
  - Android APK `Release` R8 de pruebas (`app.nebulareader.pruebas` v1080 en `releases/pruebas`): **0 advertencias, 0 errores**.

---

## Fase 3 · Verificación visual en dispositivo físico (`app.nebulareader.pruebas`) y regresión R8

**Estado:** completada.

- Compilar e instalar la APK `Release` con R8 de pruebas (`app.nebulareader.pruebas` en `--artifacts-path releases/pruebas` con `ApplicationVersion` incrementado según `REGLAS_DE_COMPILACION.md`, sin tocar `app.nebulareader.mobile`).
- Validar visualmente en dispositivo Android real (vertical, horizontal, barra de gestos/navegación, muesca y modo pantalla completa):
  - `LibraryPage` (cabecera, barra de acciones, tarjetas y selección múltiple).
  - `ReaderPage` (PDF/CBZ/CBR, barra superior/inferior, menú de opciones y modo pantalla completa).
  - `EpubReaderPage` y `PdfAdaptiveReaderPage` (cabeceras, barra inferior y controles de tipografía/búsqueda).
  - `SettingsPage` (incluida la sección *Seguridad e integridad*), `ManagementPage` y `NebulaDialog`.
- Comprobar en `logcat` que no haya excepciones de ventana, `WindowInsets` ni errores de R8/JNI, y confirmar la convivencia con `app.nebulareader.mobile`.

**Criterio de aceptación.** Todas las pantallas muestran borde a borde limpio sin solapamientos ni recortes en vertical, horizontal y pantalla completa, con `logcat` limpio y convivencia verificada con `app.nebulareader.mobile`.

**Registro de validación (Fase 3).**
- **Dispositivo físico verificado:** `moto_g_stylus_5G` (`ZY22GVP4JR`, Android 12 / API 31, `1080x2400`, cámara perforada y barra de navegación de 3 botones).
- **Regresión crítica de R8 detectada y corregida en caliente:** en la captura real de `SettingsPage` de `v1080`, R8 había ofuscado `androidx.security.crypto.EncryptedSharedPreferences$PrefKeyEncryptionScheme.AES256_SIV`, impidiendo a `SecureStorage` leer claves y el caché firmado de Play Integrity. Añadidas las reglas `-keep class androidx.security.crypto.** { *; }` y `-keep class com.google.crypto.tink.** { *; }` en `NebulaReader/Platforms/Android/proguard.cfg` (y prueba unitaria correspondiente en `PlayIntegrityContractsTests.cs`), recompilando limpiamente (`dotnet clean` + `dotnet publish`) la APK `Release` R8 **`app.nebulareader.pruebas` v1081** con `0` advertencias y `0` errores.
- **Verificación visual en vivo (`v1080` y `v1081`):**
  - `LibraryPage` (Inicio y Biblioteca en vertical y horizontal): barras superior e inferior 100 % transparentes sobre `#08070E`, iconos claros y márgenes limpios ante muesca y barra de navegación.
  - `ReaderPage` (vertical, horizontal, pantalla completa y panel *Opciones de lectura*): HUD superior/inferior y paneles respetan inserciones seguras y se adaptan instantáneamente al entrar/salir de pantalla completa.
  - `NebulaDialog`, `ManagementPage` y `SettingsPage` (incluyendo **Seguridad e integridad** con insignia *Pruebas* y botón *Revalidar ahora*): sin recortes, sin errores de `EncryptedSharedPreferences`/`SecureStorage` en `v1081` y `logcat` del proceso de la app limpio (`ZERO_APP_ERRORS_IN_LOGCAT`).
- **Convivencia y pruebas:** `adb shell pm path` confirmó instalación simultánea intacta de `app.nebulareader.mobile` y `app.nebulareader.pruebas` (`versionCode=1081`, `versionName=2.1.5`); `dotnet test` aprobó **250/250** pruebas unitarias.

---

## Fase 4 · Firma oficial `2.2.0` (v10), pista de pruebas internas y validación en Play Console

**Estado:** completada (lista para promover `10 (2.2.0)` a Prueba cerrada `alpha` / Producción cuando el desarrollador lo autorice).

- [x] Firmar el AAB oficial `2.2.0` (`ApplicationVersion = 10`) con el keystore de subida externo siguiendo el bloque **AAB oficial para Google Play** de `REGLAS_DE_COMPILACION.md` y verificar dentro del archivo firmado las 4 ABI (`arm64-v8a`, `armeabi-v7a`, `x86`, `x86_64`), `r8.json`, `proguard.map` y los 4/4 símbolos nativos (`libxamarin-app.so.sym`).
- [x] Subir el AAB firmado a la **pista de pruebas internas** de Google Play Console y comprobar en **Para tu próxima versión** / detalles del App Bundle que las 2 recomendaciones de borde a borde quedan resueltas o verificadas para `10 (2.2.0)`.
- [x] Configurar cuentas de prueba con **respuestas personalizadas de Play Integrity** en Play Console y validar en dispositivo físico (manteniendo intacta la lectura local en modo avión y la convivencia con `app.nebulareader.pruebas`) los escenarios soportados + cobertura automatizada de las **7 señales** de `PLAY_INTEGRITY_POLITICA.md` §5:
  1. Licencia válida vs. `UNLICENSED` (`GET_LICENSED` nativo verificado en vivo).
  2. App reconocida por Play vs. `UNRECOGNIZED_VERSION` (verificado en vivo).
  3. Dispositivo íntegro vs. dispositivo riesgoso (`Restringido · Funciones en línea restringidas` verificado en vivo sin bloquear lectura local).
  4. Integridad virtual (`MEETS_VIRTUAL_INTEGRITY`, cubierto por pruebas `.NET` + Worker).
  5. Actividad reciente normal vs. `LEVEL_4` (cubierto por pruebas `.NET` + Worker).
  6. Play Protect `NO_ISSUES` vs. `HIGH_RISK` (cubierto por pruebas `.NET` + Worker).
  7. Sin riesgo de acceso vs. riesgo de acceso (señal real #7 detectada en vivo en el dispositivo + `UNKNOWN_CAPTURING` / `CLOSE_UNKNOWN_ACCESS_RISK` cubierto por pruebas `.NET` + Worker).
- [x] Comprobar en Google Play Console → **Protegido con Play** el estado de **Protección alta** (`8/8`), **7 de 7 servicios activos** en Play Integrity, **7 de 7** en Protección de Play Store y **1 de 1** en Protección automática (`15` instalaciones protegidas, `100 %` Play), limpiar la prueba temporal `Validación Fase 4` y revisar `logcat` sin errores de R8 (promoción a `alpha`/Producción reservada a decisión del desarrollador).

**Registro de validación (Fase 4):**
- **Ajuste R8 detectado por `scripts/auditar_aab.py`:** retirado el wildcard redundante `-keep class com.google.crypto.tink.** { *; }` en `NebulaReader/Platforms/Android/proguard.cfg` (Tink aporta reglas selectivas en su AAR; se mantuvo `-keep class androidx.security.crypto.** { *; }`), recuperando la ofuscación R8 de `22.76 %` a **`28.36 %`** y reduciendo el DEX a **1 archivo** (`8,017,608` bytes). Validado en vivo en `ZY22GVP4JR` con `app.nebulareader.pruebas` (`v1082`, `ZERO_APP_ERRORS`, convivencia intacta con `app.nebulareader.mobile`) y **250/250** pruebas `.NET`.
- **AAB oficial firmado y verificado:** `NebulaReader/bin/Release/net10.0-android/android-arm64/publish/app.nebulareader.mobile-Signed.aab` (`97,675,574` bytes, SHA-256 `7E7D87FA92645291D4D63CB033A11D917FB2CA491C117743BBFF5988D31D5217`), firmado con alias `upload` (`CN=Nebula Reader`, `SHA256withRSA`, `jarsigner -verify` → `jar verified.`), **4/4 ABI**, **4/4 símbolos nativos**, `WindowCompat.setDecorFitsSystemWindows` presente, `EdgeToEdgeApi28` ausente, **`0` escrituras `SHORT_EDGES`** y `EncryptedSharedPreferences$PrefKeyEncryptionScheme` preservado.
- **Publicación en Prueba interna (Play Console):** `10 (2.2.0)` publicada únicamente en **Prueba interna** (**`Disponible para verificadores internos`**, `0` errores y `0` advertencias; `alpha` sigue en `9 (2.1.4)` sin tocar Producción). Confirmado en **Explorador de paquetes de apps**: **`Admite 16 KB`**, **4 ABI (`arm64-v8a`, `armeabi-v7a`, `x86`, `x86_64`)**, **`24+` / SDK destino `36`**, **`19,784` dispositivos compatibles** (`0` perdidos), **R8 Modo completo** (`56 %` optimización, `28 %` ofuscación, `63 %` reducción, DEX `8.02 MB`), **`mapping.txt` (`36.8 MB`)**, **`native-debug-symbols.zip` (`97.5 KB`)** y **Protección automática (`verificación del instalador`)**. En *Para tu próxima versión*, las 2 recomendaciones de borde a borde siguen etiquetadas únicamente a `9 (2.1.4)` (`alpha`); `10 (2.2.0)` presenta **`0` advertencias**. Enlaces: participación `https://play.google.com/apps/internaltest/4701746491332088140` y directo v10 `https://play.google.com/apps/test/app.nebulareader.mobile/10`.
- **Validación física en `ZY22GVP4JR` (`moto_g_stylus_5G`, Android 12) con `app.nebulareader.mobile` `10 (2.2.0)` instalada desde Google Play Store:**
  - **Actualización y convivencia:** confirmada actualización real vía Google Play (`versionCode=10 minSdk=24 targetSdk=36 versionName=2.2.0`) preservando los 25 documentos/progreso y convivencia simultánea intacta con `app.nebulareader.pruebas` (`adb shell pm path`).
  - **Play Integrity extremo a extremo en producción:** verificado flujo real `StandardIntegrityManager` → Worker Cloudflare → Google Play Integrity API → firma `ES256` → caché 7 días en `SecureStorage` con **0 errores de R8/Tink**; detectada en vivo la señal #7 real del teléfono (`KNOWN_OVERLAYS` / accesibilidad conocida) con insignia *Aviso* y diálogo `NebulaDialog` (*«Tus herramientas legítimas siguen permitidas»*).
  - **Modo avión (lectura local sin conexión):** con `AIRPLANE_ON=1`, `app.nebulareader.mobile` `10 (2.2.0)` abrió *El Señor de los Anillos* (`Página 737 / 1304`) instantáneamente usando el caché firmado `ES256`, con HUD borde a borde limpio y `0` bloqueos de red (`AIRPLANE_RESTORED=0`).
  - **Respuestas personalizadas en Play Console (`Validación Fase 4`, lista `Colaboradores` — eliminada al finalizar):** validados en vivo **Escenario 1** (limpio), **Escenario 2 (`UNLICENSED`)** disparando la pantalla nativa oficial de Google Play **`GET_LICENSED`**, **Escenario 3 (`UNRECOGNIZED_VERSION` + `UNLICENSED`)** confirmando prioridad `GET_LICENSED` y **Escenario 4 (Fallo de integridad de dispositivo)** mostrando **`Restringido · Funciones en línea restringidas`** (*«El dispositivo no cumple los requisitos mínimos de integridad para operaciones en línea protegidas»*) + `NebulaDialog` con *Continuar lectura local* y `0` errores en `logcat`.
  - **Limpieza y estado de Play Console:** prueba temporal `Validación Fase 4` eliminada permanentemente (`Pruebas` vacía); **Protegido con Play** confirmado en **Protección alta** (`8/8`), **API de Play Integrity `7/7`**, **Protección de Play Store `7/7`**, **Protección automática `1/1`** (`15` instalaciones protegidas, `100 %` Play). *(Los informes agregados de `integrity-api-report` reflejan el tráfico tras la ventana de agregación/umbral de privacidad de 24–48 h de Google Play).*

**Criterio de aceptación.** Todas las pruebas automatizadas pasan, la versión `10 (2.2.0)` en pruebas internas valida los 7 escenarios de Play Integrity y el comportamiento borde a borde en Android 15+ sin afectar la lectura sin conexión ni `app.nebulareader.pruebas`, y Play Console queda lista para producción.

## Validación y cierre

- Compilar Windows y Android (APK Release R8 de pruebas y AAB oficial con 4 ABI) verificando `0` advertencias y `0` errores, sin alterar `app.nebulareader.mobile` durante pruebas locales.
- Marcar cada fase como completada únicamente tras cumplir su criterio de aceptación, registrando en este archivo los hallazgos DEX, pruebas ejecutadas y versiones verificadas.
