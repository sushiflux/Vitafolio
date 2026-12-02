# Changelog (Nightly)

**[English](#english) · [Deutsch](#deutsch)**

---

<a name="english"></a>
## English

## v2026.12.17.11.7527 (α) · 2026-12-02 · Docker

### Sign-in and accounts
- ✨ **New:** If the admin created your account or reset your password, you first choose your own password at the next sign-in before you can continue.
- 🔄 **Change:** Your own password now needs at least 8 characters instead of 12, including the password of the admin account.

### 🛠️ For admins

**App administration**
- 🔄 **Change:** When you create an account or reset a password, an initial password of 6 characters is now enough. Until the person has chosen their own password, the account list shows "Initial password".
- 🔧 **Fix:** The container log (on Unraid: Docker → Vitafolio → Logs) no longer writes several lines for every request, so the setup code stays visible after the first start. If you need these lines, turn them back on with an environment variable (see the manual).
- 🔒 **Security:** An initial password is valid for 7 days. After that it can no longer be used to sign in, the account list shows "Initial password expired", and you set a new one.
- 🔒 **Security:** Failed attempts on an account with an initial password are now counted together from all addresses: after 20 failed attempts in 15 minutes the account is locked for a while. Setting a new initial password lifts the lock at once.

## v2026.12.16.5.90 (α) · 2026-12-02 · Docker, Windows Desktop

### 🛠️ For admins

**App administration**
- 🔧 **Fix:** On Unraid, the Docker tab now shows the Vitafolio icon. Until now the picture stayed empty.

## v2026.12.15.8.1466 (α) · 2026-12-02 · Docker, Windows Desktop

### General
- 🔄 Technical foundation updated.

### 🛠️ For admins

**App administration**
- 🔒 **Security:** Re-enabling a disabled admin account now asks for your password (and your two-factor code, if set up), just like making an account an admin.

## v2026.12.14.5.331 (α) · 2026-12-01 · Docker, Windows Desktop

### 🛠️ For admins

**App administration**
- 🔧 **Fix:** After an update of the Windows program, Vitafolio now moves your data to the new folder even when another program (for example a virus scanner) is still briefly accessing it. The message "Your data could not be moved" only appears if it still fails after several attempts; the data then stays in the old place, and the next start tries again.

## v2026.12.13.0.145 (α) · 2026-12-01 · Docker, Windows Desktop

- ✨ **New:** Vitafolio is a free app for job applications, as a Windows program and as a Docker container for your own server (Unraid, NAS, Linux): you enter your details once in the master profile, and from them come your CV, cover letter, cover sheet and the whole application portfolio as a PDF or Word file, in 18 designs.
- ✨ **New:** For each application you decide what goes into the CV (with a suggestion that fits the job), follow its progress on the application board and download the finished PDFs on the "Export" page, one at a time or all together.
- ✨ **New:** Every person has their own account with a password and optional two-factor sign-in and sees only their own data; an admin account manages accounts, backups and updates without holding any application data itself.
- ✨ **New:** AI help is optional (your own key, a local model, or copy and paste); a guide, a short introduction, hints on every page and a manual in German and English help you get started.

---

<a name="deutsch"></a>
## Deutsch

## v2026.12.17.11.7527 (α) · 2026-12-02 · Docker

### Anmeldung und Konten
- ✨ **Neu:** Hat der Admin Ihr Konto angelegt oder Ihr Passwort zurückgesetzt, legen Sie bei der nächsten Anmeldung zuerst ein eigenes Passwort fest, bevor es weitergeht.
- 🔄 **Geändert:** Ein eigenes Passwort braucht jetzt mindestens 8 statt 12 Zeichen, auch das des Admin-Kontos.

### 🛠️ Für Admins

**App-Administration**
- 🔄 **Geändert:** Beim Anlegen eines Kontos und beim Zurücksetzen eines Passworts reicht jetzt ein Erstpasswort mit 6 Zeichen. Bis die Person ein eigenes Passwort festgelegt hat, steht in der Kontenliste „Erstpasswort“.
- 🔧 **Behoben:** Das Container-Protokoll (unter Unraid: Docker → Vitafolio → Logs) schreibt nicht mehr für jede Anfrage mehrere Zeilen. So bleibt der Einrichtungscode nach dem ersten Start sichtbar. Wer diese Zeilen braucht, schaltet sie mit einer Umgebungsvariablen wieder ein (siehe Handbuch).
- 🔒 **Sicherheit:** Ein Erstpasswort gilt 7 Tage. Danach ist die Anmeldung damit nicht mehr möglich, die Kontenliste zeigt „Erstpasswort abgelaufen“, und Sie vergeben ein neues.
- 🔒 **Sicherheit:** Fehlversuche bei einem Konto mit Erstpasswort zählen jetzt von allen Adressen zusammen: Nach 20 Fehlversuchen in 15 Minuten ist das Konto vorübergehend gesperrt. Ein neues Erstpasswort hebt die Sperre sofort auf.

## v2026.12.16.5.90 (α) · 2026-12-02 · Docker, Windows Desktop

### 🛠️ Für Admins

**App-Administration**
- 🔧 **Behoben:** Unter Unraid zeigt der Docker-Reiter jetzt das Vitafolio-Symbol. Bisher blieb dort das Bild leer.

## v2026.12.15.8.1466 (α) · 2026-12-02 · Docker, Windows Desktop

### Allgemein
- 🔄 Technische Grundlage aktualisiert.

### 🛠️ Für Admins

**App-Administration**
- 🔒 **Sicherheit:** Ein deaktiviertes Admin-Konto wieder zu aktivieren, verlangt jetzt Ihr Passwort (und, falls eingerichtet, Ihren Zwei-Faktor-Code), so wie schon das Ernennen eines neuen Admins.

## v2026.12.14.5.331 (α) · 2026-12-01 · Docker, Windows Desktop

### 🛠️ Für Admins

**App-Administration**
- 🔧 **Behoben:** Nach einem Update des Windows-Programms zieht Vitafolio Ihre Daten auch dann in den neuen Ordner um, wenn ein anderes Programm (zum Beispiel ein Virenscanner) kurz noch darauf zugreift. Die Meldung „Ihre Daten konnten nicht verschoben werden“ erscheint nur noch, wenn es nach mehreren Versuchen nicht klappt; die Daten bleiben dann am alten Ort, und der nächste Start versucht es erneut.

## v2026.12.13.0.145 (α) · 2026-12-01 · Docker, Windows Desktop

- ✨ **Neu:** Vitafolio ist eine freie App für Bewerbungen, als Windows-Programm und als Docker-Container für den eigenen Server (Unraid, NAS, Linux): Sie pflegen Ihre Angaben einmal im Stammprofil, und daraus entstehen Lebenslauf, Anschreiben, Deckblatt und die ganze Bewerbungsmappe als PDF oder Word-Datei, in 18 Designs.
- ✨ **Neu:** Je Bewerbung legen Sie fest, was in den Lebenslauf kommt (mit einem Vorschlag passend zur Stelle), verfolgen den Stand im Bewerbungs-Board und laden die fertigen PDFs auf der Seite „Export“ einzeln oder gesammelt herunter.
- ✨ **Neu:** Jede Person hat ein eigenes Konto mit Passwort und freiwilliger Zwei-Faktor-Anmeldung und sieht nur ihre eigenen Daten; ein Admin-Konto verwaltet Konten, Sicherungen und Updates, ohne selbst Bewerbungsdaten zu haben.
- ✨ **Neu:** KI-Hilfe ist freiwillig (eigener Schlüssel, lokales Modell oder Kopieren und Einfügen); ein Ratgeber, eine kurze Einführung, Hinweise auf jeder Seite und ein Handbuch auf Deutsch und Englisch helfen beim Einstieg.
