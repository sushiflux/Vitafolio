# Vitafolio – Marke

Die Marke besteht aus SVG-Dateien, Schrift ist in Pfade umgewandelt. Nicht von Hand bearbeiten. Die einzige Ausnahme ist `logo-512.png`, die aus `logo.svg` erzeugt wird.

## Dateien

- `logo.svg` – das Logo. Immer mit seiner Fläche, auf hellem wie dunklem Grund gleich. Nie umfärben, nie ohne Fläche verwenden.
- `logo-512.png` – dasselbe Logo als PNG, 512 x 512 Pixel mit durchsichtigen Ecken. Das ist das Symbol der Unraid-Vorlage (`unraid/vitafolio.xml`): Unraid legt das Bild unter dem Namen einer PNG-Datei ab und zeigt eine SVG-Datei dort nicht an. Wird mit `.\scripts\build-icon.ps1` aus `logo.svg` erzeugt (zusammen mit `src/Cv.Desktop/Assets/app.ico`) und ist eingecheckt; nach jeder Änderung am Logo das Skript neu laufen lassen. Nicht von Hand bearbeiten.
- `wordmark.svg` (heller Grund) / `wordmark-dark.svg` (dunkler Grund) – Logo und Name in einem: das Logo-Zeichen ist der erste Buchstabe.

## Farben

| Rolle | Hell | Dunkel |
|---|---|---|
| Schrift | `#14213D` | `#F3EEE2` |
| Akzent (Gold) | `#A27420` | `#D9AE57` |
| Zeichen, zweite Fläche | `#B8872A` | `#D9AE57` |
| Logo-Fläche (Verlauf) | `#2B4170` → `#12203D` | gleich |

## Schrift

Outfit SemiBold – SIL Open Font License 1.1.

## Regeln

- Mindestgröße des Logos: 16 px.
- Freiraum um Logo und Wortmarke: mindestens ein Viertel der Logohöhe.
- Wortmarke auf hellem Grund: `wordmark.svg`, auf dunklem Grund: `wordmark-dark.svg`.
