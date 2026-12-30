<div align="center">

<img src="website/public/assets/icon-192.png" alt="OpenPCManager Logo" width="96" height="96" />

# OpenPCManager

**Ein transparenter, ressourcenschonender, standardmäßig offline arbeitender, nachvollziehbarer und wiederherstellbarer Open-Source-PC-Manager für Windows.**

[English](README.md) · [简体中文](README.zh-Hans.md) · [繁體中文](README.zh-Hant.md) · **Deutsch**

[![Release v0.6.0](https://img.shields.io/github/v/release/web-casa/openPCManager?color=1769D2&label=Release)](https://github.com/web-casa/openPCManager/releases/tag/v0.6.0)
[![CI](https://img.shields.io/github/actions/workflow/status/web-casa/openPCManager/ci.yml?branch=main&label=CI)](https://github.com/web-casa/openPCManager/actions/workflows/ci.yml)
[![License: GPL-3.0-or-later](https://img.shields.io/badge/License-GPL--3.0--or--later-blue.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Windows-10%202004%2B%20%7C%2011%20(x64%20%2F%20ARM64)-0078D4)](https://github.com/web-casa/openPCManager/releases/latest)
[![.NET 11](https://img.shields.io/badge/.NET-11.0-512BD4)](global.json)
[![Website](https://img.shields.io/badge/Website-openpcmanager.com-0EA5E9)](https://openpcmanager.com/en/)
[![Microsoft Store](https://img.shields.io/badge/Microsoft%20Store-Herunterladen-0078D4)](https://apps.microsoft.com/detail/9N115CJ0V05T)

[Screenshots](#-screenshots) · [Funktionsübersicht](#-funktionsübersicht) · [Download](#-download--editionen) · [CLI & MCP](#-schreibgeschützte-cli-pcctl--lokaler-mcp-server) · [Architektur](#-architektur--sicherheitsmodell) · [Erstellen](#-erstellen-testen--paketieren)

<br />

<img src="docs/screenshots/hero-classic-en.png" alt="OpenPCManager Klassische Startseite (Englisch)" width="100%" />

<sub>Natives <strong>x64</strong> &amp; <strong>ARM64</strong> · English / 简体中文 / 繁體中文 / Deutsch · Helles &amp; dunkles Design</sub>

</div>

---

## ✨ Leitprinzipien & Fußabdruck

**OpenPCManager** wird von [WebCasa (web.casa)](https://web.casa) mit `C# / .NET 11 / WPF / WPF-UI` entwickelt. Zurückhaltung, Transparenz und Wiederherstellbarkeit stehen an erster Stelle:

| Kennzahl | Messergebnis |
| --- | --- |
| **Speicherverbrauch (Windows 10 2004 x64)** | Klassische Startseite im Leerlauf: **`76,7 MB`** · Info-Icon + schwebende Kugel: **`21,1 MB`** (`WorkingSetPrivate`) |
| **Speicherverbrauch (Windows 11 ARM64)** | Klassische Startseite im Leerlauf: **`96,7 MB`** · Info-Icon + schwebende Kugel: **`19,2 MB`** (`WorkingSetPrivate`) |
| **Installationsgröße (v0.6.0)** | Eigenständig: `x64` `57,0 MB` / `ARM64` `51,5 MB` · Framework-abhängig (`-fd`): **`13,8 MB`** |
| **Standard-Netzwerkverhalten** | **Keine ausgehenden Hintergrundanfragen**, keine Telemetrie, keine Werbung, kein Konto erforderlich |
| **Kerneltreiber** | **Keine** — treiberlose Hardware-Überwachung (bündelt niemals `WinRing0`) |
| **Verifizierung** | **`1.186 / 1.186`** Komponententests bestanden · x64-Echtsystemprüfung unter Win11 `26100` & Win10 `2004 (19041)` |

### Was wir bewusst ablehnen

- ❌ Riskante pauschale Registry-„Datenmüll“-Reiniger
- ❌ Aggressives Leeren des Arbeitsspeichers, das die Reaktionsgeschwindigkeit verschlechtert
- ❌ Standardmäßige Cloud-Uploads, gebündelte Werbesoftware oder Popups
- ❌ Erzwungenen Hintergrundbetrieb (Info-Icon & schwebende Kugel sind optional)
- ❌ Automatisches Deaktivieren von Windows Update oder wahllose Treiber-Updates

---

## 📸 Screenshots

> Alle folgenden Screenshots wurden mit bereinigten Beispieldaten gerendert — es werden keine persönlichen Systemdaten offengelegt. (Die Detail-Screenshots zeigen die `zh-Hans`-Oberfläche; die Benutzeroberfläche ist in allen 4 Sprachen inklusive Deutsch vollständig übersetzt.)

### 1. Klassische & Einfache Oberfläche · Hell / Dunkel

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshots/simple-home-light.png" alt="Einfache Oberfläche Startseite" width="100%" /><br />
      <sub><strong>Einfach</strong> · Aufgeräumtes Dashboard mit Fokus auf freien Speicherplatz &amp; Schnellaktionen</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshots/hero-classic-dark.png" alt="Klassische Oberfläche Dunkel" width="100%" /><br />
      <sub><strong>Klassisch (Dunkel)</strong> · Obere Symbolnavigation mit augenschonender Nachtpalette</sub>
    </td>
  </tr>
</table>

### 2. Sicherheitszentrum (6-Karten-Bento) & Transparente Bereinigung

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshots/security-hub.png" alt="Sicherheitszentrum Bento-Übersicht" width="100%" /><br />
      <sub><strong>Sicherheitszentrum</strong> · Statusbanner + 6 Module (Scan, Schutz, Baseline, Härtung, ASR, Audit)</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshots/cleanup-explain.png" alt="Transparente Bereinigung" width="100%" /><br />
      <sub><strong>Transparente Bereinigung</strong> · Zeigt Grund, Wiederherstellung, unberührte Daten &amp; <code>pcctl</code>-Befehl</sub>
    </td>
  </tr>
</table>

### 3. Schreibgeschützte Treemap-Speicheranalyse & Startzeit-Verlauf

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshots/space-treemap.png" alt="Speicheranalyse Treemap" width="100%" /><br />
      <sub><strong>Speicher-Treemap</strong> · Überspringt Analysepunkte &amp; Cloud-Platzhalter, dedupliziert Hardlinks</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshots/boot-trend.png" alt="Startzeit-Verlauf" width="100%" /><br />
      <sub><strong>Startzeit-Verlauf</strong> · Trennt Telemetriequellen mit unprivilegiertem System/Winlogon-Fallback</sub>
    </td>
  </tr>
</table>

### 4. Diagnose-Assistent · 7-Tab-Toolbox · Wiederherstellungscenter

<table>
  <tr>
    <td width="33%" align="center">
      <img src="docs/screenshots/diagnostics-wizard.png" alt="Diagnose-Assistent" width="100%" /><br />
      <sub><strong>Diagnose-Assistent</strong><br />7 Szenarien + bereinigter HTML / MD / JSON-Export</sub>
    </td>
    <td width="33%" align="center">
      <img src="docs/screenshots/toolbox-hub.png" alt="Diagnose- & Reparatur-Toolbox" width="100%" /><br />
      <sub><strong>7-Tab-Toolbox</strong><br />PE-Abhängigkeiten, Dateisperren, PATH, Hosts, Hash-Prüfung</sub>
    </td>
    <td width="33%" align="center">
      <img src="docs/screenshots/recovery-center.png" alt="Wiederherstellungscenter" width="100%" /><br />
      <sub><strong>Wiederherstellungscenter</strong><br />Quarantäne, Sicherungen &amp; Protokolle an einem Ort</sub>
    </td>
  </tr>
</table>

### 5. 9 Integrierte Designstile & Externe Theme-Pakete

<p align="center">
  <img src="docs/screenshots/themes-showcase.png" alt="Übersicht der Designstile" width="100%" /><br />
  <sub>Enthält <strong>Himmelblau</strong>, <strong>Knethaus</strong>, <strong>Schlicht</strong>, <strong>Tusche</strong>, <strong>Pixelzeit</strong>, <strong>Neonnacht</strong>, <strong>Aurora-Glas</strong>, <strong>Herbarium</strong> und <strong>Risodruck</strong> sowie sichere externe Theme-Pakete (<a href="docs/theming-guide.md">docs/theming-guide.md</a>)</sub>
</p>

### 6. Schnellmenü im Infobereich & 56px-Schwebekugel mit 4 Modi

<p align="center">
  <img src="docs/screenshots/desktop-widgets.png" alt="Infobereich-Flyout & schwebende Kugel" width="100%" /><br />
  <sub>Infobereich-Flyout (3×2 Schnellaktionen, Live-Werte, letzte Startdauer) und optionale 56px-Schwebekugel (Speicher, Netzwerk, Spiel, Übersicht — Wechsel per Mausrad)</sub>
</p>

---

## 🧩 Funktionsübersicht

| Modul | Funktionen | Rechte & Wiederherstellbarkeit |
| --- | --- | --- |
| **Sicherheitszentrum** | Bedrohungsscan, Echtzeitschutz & Firewall, VBS/HVCI/BitLocker/LSA-Baseline, 6-Punkte-Härtungsliste für Privatanwender, erweiterte Defender-Richtlinien (ASR / CFA / Ausnahmenprüfung), 30-Tage-Ereignisse & Persistenzprüfung, optionaler standardmäßig deaktivierter Multi-Engine-Nur-Lese-Scan | Lesen ohne Adminrechte; Systemänderungen nur über installierten Helper mit Sicherung & Rollback |
| **Bereinigung** | **102 kuratierte Regeln** (integriert + ECDSA-P-256-signierte Regelpakete), verständliche Erklärungen & Ausnahmen, Systemcache-Schätzung, leere Ordner & defekte Verknüpfungen | Scan → Plan → einmalige Freigabe → Handle-Prüfung; 30 Tage Quarantäne / Papierkorb |
| **Speicheranalyse** | Schreibgeschützte Treemap, Erweiterungsverteilung, große Dateien, 3-stufige Duplikatsuche (`XxHash3` + `SHA-256`), ähnliche Bilder per Wahrnehmungs-Hash, **Speicheränderungsverlauf** (30 Schnappschüsse / 5 MB), **App-Speicherverbrauch** | Strikt schreibgeschützte Scans; Löschen verschiebt in den Papierkorb und behält mind. 1 Kopie je Gruppe |
| **Apps & Laufzeiten** | Installierte Apps (echte Symbole + Export), WinGet-Updates (Versionen ignorieren & Warnung bei laufender App), offizielle Microsoft-Laufzeiten (keine losen DLL-Downloads), verwaiste Deinstaller & Reste-Vergleich | Deinstallation bleibt stets ohne Adminrechte; WinGet erfordert Bestätigung ohne stille EULA-Zustimmung |
| **Toolbox (7 Tabs)** | DLL/PE-Abhängigkeits- & Signaturprüfung, freigegebene Windows-Reparaturbox, Dateisperren-Finder (Restart Manager), schreibgeschützte `.reg`-Vorschau, Streaming-Hash-Prüfung & BYOK-DPAPI-Reputationsabfrage, asynchrone PATH-Bereinigung (Diff-Vorschau + 50 Sicherungen), strukturierter Hosts-Editor | Unklare Einträge (Zugriff verweigert / Netzwerk / nicht eingehängt / nicht aufgelöst) bleiben standardmäßig erhalten |
| **Netzwerk** | Standardmäßig offline: Adapter / Proxy / Hosts / aktive Verbindungen; auf Abruf mehrstufiger Verbindungstest, WLAN- / Traceroute-Diagnose, Firewall-Audit; reversibler DNS-Flush & Proxy-Schalter | 5-Felder-Konflikterkennung vor dem Wiederherstellen von Proxy-Einstellungen |
| **Hardware & Energie** | Treiberlose CPU- / RAM- / Mainboard- / GPU- / Akku-Gesundheit & Verläufe; installierte Edition liest S.M.A.R.T.- / NVMe-Werte bei Bedarf schreibgeschützt über den Helper | Keine Kerneltreiber; bereinigter Berichtsexport |
| **Weitere Werkzeuge** | Wiederherstellungscenter, Reste-Bereinigung, Popup-Schutz im Benutzermodus (zuerst beobachten), 5-Kategorien-Kontextmenü-Manager (`LegacyDisable`), Drittanbieter-Diensteverwaltung (nur deaktivieren, Kerndienste gesperrt), 7-Szenarien-Diagnose-Assistent, Entwicklerumgebungen (10 Toolchains / WSL / Docker / 11 Build-Caches) | Durchgängig nach dem Prinzip minimaler Rechte & Sicherung zuerst |
| **Beschleunigen & Autostart** | Schonendes Beenden von Hintergrundgruppen & Ports; Autostart-Verwaltung für Benutzer/System; **Startzeit-Verlauf** | Alle Autostart-Umschalter sind umkehrbar |

---

## 📦 Download & Editionen

Installierbar über den **[Microsoft Store](https://apps.microsoft.com/detail/9N115CJ0V05T)** oder herunterladbar über **[GitHub Releases (v0.6.0)](https://github.com/web-casa/openPCManager/releases/tag/v0.6.0)**. Voraussetzung: **Windows 10 2004 (19041) / Windows 11 oder neuer**.

| Edition | Datei / Kanal | `OpenPCManager.Helper.exe` | Geeignet für |
| --- | --- | :---: | --- |
| **Installer (empfohlen)** | `*-win-x64-setup.exe` (`57.0 MB`)<br>`*-win-arm64-setup.exe` (`51.5 MB`) | ✅ Enthalten (isolierte Erhöhung bei Bedarf) | Umkehrbare systemweite Autostart-, Kontextmenü-, PATH/Hosts- & Defender-Einstellungen |
| **Portabel** | `*-win-x64-portable.zip` (`77.9 MB`)<br>`*-win-arm64-portable.zip` (`73.0 MB`) | ❌ Ausgeschlossen (nur Benutzermodus) | Nutzung ohne Installation; Systemeinstellungen bleiben schreibgeschützt |
| **Framework-abhängig (`-fd`)** | `*-fd-setup.exe` (`13.8 MB`) / `*-fd-portable.zip` (`16.1 MB`) | Entspricht Edition | Systeme mit bereits installierter `.NET 11 Desktop Runtime` |
| **Microsoft Store (MSIX)** | `53660AlanM.openpcmanager` (Store ID [`9N115CJ0V05T`](https://apps.microsoft.com/detail/9N115CJ0V05T)) | ❌ Ausgeschlossen (Store-konform) | Microsoft-signiert mit automatischen Store-Updates ([packaging/msix/README.md](packaging/msix/README.md)) |
| **WinGet-Manifest** | `WebCasa.openPCManager` ([packaging/winget/](packaging/winget/)) | Wie Installer | Mit offiziellen `v0.6.0`-Installer-SHA256-Prüfsummen |

### Download-Integrität prüfen (PowerShell)

> Direkt-Downloads sind derzeit noch nicht kommerziell signiert, sodass Windows SmartScreen eine Warnung zu einem unbekannten Herausgeber anzeigen kann. Prüfen Sie jede Datei anhand der `SHA256SUMS.txt` im offiziellen GitHub Release:

```powershell
Get-FileHash .\openPCManager-0.6.0-win-x64-setup.exe -Algorithm SHA256
```

---

## 💻 Schreibgeschützte CLI `pcctl` & lokaler MCP-Server

`pcctl.exe` gibt bereinigtes JSON aus (maskiert Benutzernamen und vollständige Pfade standardmäßig) für schreibgeschützte Prüfungen und Vorschläge — es kann **niemals** Änderungen genehmigen, Einstellungen anpassen oder Dateien löschen:

```powershell
pcctl scan
pcctl clean inspect --scan-id <id> --candidate-id <id>
pcctl plan --scan-id <id> --free-gb 20
pcctl health
pcctl network
pcctl hardware
pcctl audit
```

### Lokaler schreibgeschützter MCP-Server (`stdio`, 16 Werkzeuge)

Details finden Sie unter [docs/mcp.md](docs/mcp.md) und [docs/schema/pcctl.schema.json](docs/schema/pcctl.schema.json):

```json
{
  "mcpServers": {
    "openpcmanager": {
      "command": "C:\\Program Files\\openPCManager\\pcctl.exe",
      "args": ["mcp"]
    }
  }
}
```

Verfügbare Werkzeuge: `get_system_health`, `list_clean_rules`, `list_recent_scans`, `run_clean_scan`, `inspect_clean_candidate`, `propose_clean_plan`, `list_startup_items`, `list_installed_apps`, `get_network_status`, `get_hardware_health`, `get_defender_exclusions`, `get_firewall_summary`, `get_defender_events`, `get_persistence_audit`, `get_power_diagnostics`, `get_system_audit`.

---

## 🏗️ Architektur & Sicherheitsmodell

```text
openPCManager/
├── src/OpenPCManager.App       # WPF-Oberfläche (Klassisch & Einfach, 9 Stile, Flyout, 56px-Kugel, 4-Sprachen-.resx)
├── src/OpenPCManager.Core      # Reine Domänenlogik (Regeln, ApprovalGate, Pläne, Snapshots, Sicherungsmodelle)
├── src/OpenPCManager.Windows   # Windows-API-Integration (Scanner, Defender/WMI, Netzwerk, Hardware, Restart Manager)
├── src/OpenPCManager.Helper    # Isolierter Helper mit Adminrechten (nur Installer; festes Program Files + Named Pipe)
├── src/OpenPCManager.Cli       # Schreibgeschützte pcctl-CLI & stdio-MCP-Server (16 schreibgeschützte Werkzeuge)
├── tests/OpenPCManager.Tests   # 1.186 automatisierte Komponenten- & Regressionstests
├── website/ & website-fluent/  # Zweisprachige statische Website openpcmanager.com & Assets
└── packaging/                  # Microsoft-Store-MSIX-Vorlage & WinGet-1.9.0-Manifeste
```

### Einheitliche Sicherheits-Pipeline

```text
Aktuellen Zustand lesen → Plan erstellen → Diff & Auswirkung zeigen → Einmalige Freigabe (ApprovalGate)
   → Dateihandle / Live-Wert erneut prüfen → Sicherung erstellen & zurücklesen → Ausführen → Im Wiederherstellungscenter protokollieren
```

---

## 🔧 Erstellen, Testen & Paketieren

### Voraussetzungen

- Windows 10 2004 (19041) oder neuer (`x64` / `ARM64`)
- [.NET SDK 11.0.101](global.json)
- Optional: [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`ISCC.exe`) und Windows SDK (`makeappx.exe`)
- Optional: Node.js 24 (Prüfung der statischen Website)

```powershell
# Klonen inkl. Submodul für den Regel-Parser
git clone --recurse-submodules https://github.com/web-casa/openPCManager.git
# Oder nachträglich initialisieren:
git submodule update --init

# Wiederherstellen, warnungsfreier Release-Build & vollständige Test-Suite
dotnet restore OpenPCManager.slnx
dotnet build OpenPCManager.slnx -c Release --no-restore /warnaserror
dotnet test OpenPCManager.slnx -c Release --no-build

# Desktop-App starten
dotnet run --project src/OpenPCManager.App

# Vollständige 8-Paket-Release-Matrix + SHA256SUMS.txt erstellen
powershell -ExecutionPolicy Bypass -Command "& { .\tools\publish.ps1 -Rid @('win-x64','win-arm64') -AppVersion 0.6.0 -IncludeInstallerStage -IncludeFrameworkDependent -PackageRelease }"

# Dual-Arch-Microsoft-Store-MSIX erstellen (ohne Helper)
powershell -ExecutionPolicy Bypass -File tools/package-msix.ps1 -AppVersion 0.6.0

# Automatisierter UI-Rauchtest mit temporären Testdaten
powershell -ExecutionPolicy Bypass -File tools/ui-smoke.ps1 -Exe artifacts/win-x64/openPCManager.exe
```

<details>
<summary><strong>Entwicklungs- & Screenshot-CLI-Parameter (in installierten und Store-Versionen deaktiviert)</strong></summary>

- `--shell Simple|Classic`: Zwischen Einfacher und Klassischer Oberfläche wählen
- `--theme System|Light|Dark`: Helles / dunkles Design erzwingen
- `--style sky-blue|clay|flat|ink|pixel|neon|aurora|botanical|riso`: Integrierten Designstil auswählen
- `--lang en|zh-Hans|zh-Hant|de|pseudo`: Oberflächensprache festlegen
- `--page <name>`: Beim Start direkt zu einer Seite springen (z. B. `Home`, `Security`, `Cleanup`, `Space`, `Startup`, `Diagnostics`, `Toolbox`, `History`)
- `--open palette|confirm|result|scan|preview|spacescan|largescan|dupscan|netprobe|netconn|hwstorage|hwbattery|boot|appstorage|tray|monitor`: Bestimmten Dialog oder Bereich öffnen
- `--mode Memory|Network|Game|Overview`: Modus der schwebenden Kugel in Kombination mit `--open monitor`
- `--size 1280x800`: Fenstergröße festlegen
- `--scan-root <verzeichnis>`: Scans auf einen isolierten Ordner unter `%LocalAppData%\Temp` mit `.openpcmanager-test-root`-Marker beschränken
- `--settings <datei>`: Temporäre Einstellungsdatei verwenden
- `--screenshot <png>`: Offscreen als PNG rendern und beenden

</details>

---

## 📚 Dokumentation & Links

- [Änderungsprotokoll (CHANGELOG.md)](CHANGELOG.md)
- [Datenschutzerklärung (PRIVACY.md)](PRIVACY.md)
- [Sicherheitsrichtlinie (SECURITY.md)](SECURITY.md)
- [Drittanbieter-Hinweise & Danksagungen (THIRD-PARTY-NOTICES.md)](THIRD-PARTY-NOTICES.md)
- [MCP-Anleitung (docs/mcp.md)](docs/mcp.md) · [Bereinigungsregeln (docs/rules.md)](docs/rules.md) · [Theme-Paket-Anleitung (docs/theming-guide.md)](docs/theming-guide.md)
- [Produktionsschlüssel für Regelpakete (docs/rulepack-production-keys.md)](docs/rulepack-production-keys.md) · [Roadmap (docs/roadmap.md)](docs/roadmap.md)

---

## 📄 Lizenz & Urheberrecht

- Entwickelt und gepflegt von **[WebCasa (web.casa)](https://web.casa)** · Offizielle Website: **[openpcmanager.com](https://openpcmanager.com/en/)**.
- Lizenziert unter **[GPL-3.0-or-later](LICENSE)**; angepasste Winapp2-Regeldaten stehen unter CC-BY-SA-4.0 (siehe [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)).
- OpenPCManager ist ein unabhängiges Open-Source-Projekt und steht in keiner Verbindung zu Microsoft oder Microsoft PC Manager. Windows ist eine Marke von Microsoft.
