# Plan de desarrollo · Verificaciones de dispositivos en Play Store y cierre previo a publicación

**Estado general:** fases 1 a 3 completadas; fase 4 (firma oficial, pista de pruebas internas y validación física) pendiente (costo operativo **\$0**, sin facturación ni tarjeta).
**Base ya completada (retirada de este plan):** los 7 servicios de la API de Play Integrity, el backend gratuito en Cloudflare Workers (`https://nebula-play-integrity.zerickdevs.workers.dev`), el SDK Android (`Xamarin.Google.Android.Play.Integrity` 1.6.0.4 + R8), el motor de políticas `ES256` con gracia offline de 7 días y los diálogos de remediación/UI en `SettingsPage` y `LibraryPage` ya están implementados y verificados en la versión `2.1.5` (`ApplicationVersion = 10`, **246/246** pruebas `.NET`, **12/12** pruebas backend, `0` advertencias y `0` errores).

## Objetivo

1. Activar y alinear **«Evita instalaciones en dispositivos riesgosos»** (*Verificaciones de dispositivos de la ficha de Play Store*) en Google Play Console → *Protegido con Play* sin perjudicar el alcance legítimo de Nebula Reader ni la lectura local sin conexión.
2. Completar el único bloque pendiente heredado antes de publicar en producción: firma del AAB oficial `2.1.5` (v10), pruebas internas en Play Console y validación física de los 7 escenarios de Play Integrity.

## Principios y restricciones

- **Costo \$0:** toda la configuración en Google Play Console es gratuita y no requiere cuenta de facturación.
- **Equilibrio entre seguridad y alcance real:** no elegir filtros excesivamente restrictivos (p. ej. `MEETS_STRONG_INTEGRITY`) sin confirmar antes cuántos dispositivos Android legítimos con más de 1 año sin parches quedarían excluidos de ver o actualizar Nebula Reader.
- **Lectura local y canales intactos:** las verificaciones de la ficha de Play Store solo aplican a la distribución oficial (`app.nebulareader.mobile`); nunca borran datos locales ni afectan Windows (`net10.0-windows10.0.19041.0`) ni el canal local de pruebas (`app.nebulareader.pruebas` según `REGLAS_DE_COMPILACION.md`).

---

## Fase 1 · Análisis de impacto y elección del nivel de verificación de dispositivos

**Estado:** completada.

- Abrir en Google Play Console → **Protegido con Play** → **Evita instalaciones en dispositivos riesgosos** → **Administrar verificaciones**.
- Revisar los niveles disponibles que ofrece Google Play Console y las métricas reales de impacto en dispositivos/usuarios activos de Nebula Reader:
  - **Solo integridad básica (`MEETS_BASIC_INTEGRITY`):** bloquea emuladores no certificados y dispositivos claramente comprometidos, con mínimo impacto en dispositivos legítimos antiguos.
  - **Integridad de dispositivo (`MEETS_DEVICE_INTEGRITY`, opción equilibrada recomendada):** restringe nuevas instalaciones en Play Store a dispositivos Android certificados por Google Play (y conserva compatibilidad con Google Play Games para PC si la opción está disponible).
  - **Integridad sólida (`MEETS_STRONG_INTEGRITY`):** evaluar solo si el impacto en usuarios legítimos es mínimo (suele excluir dispositivos certificados cuyo parche de seguridad tiene más de 1 año).
- Documentar el nivel elegido, la justificación y el comportamiento esperado para instalaciones nuevas vs. usuarios existentes en `PLAY_INTEGRITY_POLITICA.md`.

**Criterio de aceptación.** Queda documentado en `PLAY_INTEGRITY_POLITICA.md` el nivel exacto seleccionado con su impacto estimado en dispositivos activos y su compatibilidad con dispositivos antiguos y Google Play Games para PC.

**Registro de validación (Fase 1).**
- Inspeccionada directamente en Google Play Console la página `app-integrity/store-listing-device-checks` (*Verificaciones de dispositivos de la ficha de Play Store*, solo lectura, sin guardar cambios).
- Confirmado que Play Console ofrece un interruptor único binario (**`Habilitar las verificaciones de dispositivos para fichas de Play Store`**) basado en **`MEETS_DEVICE_INTEGRITY`** (no exige `MEETS_STRONG_INTEGRITY`, evitando excluir dispositivos Android legítimos antiguos) y no muestra métricas numéricas previas en esa pantalla.
- Identificado el prerrequisito gratuito previo para la Fase 2: aceptar las **Condiciones del Servicio del catálogo de dispositivos** (*Revisar las Condiciones del Servicio* → *Aceptar*) para habilitar el interruptor.
- Documentada la decisión completa (instalaciones nuevas, usuarios existentes, lectura sin conexión, `MEETS_VIRTUAL_INTEGRITY` y canales locales) en `PLAY_INTEGRITY_POLITICA.md` §6.

---

## Fase 2 · Activación en Google Play Console (costo \$0)

**Estado:** completada.

- Aceptar en Google Play Console → **Protegido con Play → Administrar verificaciones** el prerrequisito gratuito **Condiciones del Servicio del catálogo de dispositivos** (*Revisar las Condiciones del Servicio* → *Aceptar*).
- Activar y guardar el interruptor **Habilitar las verificaciones de dispositivos para fichas de Play Store** (`MEETS_DEVICE_INTEGRITY`) para `app.nebulareader.mobile`.
- Verificar que no se excluyan indebidamente arquitecturas ni factores de forma soportados (teléfonos, tabletas y Play Games para PC si aplica).
- Comprobar en la pantalla principal de **Protegido con Play** que el renglón **Evita instalaciones en dispositivos riesgosos** pase de *Verificaciones de dispositivos de la ficha de Play Store desactivadas* (`×`) a estado **activo (`✓`)**, manteniendo el resto de protecciones de la pantalla en verde.

**Criterio de aceptación.** Google Play Console muestra activas las verificaciones de dispositivos de la ficha de Play Store para `app.nebulareader.mobile` con costo \$0 y sin alertas inesperadas en el catálogo de dispositivos.

**Registro de validación (Fase 2).**
- Aceptadas las **Condiciones del Servicio del catálogo de dispositivos** (\$0) y activado/guardado (*Se guardaron los cambios*) el interruptor único **Habilitar las verificaciones de dispositivos para fichas de Play Store** (`MEETS_DEVICE_INTEGRITY`, sin subopciones restrictivas como `MEETS_STRONG_INTEGRITY`).
- Verificado en **Protegido con Play**:
  - **Evita instalaciones en dispositivos riesgosos:** `✓ Verificaciones de dispositivos de la ficha de Play Store activadas`.
  - **Protección de Play Store:** **`7 de 7 servicios activos` (100 %)**.
  - **Protección automática:** **`1 de 1 servicio activo` (100 %)**.
  - **API de Play Integrity:** **`7 de 7 servicios activos` (100 %)**.
- Actualizado `PLAY_INTEGRITY_POLITICA.md` §6 con el estado activo confirmado.

---

## Fase 3 · Alineación de la política interna de Nebula Reader y pruebas automatizadas

**Estado:** completada.

- Confirmar la coherencia entre el filtro activo en la ficha de Play Store y la evaluación en tiempo de ejecución tanto en el backend (`backend/play-integrity-worker/src/policy.mjs`) como en el cliente (`NebulaReader/Services/PlayIntegrityPolicyEngine.cs` y `NebulaReader/Services/PlayIntegrityUiPresentation.cs`):
  - Si un usuario ya tenía instalada la app antes de activar el filtro y su dispositivo deja de cumplir el nivel elegido, la app debe **preservar siempre la lectura local sin conexión** y mostrar un aviso claro sin bloquear sus documentos locales.
  - Confirmar que el nivel de advertencia/restricción para `MEETS_BASIC_INTEGRITY` frente a `MEETS_DEVICE_INTEGRITY` y `MEETS_VIRTUAL_INTEGRITY` coincide exactamente con lo configurado en Play Console.
- Actualizar o añadir pruebas unitarias en `NebulaReader.Tests` y `backend/play-integrity-worker/test/worker.test.mjs` si se ajusta alguna regla o mensaje, verificando `0` advertencias y `0` errores en pruebas y compilaciones.

**Criterio de aceptación.** Las reglas del backend, del cliente y de `PLAY_INTEGRITY_POLITICA.md` coinciden exactamente con el nivel activado en Play Console, y todas las pruebas unitarias (`.NET` y Node) pasan sin errores.

**Registro de validación (Fase 3).**
- **Auditoría de paridad 1:1 con el filtro `MEETS_DEVICE_INTEGRITY` de Play Store:** confirmada coincidencia exacta entre `backend/play-integrity-worker/src/policy.mjs`, `NebulaReader/Services/PlayIntegrityPolicyEngine.cs` y `PLAY_INTEGRITY_POLITICA.md` (`MEETS_STRONG_INTEGRITY` / `MEETS_DEVICE_INTEGRITY` / `MEETS_VIRTUAL_INTEGRITY` → `Allow`; solo `MEETS_BASIC_INTEGRITY` → `Warn` sin bloqueo; sin integridad → `Restrict` solo en funciones en línea manteniendo siempre `AllowLocalReading = true`).
- **Mensajes de transición refinados:** actualizados `DEVICE_INTEGRITY_FAILED` y `DEVICE_INTEGRITY_BASIC_ONLY` en `NebulaReader/Services/PlayIntegrityUiPresentation.cs` para comunicar con claridad a usuarios existentes que sus libros locales y la lectura sin conexión siguen disponibles sin restricciones.
- **Pruebas y compilaciones ejecutadas (`0` advertencias, `0` errores):**
  - `node --test backend/play-integrity-worker/test/worker.test.mjs`: **13/13** pruebas correctas (añadida prueba de matriz de alineación con `MEETS_DEVICE_INTEGRITY` de Play Store).
  - `dotnet test NebulaReader.Tests/NebulaReader.Tests.csproj --no-restore`: **247/247** pruebas correctas (añadida `ExistingUser_DegradingBelowStoreDeviceIntegrityFilter_AlwaysKeepsOfflineLocalReading` verificando degradación de `MEETS_DEVICE_INTEGRITY` → `MEETS_BASIC_INTEGRITY` → `None` + modo sin conexión).
  - Windows `Release` (`net10.0-windows10.0.19041.0`): **0 advertencias, 0 errores**.
  - Android `Release` con trimming/R8 (`app.nebulareader.pruebas` v1079 en `releases/pruebas`): **0 advertencias, 0 errores**.

---

## Fase 4 (pendiente heredado) · Firma oficial, pista de pruebas internas y despliegue en Play Store

**Estado:** pendiente (heredado de la fase anterior; código, versión `2.1.5` / `10` y AAB estructural de 4 ABI ya verificados localmente).

- Firmar el AAB oficial `2.1.5` (`ApplicationVersion = 10`) con el keystore de subida externo siguiendo el bloque **AAB oficial para Google Play** de `REGLAS_DE_COMPILACION.md` y verificar dentro del archivo firmado las 4 ABI (`arm64-v8a`, `armeabi-v7a`, `x86`, `x86_64`), `r8.json`, `proguard.map` y los 4/4 símbolos nativos (`libxamarin-app.so.sym`).
- Subir el AAB firmado a la **pista de pruebas internas** de Google Play Console y configurar cuentas de prueba con **respuestas personalizadas de Play Integrity**.
- Validar en dispositivo físico (manteniendo intacta la convivencia con `app.nebulareader.pruebas` y la lectura local en modo avión) los **7 escenarios** documentados en `PLAY_INTEGRITY_POLITICA.md` §5:
  1. Licencia válida vs. `UNLICENSED` (`GET_LICENSED`).
  2. App reconocida por Play vs. `UNRECOGNIZED_VERSION`.
  3. Dispositivo íntegro vs. dispositivo riesgoso.
  4. Integridad virtual (`MEETS_VIRTUAL_INTEGRITY`).
  5. Actividad reciente normal vs. `LEVEL_4`.
  6. Play Protect `NO_ISSUES` vs. `HIGH_RISK`.
  7. Sin riesgo de acceso vs. `UNKNOWN_CAPTURING` (`CLOSE_UNKNOWN_ACCESS_RISK` / `CLOSE_ALL_ACCESS_RISK`).
- Comprobar en Google Play Console → **Protegido con Play** tráfico real en los **7 de 7 servicios activos** de Play Integrity y estado activo en **Verificaciones de dispositivos de la ficha de Play Store**, revisar `logcat` sin errores de R8 y promover el lanzamiento oficial a producción.

**Criterio de aceptación.** Todas las pruebas automatizadas pasan, la verificación física en pruebas internas valida las 7 señales y la lectura sin conexión sin afectar `app.nebulareader.pruebas`, y *Protegido con Play* muestra todos los controles configurados en verde antes del lanzamiento oficial.

## Validación y cierre

- Compilar Windows y Android (APK Release R8 de pruebas y AAB oficial con 4 ABI) verificando `0` advertencias y `0` errores, sin alterar `app.nebulareader.mobile` durante pruebas locales.
- Marcar cada fase como completada únicamente tras cumplir su criterio de aceptación, registrando en este archivo las opciones activadas, pruebas ejecutadas y versiones verificadas.
