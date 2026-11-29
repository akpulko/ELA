# ELA für Windows · lokale C#-App

ELA ist eine WPF-Desktop-App. Die Oberfläche läuft eingebettet in WebView2. Antworten erzeugt lokal Ollama mit dem installierten Modell `qwen3.5:4b`. Chatnachrichten werden dabei nicht an Gemini oder einen anderen KI-Server gesendet. Ollama hält das Modell nach einer Anfrage noch 30 Sekunden im Speicher und lädt es danach aus, um den RAM-Verbrauch zu begrenzen.

## Voraussetzungen

- Windows 10 oder neuer
- Microsoft Edge WebView2 Runtime
- Ollama für Windows, gestartet und über `http://127.0.0.1:11434` erreichbar
- Modell `qwen3.5:4b` in Ollama

ELA prüft beim Start automatisch, ob Ollama und das Modell erreichbar beziehungsweise installiert sind. Der Chat wird gestreamt und hat bis zu fünf Minuten Zeit für eine lokale Antwort.

Unter **Einstellungen** kannst du zwischen Neonorange, Neonblau, Kupfer und Neonrot wählen. Der Farbstil bleibt nach einem Neustart erhalten; die Oberfläche behält ihren schwarzen Hintergrund und ihr Layout. Die Begrüßung auf der Startansicht ist entfernt, damit der Hologramm-Globus frei sichtbar bleibt.

## Websuche

Die optionale Suche verwendet DuckDuckGo. Sie lässt sich über `⌕ WEB` für die nächste Nachricht einschalten; Fragen zu Wetter, Nachrichten und anderen aktuellen Themen lösen sie automatisch aus. Dabei wird die Suchanfrage an DuckDuckGo gesendet. Wetterfragen gehen automatisch an Open-Meteo und werden mit Ort, Datum, Wetterlage, Temperaturbereich und Niederschlagswahrscheinlichkeit konkret beantwortet. Dafür ist kein kostenpflichtiger API-Schlüssel nötig; der Ort muss in der Frage stehen. Andere Websuchen liefern Titel, Auszüge und Links an das lokale Qwen-Modell zur Zusammenfassung. Ist Ollama nicht erreichbar, zeigt ELA die Treffer als normale Webtreffer und kennzeichnet ausdrücklich, dass keine KI-Zusammenfassung vorliegt.

## Erste PC-Aktion

ELA kann derzeit Rechner, Editor, Datei-Explorer, Paint, Microsoft Edge, Chrome, Firefox, Task-Manager und Windows-Einstellungen öffnen, wenn du das ausdrücklich anforderst. Bei einer ausdrücklichen Bildbitte erzeugt das lokale Qwen-Modell einen Zeichenplan aus begrenzten geometrischen Formen. ELA prüft diesen Plan, rendert ihn ohne externe Bilddienste zu einer PNG-Datei unter `Bilder\ELA` und öffnet sie in Paint. Dort kannst du das Motiv weiterbearbeiten. Auf ausdrückliche Bitte kann ELA eine einzelne, eindeutig angegebene Datei löschen, wenn der Pfad in deiner Nachricht oder der vorherigen ELA-Antwort steht. Für Windows- und Programmordner bleibt die Bestätigungsabfrage aktiv. Ordner und mehrdeutige Dateinamen löscht ELA nicht. ELA kann außerdem ausdrücklich beauftragte GUI-Aufgaben über Tastatur und Maus ausführen: Fenster auflisten, beobachten, aktivieren, klicken, ziehen, scrollen, Text eingeben sowie freigegebene Apps starten. Auf dem Windows-Desktop darf ELA auf ausdrücklichen Auftrag beobachten, den Mauszeiger bewegen und klicken; Ziehen und Tippen auf dem Desktop bleiben gesperrt. Sicherheitsfenster und Passwortfelder sind gesperrt. Terminals können bedient werden; einfache Befehle und Benutzerdateien benötigen keine zusätzliche ELA-Abfrage. Bei erkennbaren Änderungen an Windows-Systemdateien, geschützten Programmordnern, der systemweiten ProgramData oder Windows-Systemeinstellungen erscheint ein Bestätigungsfenster. ELA verfügt über kein direktes Shell-Ausführungswerkzeug; Terminaleingaben erfolgen über die freigegebene Bildschirm- und Tastatursteuerung. Rechts im Bereich „Aktivität“ erscheinen die letzten Arbeitsschritte und Ergebnisse.

Für jede Dateiänderung in geschützten Windows- und Programmordnern zeigt `WindowsFileChangeGuard` immer einen Bestätigungsdialog. Eine allgemeine Freigabe kann diese Rückfrage nicht abschalten.

## Obsidian-Gedächtnis

ELA richtet ein lokales, Obsidian-kompatibles Vault mit Markdown-Notizen ein. ELA speichert ausdrücklich beauftragte Erinnerungen, zum Beispiel mit „Merke dir, dass …“, und erkennt zusätzlich still im Hintergrund langfristig nützliche Angaben aus Chats: klare Profilfakten, stabile Vorlieben, wiederkehrende Muster und länger laufende Projekte. Eindeutige Vorlieben werden direkt erkannt; weitere mögliche Erinnerungen filtert das lokale Modell nach dem Gespräch. Es speichert höchstens zehn abgeleitete Fakten pro Extraktion, prüft Duplikate und übernimmt nur ausdrücklich vom Nutzer mitgeteilte Inhalte mit hoher Sicherheit. ELA meldet diese Gedächtnisarbeit nicht im Chat.

Bei passenden Folgefragen sucht ELA in den vorhandenen Notizen und gibt relevante Auszüge an das lokale Ollama-Modell. Die Suche berücksichtigt auch die letzten Gesprächsbeiträge, damit kurze Rückfragen beim vorherigen Thema bleiben; aus langen Notizen werden passende Textstellen bevorzugt statt nur deren Anfang. Die Notizen sind normale Markdown-Dateien und lassen sich in Obsidian öffnen und bearbeiten, sofern Obsidian installiert ist. Automatisch erkannte Angaben bleiben lokal; Zugangsdaten werden über den gesonderten DPAPI-geschützten Speicher verwaltet.
Die rechte Aktivitätsleiste enthält einen Schalter zum Pausieren des Lernens und einen separaten Knopf **Jetzt lernen**, der sofort startet und die Leerlaufzeit überspringt. Im Leerlauf beginnt ELA nach zwei Minuten ohne PC-Eingabe. Sie recherchiert selbst gewählte Themen im Web und speichert fertige Notizen direkt im Vault. Verweise zwischen Lernnotizen erscheinen nur bei ausreichend klarer Übereinstimmung markanter Titelbegriffe; die vollständige Themenliste steht im Lernwissen-Index. Inhaltsverzeichnisse und unfertige Zwischenstände nimmt ELA nicht in die semantische Wissenssuche auf. Der Themenplaner umfasst 33 Bereiche; 20 Ergänzungen führen von Mechanik, Elektromagnetismus, Optik und Quantenphysik über Halbleiter bis zu Prozessoren, Betriebssystemen, Netzwerken und Rechenzentren. Lernen erweitert das lokale Notizwissen, trainiert aber keine Modellgewichte. Die automatische Code-Selbstverbesserung ist derzeit stillgelegt: Ihr Button, Chat-Auslöser und Zehn-Minuten-Auslöser im Lernzyklus wurden entfernt. Lernen läuft separat weiter und startet keine Codeprüfung.

Die Spracheingabe wird über **SPRACHE** am Chatfeld gestartet und mit **STOPPEN** beendet. Ein deutsches Vosk-Modell verarbeitet das Mikrofon lokal; der erkannte Satz wird danach direkt an ELA gesendet und durch dieselbe Chat-/Aktionslogik wie getippte Aufträge verarbeitet. Unter **Einstellungen → Sprachsteuerung** lässt sich die lokale deutsche Sprachausgabe ein- oder ausschalten, eine Frauenstimme auswählen und über **Stimme testen** anhören. „Microsoft Katja (Natural)“ ist die Standardeinstellung; die Auswahl wird auf diesem Windows-Konto gespeichert. Für die Spracheingabe muss ein deutsches Vosk-Modell installiert sein.

## Gelernte deutsche Grammatik

ELA lädt vor jeder Chatantwort einen lokalen Grammatikleitfaden in den Systemkontext. Er fasst ihre Obsidian-Lernnotizen zu Hauptsatzstellung, Verbendstellung in Nebensätzen, Fragen, Satzklammer, Fällen, Zeichensetzung und natürlicher Wortwahl zusammen. So werden die gelernten Sprachregeln auch bei fachfremden Fragen angewendet; ELA erwähnt diese interne Prüfung nicht von sich aus.

## Freigaben und Gespräche

Unter **Einstellungen** bleiben Farbstil und Freigaben für alle Programme, Bildschirm-/Fensterzugriff, Maus, Tastatur, Dateiaktionen, Downloads, Installationen und Zugangsdaten nach Neustarts erhalten. Die Einstellungen werden lokal im Windows-Benutzerprofil gespeichert. Freigaben gelten nur bei einem passenden, ausdrücklich erteilten Chat-Auftrag. Dateiänderungen in geschützten Windows- und Programmordnern erfordern unabhängig von diesen Freigaben jedes Mal eine gesonderte ELA-Bestätigung. Windows-UAC bleibt bei Installationen mit Administratorrechten eine Windows-eigene Abfrage.

Mit **Neues Gespräch** startet ein separater Chat; Einträge unter „Letzte Gespräche“ wechseln zurück. ELA vergibt nach der ersten Antwort einen kurzen Titel mit dem lokalen Modell. Die Reihenfolge bleibt nach Erstellungszeit stabil, auch beim Anwählen und bei neuen Nachrichten. Die letzten 40 Gespräche bleiben lokal im WebView-Profil gespeichert. Mit Rechtsklick auf einen Chat und **Gespräch löschen** wird eine Gesprächserinnerung im Obsidian-Vault abgelegt; danach wird der Chat aus der Liste entfernt. ELA kann diese Notiz später wiederfinden. Zugangsdaten werden nur nach einem ausdrücklich angeforderten Speichervorgang mit Windows-DPAPI pro Windows-Konto verschlüsselt. Vor jeder Ausgabe erscheint ein Windows-Bestätigungsdialog. Passwortangaben werden aus lokal gespeicherten Chatverläufen, Gesprächstiteln, Gesprächserinnerungen, automatischer Erinnerungsextraktion und dem Aktivitätsprotokoll herausgefiltert.

## Lokales Aktivitätsprotokoll

ELA schreibt Chatnachrichten, Antworten und ausgeführte PC-Aktionen fortlaufend in ein Textprotokoll im Dokumente-Ordner. ELA erweitert bei jedem Eintrag dieselbe Datei; Screenshots und Passworteingaben werden nicht protokolliert.

