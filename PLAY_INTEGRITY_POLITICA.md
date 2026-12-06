# Política y configuración · Google Play Integrity (Nebula Reader)

Documento de referencia de la **Fase 1** de `PLAN_DE_DESARROLLO.md` para activar y gobernar los **7 servicios de la API de Play Integrity** en Nebula Reader (`app.nebulareader.mobile`).

## 1. Identidad de la aplicación y parámetros de vinculación

| Parámetro | Valor / Origen |
| --- | --- |
| Paquete Android oficial | `app.nebulareader.mobile` |
| Canal local de pruebas (no protegido por Play) | `app.nebulareader.pruebas` |
| Plataforma de escritorio (sin Play Integrity) | Windows (`net10.0-windows10.0.19041.0`) |
| Proyecto de Google Cloud | `Nebula Reader Integrity` (`projectId`: `nebula-reader-integrity`, costo \$0 sin facturación) |
| `cloudProjectNumber` (Google Cloud) | `551098882515` |
| Estado en Play Console (*Protegido con Play*) | **Protección alta · 7 de 7 servicios activos** (`10,000` solicitudes/día gratis) |
| Clave de firma activa (clásica) — SHA-256 hex | `A3:54:32:CC:31:74:B4:C3:28:62:21:EA:D3:2E:A2:D0:3C:7A:5A:CB:70:06:F4:59:E9:A7:94:1B:6A:03:DD:18` |
| Clave de firma activa (clásica) — Base64Url (`certificateSha256Digest`) | `o1QyzDF0tMMoYiHq0y6i0Dx6WstwBvRZ6aeUG2oD3Rg` |
| Clave de firma activa (poscuántica beta) — Base64Url | `GpgQ9ItPIfakXCoHfTzdY_iwIa-NcCRPb68tTU4u2lw` |
| Clave de firma anterior (transición) — Base64Url | `FTqXHL_advc-pF24QhkbPEEo3AmfGxmzCYAx6cM-64s` |
| Cuenta de servicio de descifrado | `nebula-play-integrity-verifier@nebula-reader-integrity.iam.gserviceaccount.com` |
| Endpoint de descifrado (solo servidor) | `https://playintegrity.googleapis.com/v1/app.nebulareader.mobile:decodeIntegrityToken` |
| Alojamiento activo del backend (Fase 2, \$0 sin tarjeta) | Cloudflare Workers Free (`100,000` req/día) + Workers KV (`INTEGRITY_STATE_KV`) |
| Endpoint público de verificación (Fase 2) | `https://nebula-play-integrity.zerickdevs.workers.dev/v1/integrity/verify` |
| Clave pública de verificación de veredictos (`ES256` SPKI Base64) | `MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE618xgOHhaNwiMywt5uM7ve/RYPERiJClQDlmc3Fc0xW9D+XpMTSyxI37ihzOvrxWW/mX1daApM/RscOBOLQfyw==` |
| Frescura máxima de token (`timestampMillis`) | `120 segundos` (2 minutos) |
| Intervalo de revalidación silenciosa (con red) | `24 horas` |
| Ventana de gracia sin conexión (lectura local) | `7 días` desde la última evaluación válida firmada |

> **Regla de seguridad:** el JSON de la cuenta de servicio y los keystores **nunca** se guardan dentro del repositorio ni en el APK/AAB (excluidos en `.gitignore`). En producción se recomienda Cloud Run / Cloud Functions con cuenta de servicio adjunta (sin archivo de clave estático).

---

## 2. Pasos de configuración en Google Play Console y Google Cloud

### 2.1 Vincular proyecto de Google Cloud y activar los 7 servicios en Play Console
1. Abrir Google Play Console → aplicación **Nebula Reader** (`app.nebulareader.mobile`) → menú izquierdo **Protegido con Play** (o **Probar y publicar → Integridad de la app → API de Play Integrity**).
2. Pulsar **Comenzar →** (o **Vincular un proyecto de Google Cloud**):
   - Elegir un proyecto existente o crear uno dedicado (p. ej. `nebula-reader-integrity`).
   - Anotar el **Número de proyecto** (`cloudProjectNumber`, valor numérico largo) y confirmar que la API **Google Play Integrity API** quede habilitada automáticamente.
3. Entrar en **Configuración** de la API de Play Integrity → sección **Respuestas** → pulsar **Cambiar respuestas** y activar **las 7 señales**:
   - **Verificaciones de licencias de Play** (`accountDetails.appLicensingVerdict`) — activa por defecto al integrar.
   - **Verificaciones de integridad de apps** (`appIntegrity`) — activa por defecto al integrar.
   - **Verificaciones de integridad de dispositivos** (`MEETS_BASIC_INTEGRITY`, `MEETS_DEVICE_INTEGRITY`, `MEETS_STRONG_INTEGRITY`).
   - **Verificaciones de integridad virtual** (`MEETS_VIRTUAL_INTEGRITY`, compatibilidad con Google Play Games para PC).
   - **Actividad reciente del dispositivo** (`recentDeviceActivity` — *opt-in*, activar explícitamente).
   - **Estado de Play Protect** (`playProtectVerdict` — *opt-in*, activar explícitamente).
   - **Riesgo de acceso a apps** (`appAccessRiskVerdict` — *opt-in*, activar explícitamente).
4. Guardar cambios y copiar la huella SHA-256 del **certificado de clave de firma de la app** desde **Integridad de la app → Firma de apps de Play** (se usará en el backend de Fase 2 en formato Base64 URL-safe sin padding para validar `appIntegrity.certificateSha256Digest`).

### 2.2 Cuenta de servicio mínima en Google Cloud
1. Ir a Google Cloud Console (mismo proyecto vinculado) → **API y servicios → Biblioteca** y confirmar que **Google Play Integrity API** (`playintegrity.googleapis.com`) está **Habilitada**.
2. Ir a **IAM y administración → Cuentas de servicio → Crear cuenta de servicio**:
   - Nombre sugerido: `nebula-play-integrity-verifier`.
   - Rol mínimo: no requiere roles amplios de proyecto; la cuenta debe pertenecer al mismo proyecto vinculado a Play Console y usar el scope OAuth `https://www.googleapis.com/auth/playintegrity`.
   - En desarrollo local del backend (Fase 2), si se genera una clave JSON, guardarla **fuera del repositorio** (p. ej. `C:\Users\<usuario>\.nebula-secrets\play-integrity-sa.json`) y referenciarla mediante variable de entorno `GOOGLE_APPLICATION_CREDENTIALS`.

---

## 3. Matriz de decisiones para los 7 servicios

### Niveles de acción
- **`Allow` (Permitir):** uso normal sin interrupciones.
- **`Warn` (Advertir):** permite lectura local y muestra un aviso claro no intrusivo en `NebulaDialog` o en Configuración.
- **`Remediate` (Remediar):** ofrece diálogo guiado (oficial de Play Integrity cuando existe o `NebulaDialog`) y revalida al finalizar; restringe funciones en línea/protegidas hasta regularizar.
- **`Restrict` (Restringir):** bloquea funciones sensibles en línea (descarga de metadatos/etiquetas, acciones remotas protegidas) y muestra aviso de seguridad; **nunca borra ni daña documentos ni anotaciones locales del usuario**.

### Regla de combinación
Cuando varias señales reportan riesgo simultáneamente, el motor de políticas (Fase 4) aplica la acción **más severa** (`Restrict > Remediate > Warn > Allow`), acumulando todos los motivos legibles para mostrarlos con claridad al usuario y eligiendo el diálogo oficial de remediación de mayor prioridad (`GET_LICENSED` > `CLOSE_UNKNOWN_ACCESS_RISK` / `CLOSE_ALL_ACCESS_RISK`).

### 3.1 Servicio 1 · Licencias de Play (accesos no autorizados)
| Veredicto (`accountDetails.appLicensingVerdict`) | Lectura local | Funciones en línea / protegidas | Acción | Remediación / UI |
| --- | --- | --- | --- | --- |
| `LICENSED` | Permitida | Permitidas | `Allow` | Ninguna |
| `UNLICENSED` | Advertencia tras gracia | Restringidas | `Remediate` | Diálogo oficial Play `GET_LICENSED` + aviso `NebulaDialog` si el usuario cancela |
| `UNEVALUATED` | Permitida con gracia | Reintento / advertencia | `Warn` | Reintentar cuando haya sesión de Play Store y red |

### 3.2 Servicio 2 · Integridad de apps (manipulación de apps)
| Condición (`appIntegrity.appRecognitionVerdict`, paquete y certificado) | Lectura local | Funciones en línea / protegidas | Acción | Remediación / UI |
| --- | --- | --- | --- | --- |
| `PLAY_RECOGNIZED` + paquete `app.nebulareader.mobile` + digest SHA-256 oficial coincidente | Permitida | Permitidas | `Allow` | Ninguna |
| `UNRECOGNIZED_VERSION` | Permitida con aviso | Restringidas | `Restrict` | Aviso `NebulaDialog` recomendando reinstalar desde Google Play |
| Paquete o `certificateSha256Digest` distinto del oficial | Advertencia fuerte | Restringidas | `Restrict` | Aviso `NebulaDialog` de instalación no oficial / manipulada |
| `UNEVALUATED` | Permitida con gracia | Reintento | `Warn` | Revalidar al recuperar red / servicios de Play |

### 3.3 Servicio 3 · Integridad de dispositivos (dispositivos riesgosos)
| Veredicto (`deviceRecognitionVerdict`) | Lectura local | Funciones en línea / protegidas | Acción | Remediación / UI |
| --- | --- | --- | --- | --- |
| Incluye `MEETS_STRONG_INTEGRITY` o `MEETS_DEVICE_INTEGRITY` | Permitida | Permitidas | `Allow` | Ninguna |
| Solo `MEETS_BASIC_INTEGRITY` (sin `DEVICE`) | Permitida | Permitidas con aviso | `Warn` | Aviso informativo en Configuración (*Integridad básica*) |
| Ningún sello de integridad física (ni `VIRTUAL`) | Permitida con aviso | Restringidas | `Restrict` | Aviso `NebulaDialog` de dispositivo no certificado o modificado |

### 3.4 Servicio 4 · Integridad virtual (Google Play Games para PC)
| Veredicto (`deviceRecognitionVerdict`) | Lectura local | Funciones en línea / protegidas | Acción | Remediación / UI |
| --- | --- | --- | --- | --- |
| Incluye `MEETS_VIRTUAL_INTEGRITY` | Permitida | Permitidas | `Allow` | Reconocido como entorno oficial Google Play Games para PC (sin falso positivo de dispositivo riesgoso) |
| Entorno emulado sin `MEETS_VIRTUAL_INTEGRITY` ni `MEETS_DEVICE_INTEGRITY` | Permitida con aviso | Restringidas | `Restrict` | Tratado como dispositivo riesgoso no certificado |

### 3.5 Servicio 5 · Actividad reciente del dispositivo (dispositivos hiperactivos)
| Nivel (`recentDeviceActivity.deviceActivityLevel`) | Lectura local | Funciones en línea / protegidas | Acción | Remediación / UI |
| --- | --- | --- | --- | --- |
| `LEVEL_1` o `LEVEL_2` (actividad normal) | Permitida | Permitidas | `Allow` | Ninguna |
| `LEVEL_3` (actividad elevada) | Permitida | Limitadas por frecuencia | `Warn` | Enfriamiento en peticiones online (metadatos/etiquetas) |
| `LEVEL_4` (actividad anómala / abuso) | Permitida | Restringidas temporalmente | `Restrict` | Aviso `NebulaDialog` indicando límite temporal de actividad |
| `UNEVALUATED` | Permitida | Permitidas | `Allow` | Sin penalización (dispositivo/cuenta sin datos suficientes) |

### 3.6 Servicio 6 · Estado de Play Protect (malware conocido)
| Veredicto (`environmentDetails.playProtectVerdict`) | Lectura local | Funciones en línea / protegidas | Acción | Remediación / UI |
| --- | --- | --- | --- | --- |
| `NO_ISSUES` | Permitida | Permitidas | `Allow` | Ninguna |
| `NO_DATA` o `UNEVALUATED` | Permitida | Permitidas | `Allow` | Sin penalización cuando Play Protect no reporta hallazgos |
| `POSSIBLE_RISK` (Play Protect desactivado) | Permitida | Permitidas con aviso | `Warn` | Sugerir activar Google Play Protect en el dispositivo |
| `MEDIUM_RISK` (app potencialmente dañina) | Permitida con aviso | Restringidas | `Warn` / `Restrict` | Aviso `NebulaDialog` recomendando revisar Google Play Protect antes de usar funciones en línea |
| `HIGH_RISK` (malware confirmado) | Permitida con advertencia | Restringidas | `Restrict` | Aviso prioritario `NebulaDialog` para eliminar amenaza en Play Protect |

### 3.7 Servicio 7 · Riesgo de acceso a apps (apps con permisos riesgosos)
| Señal (`appAccessRiskVerdict.appsDetected`) | Lectura local | Funciones en línea / protegidas | Acción | Remediación / UI |
| --- | --- | --- | --- | --- |
| Vacío o solo `KNOWN_INSTALLED` | Permitida | Permitidas | `Allow` | Ninguna |
| `KNOWN_CAPTURING`, `KNOWN_CONTROLLING` o `KNOWN_OVERLAYS` (apps conocidas con accesibilidad/captura) | Permitida | Permitidas con aviso | `Warn` | Respetar herramientas legítimas de accesibilidad; aviso informativo si el usuario accede a claves de API en Configuración |
| `UNKNOWN_INSTALLED` (sin captura/control activo) | Permitida | Permitidas | `Allow` | Sin interrupción innecesaria |
| `UNKNOWN_CAPTURING`, `UNKNOWN_CONTROLLING` o `UNKNOWN_OVERLAYS` | Permitida tras aviso | Restringidas hasta cerrar | `Remediate` | Diálogo oficial Play `CLOSE_UNKNOWN_ACCESS_RISK` (o `CLOSE_ALL_ACCESS_RISK` si persiste riesgo activo en pantallas sensibles) |
| `UNEVALUATED` | Permitida | Permitidas | `Allow` | Sin penalización |

---

## 4. Política de lectura sin conexión y canales

1. **Lectura sin conexión con caché firmada (7 días):**
   - Al completarse una verificación válida con el servidor, el cliente guarda el veredicto firmado (con fecha `EvaluatedAtUtc` y vencimiento `ValidUntilUtc = +7 días`) en `SecureStorage`.
   - Si el usuario abre Nebula Reader sin internet y el caché firmado sigue vigente (`Now <= ValidUntilUtc`), la app permite **lectura local completa sin mostrar errores de red**.
   - Si el usuario tiene conexión y pasaron más de `24 horas` desde `EvaluatedAtUtc`, se ejecuta una revalidación silenciosa en segundo plano sin bloquear el lector.
   - Si venció la ventana de `7 días` y no hay red, la lectura local de libros ya importados se mantiene con un aviso discreto para reconectar y verificar integridad cuando sea posible; las funciones en línea requieren verificación vigente.
2. **Canal de pruebas local (`app.nebulareader.pruebas`):**
   - No está publicado en Google Play; por ello usa un proveedor explícito de desarrollo/pruebas que nunca bloquea la instalación local ni altera `app.nebulareader.mobile`.
3. **Windows (`net10.0-windows10.0.19041.0`):**
   - `IPlayIntegrityService` retorna estado `NotApplicable` con decisión `Allow`, manteniendo el código compartido idéntico sin dependencias de Android.

---

## 5. Lista de verificación en pista de pruebas internas (Fase 6)

1. **Firmar el AAB oficial `2.1.5` (`ApplicationVersion = 10`)** con el keystore de subida fuera del repositorio siguiendo exactamente el bloque **AAB oficial para Google Play** de `REGLAS_DE_COMPILACION.md`, y subirlo a **Google Play Console → Probar y publicar → Pruebas → Pruebas internas**.
2. **Configurar respuestas personalizadas de Play Integrity** en Google Play Console → **Protegido con Play → API de Play Integrity → Configuración → Pruebas** añadiendo tu cuenta de Gmail de pruebas.
3. **Instalar/actualizar `app.nebulareader.mobile` v10 desde el enlace de pruebas internas en el teléfono** (sin desinstalar ni mezclar con `app.nebulareader.pruebas`) y validar desde **Configuración → Seguridad e integridad → Revalidar ahora** y al descargar etiquetas los **7 escenarios**:
   1. **Licencia:** `LICENSED` (insignia *Verificado*) vs. `UNLICENSED` (abre diálogo nativo `GET_LICENSED`; al cancelar ofrece *Reintentar*, *Abrir Google Play* y *Continuar lectura local*).
   2. **Integridad de app:** `PLAY_RECOGNIZED` vs. `UNRECOGNIZED_VERSION` (aviso *Instalación no verificada* con enlace a Google Play y lectura local intacta).
   3. **Integridad de dispositivo:** `MEETS_DEVICE_INTEGRITY` vs. vacío (aviso *Dispositivo no certificado* sin bloquear libros locales).
   4. **Integridad virtual:** `MEETS_VIRTUAL_INTEGRITY` (insignia *Verificado* sin falso positivo).
   5. **Actividad reciente:** `LEVEL_1` vs. `LEVEL_4` (aviso *Límite temporal de actividad*).
   6. **Play Protect:** `NO_ISSUES` vs. `HIGH_RISK` (aviso *Amenaza detectada por Play Protect* con acceso a Google Play).
   7. **Riesgo de acceso a apps:** vacío vs. `UNKNOWN_CAPTURING` (abre diálogo nativo `CLOSE_UNKNOWN_ACCESS_RISK` y revalida al completarlo).
4. **Lectura sin conexión y convivencia:** activar modo avión tras una verificación válida y abrir PDF/EPUB/CBZ locales sin errores; confirmar con `adb shell pm path` la convivencia simultánea de `app.nebulareader.mobile` y `app.nebulareader.pruebas`.
5. **Confirmar tráfico en Play Console:** verificar en **Protegido con Play → API de Play Integrity** que se registren solicitudes reales en los **7 de 7 servicios activos** antes de promover `2.1.5` (v10) a producción.

---

## 6. Verificaciones de dispositivos de la ficha de Play Store (`store-listing-device-checks`)

Configuración **activada en Google Play Console** (`.../app-integrity/store-listing-device-checks`) durante las **Fases 1 y 2** de **«Evita instalaciones en dispositivos riesgosos»** (costo **\$0**):

- **Estado actual en Play Console:** **Activado (`✓`)** — *Verificaciones de dispositivos de la ficha de Play Store activadas* (**Protección de Play Store: `7 de 7 servicios activos`, 100 %**, junto con **Protección automática: `1 de 1`** y **API de Play Integrity: `7 de 7`**).
- **Condiciones aceptadas:** *Condiciones del Servicio del catálogo de dispositivos* (sin costo ni facturación).
- **Control activo en Play Console:** interruptor único binario **«Habilitar las verificaciones de dispositivos para fichas de Play Store»** en estado **Activado (`MEETS_DEVICE_INTEGRITY`)** (sin subopciones adicionales):
  1. **Desactivado (sin verificaciones):** ficha visible para todos los dispositivos admitidos, incluidos dispositivos rooteados, ROMs no certificadas y emuladores.
  2. **Activado (`MEETS_DEVICE_INTEGRITY` — nivel elegido):** la ficha de Play Store solo es visible e instalable en dispositivos Android certificados por Google Play que pasan `MEETS_DEVICE_INTEGRITY`.
- **Justificación de impacto y alcance:**
  - Google Play aplica **integridad del dispositivo (`MEETS_DEVICE_INTEGRITY`)** y **no** `MEETS_STRONG_INTEGRITY`, por lo que **no excluye** teléfonos o tabletas Android legítimos certificados aunque tengan más de un año sin parches de seguridad del fabricante.
  - Bloquea descubrimiento e instalación desde Play Store en dispositivos rooteados, manipulados, no certificados o emuladores genéricos, complementando la **Protección automática (`1 de 1`)** y la **API de Play Integrity (`7 de 7`)** ya configuradas.
  - **Instalaciones nuevas vs. usuarios existentes:** las instalaciones nuevas desde Play Store requieren `MEETS_DEVICE_INTEGRITY`. Si un usuario existente deja de cumplir `MEETS_DEVICE_INTEGRITY` tras haber instalado la app, Nebula Reader mantiene intacta su lectura local sin conexión (`AllowLocalReading = true`) y aplica las reglas graduales de la sección 3.3 (`MEETS_BASIC_INTEGRITY` → `Warn`; sin integridad → `Restrict` solo en funciones en línea).
  - **Entornos virtuales (`MEETS_VIRTUAL_INTEGRITY`) y canales locales:** la política en tiempo de ejecución reconoce `MEETS_VIRTUAL_INTEGRITY` sin falsos positivos; Windows (`net10.0-windows10.0.19041.0`) y el canal de pruebas local (`app.nebulareader.pruebas`) no se ven afectados.
