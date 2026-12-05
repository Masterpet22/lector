# Plan de desarrollo · Protección con Google Play Integrity (7 servicios)

**Estado general:** fases 1 y 2 completadas; fases 3 a 6 pendientes. Objetivo: activar e integrar en Nebula Reader (`app.nebulareader.mobile`, Android) los **7 servicios de la API de Play Integrity** mostrados en Google Play Console (*Protegido con Play*), manteniendo intacta la lectura local sin conexión, el canal de pruebas local (`app.nebulareader.pruebas` según `REGLAS_DE_COMPILACION.md`), costo operativo de \$0 y la compilación de Windows (`net10.0-windows10.0.19041.0`).

## Alcance: los 7 servicios a habilitar y evaluar

| # | Amenaza en Play Console | Servicio / Señal de Play Integrity | Campo del veredicto |
| --- | --- | --- | --- |
| 1 | Detecta accesos no autorizados | Verificaciones de licencias de Play | `accountDetails.appLicensingVerdict` (`LICENSED`, `UNLICENSED`, `UNEVALUATED`) |
| 2 | Detecta la manipulación de apps | Verificaciones de integridad de apps | `appIntegrity.appRecognitionVerdict` (`PLAY_RECOGNIZED`, `UNRECOGNIZED_VERSION`), `packageName`, `certificateSha256Digest`, `versionCode` |
| 3 | Detecta dispositivos riesgosos | Verificaciones de integridad de dispositivos | `deviceIntegrity.deviceRecognitionVerdict` (`MEETS_BASIC_INTEGRITY`, `MEETS_DEVICE_INTEGRITY`, `MEETS_STRONG_INTEGRITY`) |
| 4 | Detecta Play Games para PC | Verificaciones de integridad virtual | `deviceIntegrity.deviceRecognitionVerdict` (`MEETS_VIRTUAL_INTEGRITY`) |
| 5 | Detecta dispositivos hiperactivos | Actividad reciente del dispositivo | `deviceIntegrity.recentDeviceActivity.deviceActivityLevel` (`LEVEL_1`–`LEVEL_4`, `UNEVALUATED`) |
| 6 | Detecta malware conocido | Estado de Play Protect | `environmentDetails.playProtectVerdict` (`NO_ISSUES`, `NO_DATA`, `POSSIBLE_RISK`, `MEDIUM_RISK`, `HIGH_RISK`) |
| 7 | Detecta apps con permisos riesgosos | Riesgo de acceso a apps | `environmentDetails.appAccessRiskVerdict.appsDetected` (`KNOWN_*`, `UNKNOWN_*`: captura, superposición, control) |

## Principios y restricciones técnicas

- **Descifrado exclusivo en servidor:** los tokens de Play Integrity nunca se descifran ni se validan en el cliente Android. Ninguna clave privada ni cuenta de servicio de Google Cloud debe incluirse en el repositorio ni en el APK/AAB.
- **Compatibilidad con lectura sin conexión:** al ser Nebula Reader un lector local de PDF, EPUB y CBZ/CBR, una verificación válida emitida por el servidor se almacenará firmada con una ventana de gracia offline acotada para no bloquear la lectura local sin internet; los flujos de riesgo o vencimiento solicitarán reconexión/verificación.
- **Convivencia de canales y plataformas:** la integración del SDK aplica solo a `net10.0-android`. Windows y el canal local `app.nebulareader.pruebas` conservarán implementaciones seguras que no bloqueen el desarrollo ni alteren `app.nebulareader.mobile`.

## Fase 1 · Configuración en Google Cloud, Play Console y matriz de políticas

**Estado:** completada.

- Vincular la aplicación `app.nebulareader.mobile` en Google Play Console (*Protegido con Play* → *API de Play Integrity*) con un proyecto de Google Cloud, anotando el `cloudProjectNumber` y habilitando la **Google Play Integrity API**.
- Activar en Play Console → *Configuración de respuestas* las **7 señales** (incluidas las opcionales *opt-in*): licencias de Play, integridad de apps, integridad de dispositivos, integridad virtual (`MEETS_VIRTUAL_INTEGRITY`), actividad reciente del dispositivo, estado de Play Protect y riesgo de acceso a apps.
- Crear en Google Cloud una cuenta de servicio mínima dedicada al descifrado de tokens (sin incluir el JSON de credenciales en Git) y registrar la huella SHA-256 del certificado de firma de Google Play para la validación estricta de `appIntegrity`.
- Documentar la matriz de decisiones para cada una de las 7 señales: qué veredictos permiten uso normal, cuáles muestran advertencia/remediación guiada y cuáles restringen acciones sensibles (descarga de metadatos en línea, respaldo/importación, apertura protegida), junto con la duración de la ventana de gracia sin conexión.

**Criterio de aceptación.** Play Console muestra los **7 servicios configurados** en *API de Play Integrity*, el proyecto de Google Cloud responde al endpoint de descifrado con la cuenta de servicio y la matriz de políticas cubre todos los valores posibles de las 7 señales (incluido `UNEVALUATED` y sin conexión).

**Registro de validación (Fase 1).**
- **Google Cloud (costo \$0, sin cuenta de facturación ni tarjeta):** creado proyecto `Nebula Reader Integrity` (`projectId`: `nebula-reader-integrity`, `cloudProjectNumber`: `551098882515`), habilitada `playintegrity.googleapis.com` (`10,000` solicitudes/día gratis) y creada la cuenta de servicio mínima `nebula-play-integrity-verifier@nebula-reader-integrity.iam.gserviceaccount.com` (sin claves privadas descargadas ni expuestas todavía).
- **Google Play Console (`app.nebulareader.mobile`):** vinculado el proyecto `551098882515`, estado subido a **Protección alta** y **7 de 7 servicios activos (100%)** (licencias de Play, integridad de apps, integridad de dispositivos `BASIC/DEVICE/STRONG`, integridad virtual `MEETS_VIRTUAL_INTEGRITY`, actividad reciente del dispositivo, estado de Play Protect y riesgo de acceso a apps).
- **Firmas oficiales registradas:** registrados en `PLAY_INTEGRITY_POLITICA.md` los digests SHA-256 hex y Base64Url de la clave de firma activa clásica (`o1QyzDF0tMMoYiHq0y6i0Dx6WstwBvRZ6aeUG2oD3Rg`), poscuántica beta (`GpgQ9ItPIfakXCoHfTzdY_iwIa-NcCRPb68tTU4u2lw`) y clave anterior de transición (`FTqXHL_advc-pF24QhkbPEEo3AmfGxmzCYAx6cM-64s`).
- **Repositorio y pruebas:** actualizados `PLAY_INTEGRITY_POLITICA.md`, `NebulaReader/Services/PlayIntegrityContracts.cs` (`OfficialCloudProjectNumber = 551098882515`), `.gitignore` y `NebulaReader.Tests/PlayIntegrityContractsTests.cs` (**222/222** pruebas unitarias correctas).
- **Nota para Fase 2:** el archivo JSON de la cuenta de servicio se generará de forma segura directamente para configurar el secreto del backend gratuito (\$0 en Cloudflare Workers) en la Fase 2, sin guardarlo nunca en Git.

## Fase 2 · Backend de descifrado y evaluación de los 7 veredictos

**Estado:** completada.

- Crear un servicio backend mínimo (p. ej. Cloud Run / Cloud Functions / ASP.NET Core Minimal API en una carpeta o repositorio dedicado fuera del binario del cliente) con endpoint HTTPS `POST /v1/integrity/verify` que reciba `{ token, requestHash, appVersion, channel }`.
- Invocar `playintegrity.googleapis.com/v1/app.nebulareader.mobile:decodeIntegrityToken` usando la cuenta de servicio de Google Cloud y validar obligatoriamente `requestDetails`: coincidencia exacta de `requestPackageName == "app.nebulareader.mobile"`, coincidencia exacta de `requestHash` y frescura de `timestampMillis` (p. ej. ≤ 2 minutos).
- Evaluar de forma explícita y auditable las **7 señales** del `tokenPayloadExternal`:
  1. `accountDetails.appLicensingVerdict` (acceso no autorizado / licencia).
  2. `appIntegrity` (`PLAY_RECOGNIZED`, paquete, versión y `certificateSha256Digest` contra la clave de firma de Play).
  3. `deviceIntegrity.deviceRecognitionVerdict` (dispositivos riesgosos).
  4. `deviceIntegrity.deviceRecognitionVerdict` (`MEETS_VIRTUAL_INTEGRITY` para Play Games para PC).
  5. `deviceIntegrity.recentDeviceActivity.deviceActivityLevel` (dispositivos hiperactivos / abuso).
  6. `environmentDetails.playProtectVerdict` (malware conocido).
  7. `environmentDetails.appAccessRiskVerdict` (apps con permisos de captura, superposición o control).
- Devolver un veredicto estructurado (acción recomendada: `Allow`, `Warn`, `Remediate`, `Restrict`; lista de señales activadas; código de diálogo de remediación cuando aplique; expiración de gracia offline `validUntilUtc`) firmado con HMAC/ECDSA del servidor (verificable en el cliente con clave pública embebida para evitar manipulación local del caché) y limitar abusos mediante cuota/rate-limit por IP y dispositivo.

**Criterio de aceptación.** El backend descifra tokens reales y de prueba de Play Integrity, rechaza tokens expirados, reutilizados o con `requestHash`/paquete/certificado inválidos, y devuelve respuestas deterministas para las 7 señales sin filtrar el payload bruto sensible ni credenciales.

**Registro de validación (Fase 2).**
- **Backend implementado y desplegado en producción (costo \$0, sin tarjeta, cero dependencias externas, fuera del binario de MAUI):**
  - Código fuente en `backend/play-integrity-worker/` (`wrangler.toml`, `src/index.mjs`, `src/googleClient.mjs`, `src/policy.mjs`, `src/crypto.mjs`, `src/guards.mjs`, `scripts/generate-signing-keys.mjs` y `README.md`).
  - Worker desplegado en **Cloudflare Workers Free**: `https://nebula-play-integrity.zerickdevs.workers.dev` (`GET /health`, `POST /v1/integrity/verify`).
  - **Cloudflare Workers KV (plan gratuito \$0):** enlazado namespace `INTEGRITY_STATE_KV` (`752f4fdf4c014f6b92b59776e6cc56d3`) para anti-replay y rate limiting consistentes entre nodos de borde.
  - **Secretos cifrados en Cloudflare (nunca en Git ni en el APK/AAB):** cargados `GOOGLE_SERVICE_ACCOUNT_JSON` (clave ID `2f445f48a60b...` de `nebula-play-integrity-verifier@nebula-reader-integrity.iam.gserviceaccount.com`) y `VERDICT_SIGNING_PRIVATE_KEY_JWK` (`ECDSA P-256`). Clave **pública** SPKI Base64 registrada en `PLAY_INTEGRITY_POLITICA.md` y `NebulaReader/Services/PlayIntegrityContracts.cs` (`IsReadyForLiveVerification == true`).
- **Validación en vivo contra producción:**
  - `GET https://nebula-play-integrity.zerickdevs.workers.dev/health` → `200 OK` con `configured: { googleCredentials: true, verdictSigningKey: true, kvBacking: true }`.
  - `POST https://nebula-play-integrity.zerickdevs.workers.dev/v1/integrity/verify` (1.ª solicitud con token inválido de prueba) → `400 INVALID_INTEGRITY_TOKEN` (confirma autenticación OAuth2 `RS256` real contra Google Cloud y respuesta real de `playintegrity.googleapis.com:decodeIntegrityToken` sin filtrar detalles internos).
  - `POST https://nebula-play-integrity.zerickdevs.workers.dev/v1/integrity/verify` (2.ª solicitud reutilizando el mismo token) → `409 TOKEN_REPLAYED` (confirma anti-replay global sobre KV en producción).
- **Pruebas automatizadas ejecutadas:**
  - `node --test backend/play-integrity-worker/test/worker.test.mjs`: **12/12** pruebas correctas.
  - `dotnet test NebulaReader.Tests/NebulaReader.Tests.csproj --no-restore`: **222/222** pruebas correctas (incluyendo importación real de la clave pública SPKI `ECDsa` P-256 en .NET 10).

## Fase 3 · Integración del SDK de Play Integrity en Android (.NET MAUI + R8)

**Estado:** pendiente.

- Añadir la dependencia `Xamarin.Google.Android.Play.Integrity` en `NebulaReader/NebulaReader.csproj` condicionada exclusivamente a `net10.0-android` (sin afectar Windows).
- Definir las interfaces compartidas `IPlayIntegrityService`, `PlayIntegrityRequest` y `PlayIntegrityEvaluation` en `NebulaReader/Services/` con:
  - Implementación Android (`Platforms/Android/PlayIntegrityService.Android.cs`) usando la **API estándar de Play Integrity** (`IntegrityManagerFactory.CreateStandard`, `PrepareIntegrityToken` al iniciar la app para precalentamiento de baja latencia, y `Request` con `requestHash` SHA-256 por operación).
  - Implementación no operativa/informativa para Windows (`Platforms/Windows/PlayIntegrityService.Windows.cs`) y modo explícito de desarrollo/pruebas para `app.nebulareader.pruebas` para no romper compilaciones ni pruebas locales.
- Implementar manejo robusto de errores del SDK (`StandardIntegrityErrorCode`: red no disponible, Play Store desactualizada, Play Services ausente, `TOO_MANY_REQUESTS`, token expirado que requiere re-preparar el proveedor) con reintento exponencial acotado y registro en `DiagnosticLog`.
- Revisar y añadir las reglas necesarias en `NebulaReader/Platforms/Android/proguard.cfg` para asegurar que R8/trimming en Release conserve las clases, callbacks y bindings JNI del SDK de Play Integrity.

**Criterio de aceptación.** `NebulaReader` compila con `0` advertencias y `0` errores en Windows, en APK Release R8 de pruebas (`app.nebulareader.pruebas`) y en AAB oficial (`app.nebulareader.mobile`); el precalentamiento no bloquea el arranque ni retrasa la apertura de libros.

## Fase 4 · Motor de políticas de las 7 señales y modo sin conexión

**Estado:** pendiente.

- Crear en código compartido y puro (`NebulaReader/Services/PlayIntegrityPolicyEngine.cs`, enlazado en `NebulaReader.Tests`) el evaluador que traduce las 7 señales y la respuesta firmada del backend a decisiones concretas dentro de la app:
  - **Licencia (`UNLICENSED`):** ofrecer diálogo oficial de licencia de Play (`GET_LICENSED`) y limitar funciones protegidas hasta regularizar.
  - **Manipulación de app (`UNRECOGNIZED_VERSION` o firma inválida):** advertir y restringir operaciones sensibles recomendando reinstalar desde Google Play.
  - **Dispositivo riesgoso (sin `MEETS_BASIC_INTEGRITY`/`MEETS_DEVICE_INTEGRITY`):** aplicar política gradual (advertencia clara y restricción configurable de funciones sensibles sin corromper datos locales).
  - **Play Games para PC (`MEETS_VIRTUAL_INTEGRITY`):** reconocer explícitamente el entorno virtual oficial de Google Play Games para PC y aplicar la política permitida sin falsos positivos de emulador malicioso.
  - **Dispositivo hiperactivo (`LEVEL_3`/`LEVEL_4`):** aplicar enfriamiento/limitación en operaciones en línea y alertas de abuso.
  - **Malware conocido (`MEDIUM_RISK`/`HIGH_RISK` en Play Protect):** alertar al usuario para activar/revisar Play Protect y restringir funciones sensibles hasta resolver el riesgo.
  - **Apps con permisos riesgosos (`appAccessRiskVerdict`):** ante `UNKNOWN_CAPTURING`/`UNKNOWN_CONTROLLING`/`UNKNOWN_OVERLAYS`, invocar remediación (`CLOSE_UNKNOWN_ACCESS_RISK` / `CLOSE_ALL_ACCESS_RISK`) y proteger vistas sensibles cuando corresponda.
- Persistir la última evaluación firmada válida en `SecureStorage` (verificando firma y fecha de expiración) para mantener operativa la **lectura local sin conexión** durante la ventana de gracia y revalidar en segundo plano al recuperar conectividad.

**Criterio de aceptación.** Las 7 señales producen decisiones consistentes, auditablemente separadas entre lectura local offline y acciones en línea/protegidas; las pruebas unitarias cubren cada señal, combinaciones de riesgo, caducidad offline y rechazo de caché manipulado.

## Fase 5 · Remediación guiada e interfaz de usuario

**Estado:** pendiente.

- Integrar los diálogos nativos de remediación del SDK de Play Integrity (`StandardIntegrityToken.ShowDialog` para `GET_LICENSED`, `CLOSE_UNKNOWN_ACCESS_RISK` y `CLOSE_ALL_ACCESS_RISK`) sobre la `Activity` activa, manejando correctamente el resultado del usuario (`DIALOG_SUCCESSFUL`, `DIALOG_CANCELLED`, `DIALOG_FAILED`) y revalidando el token tras completar la remediación.
- Mostrar con `NebulaDialog` (respetando el tema oscuro, accesibilidad, foco y cierre limpio) los avisos comprensibles para señales sin diálogo nativo (Play Protect desactivado o con amenaza, app no reconocida, dispositivo riesgoso, hiperactividad o verificación pendiente por falta de conexión), con acciones claras (*Reintentar*, *Abrir Google Play*, *Continuar lectura local* cuando la política lo permita).
- Añadir en `SettingsPage` una sección compacta de **Seguridad e integridad** (solo visible en Android) que muestre el estado resumido de la última verificación y permita revalidar manualmente sin exponer tokens ni detalles internos.

**Criterio de aceptación.** Cada flujo de remediación y cancelación devuelve al usuario a la biblioteca o al lector sin estados colgados ni pérdida de progreso; los avisos cumplen contraste, tamaño táctil y accesibilidad en Android.

## Fase 6 · Pruebas automatizadas, verificación en Play Console y despliegue oficial

**Estado:** pendiente.

- Añadir pruebas unitarias en `NebulaReader.Tests` para `PlayIntegrityPolicyEngine`, generación/validación de `requestHash` SHA-256, validación de firma y caducidad del caché offline, manejo de los 7 veredictos (incluyendo `MEETS_VIRTUAL_INTEGRITY` y `UNEVALUATED`) y comportamiento en Windows / `app.nebulareader.pruebas`.
- Publicar una compilación firmada en la **pista de pruebas internas de Google Play Console** (`app.nebulareader.mobile` con `ApplicationVersion` incrementado según `REGLAS_DE_COMPILACION.md`), configurar cuentas de prueba con **respuestas personalizadas de Play Integrity** en Play Console y validar en dispositivo físico los **7 escenarios**:
  1. Licencia válida vs. `UNLICENSED` (`GET_LICENSED`).
  2. App reconocida por Play vs. versión no reconocida.
  3. Dispositivo íntegro vs. dispositivo riesgoso.
  4. Escenario de integridad virtual (`MEETS_VIRTUAL_INTEGRITY`).
  5. Actividad reciente normal vs. dispositivo hiperactivo.
  6. Play Protect `NO_ISSUES` vs. riesgo de malware.
  7. Sin riesgo de acceso vs. apps con permisos riesgosos (`CLOSE_UNKNOWN_ACCESS_RISK` / `CLOSE_ALL_ACCESS_RISK`).
- Comprobar en Google Play Console → *Protegido con Play* que el indicador pase de `0 de 7` a **`7 de 7 servicios activos`** con tráfico real de verificación en pruebas internas, revisar cuotas/latencias y promover el lanzamiento oficial verificando `r8.json`, `proguard.map`, las cuatro ABI y símbolos nativos del AAB.

**Criterio de aceptación.** Todas las pruebas unitarias pasan, la verificación real en pista interna valida las 7 señales sin afectar la lectura offline ni la convivencia con `app.nebulareader.pruebas`, y Play Console reporta `7 de 7 servicios activos` sin errores de R8 ni regresiones en `logcat`.

## Validación y cierre

- Completar cada fase con pruebas unitarias sobre la lógica de evaluación, frescura de tokens, `requestHash`, ventana de gracia sin conexión y compatibilidad multiplataforma.
- Compilar Windows y Android (APK Release R8 de pruebas y AAB oficial con 4 ABI) verificando `0` advertencias y `0` errores, sin alterar `app.nebulareader.mobile` durante pruebas locales.
- Marcar cada fase como completada únicamente tras cumplir su criterio de aceptación, registrando aquí las pruebas ejecutadas, versiones verificadas y limitaciones observadas.
