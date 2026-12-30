# LANbuddy

Windows-Programm für LAN-Partys: Netzwerk einrichten und Dateien oder ganze Ordner austauschen.

## Funktionen

![Download](Screenshots/Download.png)  

![Download](Screenshots/AdapterConfiguration.png)  

![Download](Screenshots/Networkdiagnosis.png)  


- Findet andere Computer mit LANbuddy automatisch im Netzwerk (UDP-Broadcast, Port 45454)
- Teilen: Dateien oder Ordner in das Fenster ziehen
- Kopieren: Einträge herausziehen oder über „Speichern unter ...“ sichern
- Ethernet-Adapter und IP-Einstellungen ändern (Administratorrechte erforderlich)
- Einfacher DHCP-Server für isolierte Switches ohne Router
- Netzwerkdiagnose mit Geschwindigkeitstest
- Oberfläche auf Deutsch und Englisch

## Schnellstart

1. LANbuddy auf allen Computern im selben Netzwerk starten.
2. Falls die Windows-Firewall nachfragt, den Zugriff im lokalen Netzwerk erlauben.
3. Dateien oder Ordner in das Fenster ziehen.

Den DHCP-Server nur in einem isolierten Netz ohne Router oder anderen DHCP-Server verwenden.

## Selbst bauen

Voraussetzung: Windows und .NET 8 SDK.

```powershell
packaging\Build.cmd 1.0.0
```

Programm und Installer liegen danach unter `dist\1.0.0\win-x64`.

## Sicherheit

Übertragungen sind **nicht verschlüsselt** und es gibt **keine Anmeldung**. Nur in vertrauenswürdigen Netzen verwenden und keine Ports ins Internet weiterleiten.

## English

LANbuddy is a Windows app for LAN parties: automatic discovery, drag and drop sharing of files and folders, network adapter and IP settings, a simple DHCP server, diagnostics and speed test. Transfers are **not encrypted or authenticated**, so use trusted networks only.
