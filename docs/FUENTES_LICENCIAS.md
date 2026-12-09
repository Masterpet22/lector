# Licencias y atribuciones de fuentes tipográficas (Nebula Reader)

Todas las fuentes incrustadas en `NebulaReader/Resources/Fonts/` se distribuyen de forma gratuita (\$0) bajo la licencia **SIL Open Font License 1.1 (OFL-1.1)** o **Apache 2.0**, apta para distribución comercial en Google Play y Windows sin conexión:

| Fuente | Archivo en `Resources/Fonts/` | Autor / Proyecto | Licencia |
| --- | --- | --- | --- |
| **Open Sans** | `OpenSans-Regular.ttf`, `OpenSans-Semibold.ttf` | Steve Matteson / Google Fonts | SIL OFL 1.1 |
| **Literata** | `Literata-Regular.ttf` | TypeTogether / Google Fonts | SIL OFL 1.1 |
| **Merriweather** | `Merriweather-Regular.ttf` | Sorkin Type / Google Fonts | SIL OFL 1.1 |
| **Inter** | `Inter-Regular.ttf` | Rasmus Andersson / Google Fonts | SIL OFL 1.1 |
| **Atkinson Hyperlegible** | `AtkinsonHyperlegible-Regular.ttf` | Braille Institute / Google Fonts | SIL OFL 1.1 |
| **OpenDyslexic** | `OpenDyslexic-Regular.otf` | Abbie Gonzalez (OpenDyslexic) | SIL OFL 1.1 |
| **JetBrains Mono** | `JetBrainsMono-Regular.ttf` | JetBrains s.r.o. | SIL OFL 1.1 |

Las familias genéricas `Serif`, `Sans-serif` y `Monospace` utilizan las tipografías nativas del sistema operativo del dispositivo sin redistribuir archivos propietarios (p. ej. Georgia/Arial/Consolas en Windows y Noto Serif/Roboto/DroidSansMono en Android).

**Nota técnica sobre subconjuntos (*subsetting*):** `Inter-Regular.ttf`, `Literata-Regular.ttf`, `Merriweather-Regular.ttf` y `JetBrainsMono-Regular.ttf` se optimizaron con `fontTools.subset` conservando intactas todas las tablas de nombres, autoría, licencia SIL OFL 1.1, características OpenType/kerning (`--layout-features=*`) y cobertura completa de latín básico, español/europeo (`Latin-1`, `Latin Extended-A/B/Additional`), puntuación tipográfica, moneda, flechas, operadores matemáticos y dibujo de cajas (reduciendo 673 KB en activos y carga base64 en WebView).
