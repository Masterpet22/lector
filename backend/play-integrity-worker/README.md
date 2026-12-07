# Backend de Play Integrity · Nebula Reader (Cloudflare Workers · \$0)

Servicio HTTPS independiente (fuera del binario de Nebula Reader) que implementa la **Fase 2** de `docs/PLAN_DE_DESARROLLO.md`:

- **Cero dependencias externas** (Web Crypto API y `fetch` nativos de Cloudflare Workers y Node 20+).
- **Costo operativo \$0** en Cloudflare Workers Free (`100,000` solicitudes/día sin tarjeta de crédito).
- **Descifrado exclusivo en servidor** llamando a `https://playintegrity.googleapis.com/v1/app.nebulareader.mobile:decodeIntegrityToken` con JWT `RS256` de la cuenta de servicio de Google Cloud.
- **Validación estricta de `requestDetails`**: paquete `app.nebulareader.mobile`, coincidencia en tiempo constante de `requestHash` y frescura de `timestampMillis` (`≤ 2 minutos`).
- **Evaluación determinista de las 7 señales** de `docs/PLAY_INTEGRITY_POLITICA.md` (licencias, integridad de apps y certificado Play App Signing, integridad de dispositivos, integridad virtual Play Games para PC, actividad reciente, estado de Play Protect y riesgo de acceso a apps).
- **Firma ECDSA P-256 (`ES256`)** del sobre del veredicto (`signedEnvelope`) compatible nativamente con .NET `ECDsa.VerifyData` para verificación sin conexión en Android.
- **Anti-replay** (por hash SHA-256 del token) y **rate limiting** por IP y por dispositivo antes de consumir cuota de Google.

## Pruebas locales

```powershell
node --test backend/play-integrity-worker/test/worker.test.mjs
```

## Despliegue gratuito (\$0) en Cloudflare Workers

1. **Generar la clave privada JSON de la cuenta de servicio en Google Cloud** (guardar **fuera** del repositorio, p. ej. en `%USERPROFILE%\.nebula-secrets\play-integrity-sa.json`):
   - Google Cloud Console → proyecto `Nebula Reader Integrity` (`551098882515`) → **IAM y administración → Cuentas de servicio** → `nebula-play-integrity-verifier@nebula-reader-integrity.iam.gserviceaccount.com` → pestaña **Claves** → **Agregar clave → Crear clave nueva → JSON**.
2. **Generar el par de claves ECDSA P-256 para firmar veredictos:**
   ```powershell
   node backend/play-integrity-worker/scripts/generate-signing-keys.mjs
   ```
   - Anota la **clave pública SPKI Base64** (se incrustará en Nebula Reader en la Fase 4).
   - Copia el JSON de la **clave privada JWK** para subirlo como secreto cifrado en Cloudflare.
3. **Crear y desplegar el Worker gratuito en Cloudflare** (`https://dash.cloudflare.com`, plan **Workers Free**, sin tarjeta):
   - Con Wrangler (`npx.cmd wrangler login` y `npx.cmd wrangler deploy` desde `backend/play-integrity-worker/`), o desde el panel web de Cloudflare Workers.
   - Configura **solo estos secretos cifrados** en el Worker (nunca en `wrangler.toml` ni en Git):
     - `GOOGLE_SERVICE_ACCOUNT_JSON`: contenido completo del JSON descargado en el paso 1 (alternativamente `GOOGLE_SERVICE_ACCOUNT_EMAIL` + `GOOGLE_SERVICE_ACCOUNT_PRIVATE_KEY`).
     - `VERDICT_SIGNING_PRIVATE_KEY_JWK`: JSON privado generado en el paso 2.
4. **Verificación rápida (`GET /health`):**
   - Abre `https://nebula-play-integrity.<tu-subdominio>.workers.dev/health` y confirma:
     ```json
     {
       "ok": true,
       "service": "nebula-play-integrity",
       "packageName": "app.nebulareader.mobile",
       "configured": {
         "googleCredentials": true,
         "verdictSigningKey": true,
         "kvBacking": false
       }
     }
     ```
5. **Borrar el JSON descargado en tu PC** tras subirlo a Cloudflare (o mantenerlo exclusivamente fuera de Git).
