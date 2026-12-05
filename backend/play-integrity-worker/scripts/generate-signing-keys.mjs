import { generateVerdictKeyPair } from "../src/crypto.mjs";

const keys = await generateVerdictKeyPair();

console.log("=== Clave PÚBLICA ECDSA P-256 (segura para incrustar en Nebula Reader - Fase 4) ===");
console.log("\nSPKI Base64 (una línea, para .NET ECDsa.ImportSubjectPublicKeyInfo):");
console.log(keys.publicSpkiBase64);
console.log("\nSPKI PEM:");
console.log(keys.publicSpkiPem);

console.log("\n=== Clave PRIVADA JWK (SECRETO: subir SOLO a Cloudflare Workers como VERDICT_SIGNING_PRIVATE_KEY_JWK) ===");
console.log("NUNCA guardes ni subas esta clave a Git ni dentro del APK/AAB:\n");
console.log(JSON.stringify(keys.privateJwk));
