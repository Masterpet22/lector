# Reglas de desarrollo · Conformidad continua con Google Play Console (Nebula Reader)

Estas reglas son de cumplimiento obligatorio al añadir funciones, actualizar paquetes o refactorizar **Nebula Reader** (`app.nebulareader.mobile` en Android y `net10.0-windows10.0.19041.0` en Windows). Complementan a `REGLAS_DE_COMPILACION.md` (identidades, firma y canales) y `PLAY_INTEGRITY_POLITICA.md` (matriz de los 7 servicios).

---

## 1. Borde a borde (Edge-to-Edge) y Android 15 / SDK 35+

Para evitar las advertencias de Google Play Console (*«Es posible que la pantalla de borde a borde no se muestre para todos los usuarios»* y *«Tu app usa APIs o parámetros obsoletos para la pantalla de borde a borde»*):

1. **No usar APIs obsoletas ni reintroducir `LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES`:**
   - **Prohibido** volver a llamar a `AndroidX.Activity.EdgeToEdge.Enable(...)` en `MainActivity` (arrastra `androidx.activity.EdgeToEdgeApi28` y hace que R8 genere un helper sintético con `LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES`).
   - **Prohibido** declarar `shortEdges`, `windowOptOutEdgeToEdgeEnforcement` o colores opacos de barras de sistema en `styles.xml` o en código para API 35+.
   - Toda configuración de ventana borde a borde en Android debe pasar exclusivamente por `NebulaReader/Platforms/Android/AndroidEdgeToEdge.cs` (`WindowCompat.SetDecorFitsSystemWindows(window, false)`, barras transparentes y `LayoutInDisplayCutoutMode.Always` únicamente en API `< 35`, e iconos claros mediante `WindowInsetsControllerCompat`).
2. **Áreas seguras obligatorias en cada pantalla y diálogo nuevo:**
   - Toda `ContentPage` estándar de Android debe fijar `SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.Container)` sobre fondo `#08070E`.
   - Si una página dibuja a pantalla completa (`SafeAreaEdges.None`, como `ReaderPage`), todos sus HUD, paneles laterales, barras flotantes y botones deben respetar `AndroidSafeArea.Current` (`Left`, `Top`, `Right`, `Bottom`) en vertical, horizontal, muesca (*display cutout*) y barra de navegación (gestos y 3 botones).
   - Todo diálogo modal debe construirse con `NebulaDialog` (o `SafeAreaLayoutMath`) para respetar áreas seguras y la altura del teclado virtual (`ImeBottom`).
3. **Pantalla completa sincronizada:**
   - Cualquier cambio en `FullScreenService.Android.cs` debe conservar `WindowCompat.SetDecorFitsSystemWindows(window, false)`, reaplicar iconos claros (`AndroidEdgeToEdge.ApplyDarkSystemBarAppearance`) y disparar `AndroidSafeArea.RequestRefresh(window)`.

---

## 2. Google Play Integrity (7 de 7 servicios), privacidad y modo sin conexión

Para mantener al 100 % **Protegido con Play** (*Protección automática 1/1*, *API de Play Integrity 7/7* y *Protección de Play Store 7/7*) con costo operativo **\$0**:

1. **Descifrado exclusivo en servidor y cero secretos en el cliente:**
   - Nunca descifrar tokens de Play Integrity en el cliente ni guardar cuentas de servicio, claves privadas (`VERDICT_SIGNING_PRIVATE_KEY_JWK`), keystores, `.env` o `.dev.vars` dentro del repositorio ni del APK/AAB.
   - El backend (`backend/play-integrity-worker/`) debe permanecer siempre fuera de `NebulaReader/` y nunca exponer el payload bruto de Google ni credenciales en respuestas o logs.
   - Nunca escribir tokens de Play Integrity ni claves de API en `DiagnosticLog` ni mostrarlos en la UI.
2. **Lectura local sin conexión siempre protegida:**
   - Ningún veredicto de Play Integrity ni la ausencia de internet pueden bloquear, retrasar ni dañar la apertura o el progreso de libros locales (`PDF`, `EPUB`, `CBZ`, `CBR`).
   - Las restricciones y diálogos de remediación (`GET_LICENSED`, `CLOSE_UNKNOWN_ACCESS_RISK`, `CLOSE_ALL_ACCESS_RISK` y `NebulaDialog`) se aplican únicamente a ámbitos protegidos/en línea (`OnlineMetadata`, `BackupTransfer`, `SensitiveSettings`) a través de `IPlayIntegrityRemediationFlow`.
   - Conservar siempre la verificación criptográfica `ES256` (`PlayIntegrityPolicyEngine.VerifySignedEnvelope`) del caché guardado en `SecureStorage`, la ventana de gracia sin conexión de 7 días y el reconocimiento sin falsos positivos de `MEETS_VIRTUAL_INTEGRITY` (Google Play Games para PC).
3. **Identificadores y privacidad:**
   - Prohibido leer identificadores persistentes de hardware (`IMEI`, `SSAID`, dirección MAC) para control de abuso o diagnóstico; utilizar únicamente el identificador aleatorio anónimo por instalación (`PlayIntegrityBackendClient.GetOrCreateAnonymousInstallId`).

---

## 3. R8, Trimming, JNI y requisitos técnicos del App Bundle (16 KB / 4 ABI / Target SDK)

Para evitar cierres en Release R8 y rechazos o advertencias técnicas en Play Console:

1. **Compilación limpia obligatoria en Release R8:**
   - Ejecutar siempre `dotnet clean` antes de `dotnet publish` en Release R8 (tanto en `releases/pruebas` como en el AAB oficial). Las compilaciones incrementales de R8 tras tocar `proguard.cfg` o recursos pueden dejar `aapt_rules.txt` obsoletos y provocar `ClassNotFoundException` en arranque (p. ej. `FitWindowsFrameLayout`).
2. **Reglas `proguard.cfg` protegidas (`NebulaReader/Platforms/Android/proguard.cfg`):**
   - No eliminar las reglas `-keep` de:
     - Callbacks JNI propios (`ReaderPage_ChoreographerFrameCallback`, `PlayIntegrityService_PlayIntegrityGmsTaskListener` y cualquier nuevo listener Java/JNI que se añada).
     - SDK de Play Integrity y tareas GMS (`com.google.android.play.core.integrity.**`, `com.google.android.gms.tasks.**`).
     - `MAUI SecureStorage` (`androidx.security.crypto.**` y `com.google.crypto.tink.**`), imprescindibles para que R8 no ofusque `EncryptedSharedPreferences$PrefKeyEncryptionScheme.AES256_SIV`.
3. **Código compatible con `PublishTrimmed=true`:**
   - En servicios nuevos que serialicen/deserialicen JSON en Release, evitar reflexión sin anotaciones (`JsonSerializer.Serialize<T>` directo) y preferir `Utf8JsonWriter` / `JsonDocument` o `JsonSerializerContext` generado en compilación.
4. **Compatibilidad con 16 KB, 4 ABI y `targetSdk`:**
   - Antes de añadir o actualizar cualquier paquete NuGet con librerías nativas `.so` en Android, verificar que mantenga compatibilidad con **páginas de memoria de 16 KB**, soporte las **4 ABI** (`arm64-v8a`, `armeabi-v7a`, `x86`, `x86_64`) y sea compatible con el `targetSdk` vigente (`36`, `minSdk 24`).

---

## 4. Permisos, facturación y aislamiento multiplataforma

1. **Mínimo privilegio en `AndroidManifest.xml`:**
   - No agregar permisos de Android que no sean estrictamente necesarios para una función activa.
   - No agregar la biblioteca ni el permiso `com.android.vending.BILLING` mientras Nebula Reader sea gratuita sin compras integradas ni suscripciones (evita declarar *«Contiene compras en la app»* y alertas de *Protección de Facturación Play*).
2. **Aislamiento de Windows y del canal de pruebas:**
   - Toda referencia NuGet o código exclusivo de Android en `NebulaReader.csproj` debe ir condicionada a `$([MSBuild]::GetTargetPlatformIdentifier('$(TargetFramework)')) == 'android'`.
   - Windows (`net10.0-windows10.0.19041.0`) debe compilar siempre con `0` advertencias y `0` errores, manteniendo implementaciones seguras sin bloquear el flujo de escritorio.
   - Nunca compilar ni instalar pruebas locales con `app.nebulareader.mobile`; usar siempre `app.nebulareader.pruebas` (`--artifacts-path releases/pruebas`) según `REGLAS_DE_COMPILACION.md`.
3. **Versionado coherente:**
   - Incrementar `ApplicationVersion` en cada subida a Play Console (`+1` mínimo sobre la última versión publicada).
   - Usar `ApplicationDisplayVersion` con criterio SemVer (`X.Y.0` para bloques de nuevas funciones visibles al usuario; `X.Y.Z` para correcciones puntuales).

---

## 5. Lista de verificación obligatoria antes de cada subida a Google Play Console

Antes de firmar y subir un nuevo AAB oficial (`app.nebulareader.mobile`):

- [ ] **Pruebas automatizadas en verde:** `dotnet test NebulaReader.Tests/NebulaReader.Tests.csproj` y `node --test backend/play-integrity-worker/test/worker.test.mjs` con `0` fallos.
- [ ] **Compilaciones limpias (`0` advertencias, `0` errores):** Windows `Release`, APK `Release` R8 de pruebas (`app.nebulareader.pruebas`) y AAB oficial (`dotnet clean` + `dotnet publish`).
- [ ] **Auditoría R8/DEX:** confirmar en `mapping.txt` que no reaparece `androidx.activity.EdgeToEdgeApi` (ni `LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES`) y que siguen conservados `IntegrityManagerFactory`, `PlayIntegrityService_PlayIntegrityGmsTaskListener` y `androidx.security.crypto`.
- [ ] **Prueba real en dispositivo físico (`app.nebulareader.pruebas`):** revisar vertical, horizontal, muesca, pantalla completa, `NebulaDialog`, `SettingsPage` (sin errores de `SecureStorage` y con *Seguridad e integridad* visible), `logcat` sin errores de la app y convivencia intacta con `app.nebulareader.mobile`.
- [ ] **Validación estructural del AAB firmado:** verificar dentro del `.aab` exacto a subir las 4 ABI (`arm64-v8a`, `armeabi-v7a`, `x86`, `x86_64`), `r8.json`, `proguard.map` y los 4/4 símbolos nativos (`libxamarin-app.so.sym`).
- [ ] **Revisión en Play Console tras subir a Pruebas internas:** comprobar *Tamaño de página de 16 KB*, *Para tu próxima versión* sin nuevas advertencias de borde a borde/APIs obsoletas y *Protegido con Play* al 100 % antes de promover a producción.
