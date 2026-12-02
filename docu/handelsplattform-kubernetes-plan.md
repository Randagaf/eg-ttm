# Plan: Handelsplattform-Anbindung und Kubernetes-Betrieb

Stand: 27.11.2026. Schritt 1 ist umgesetzt; die folgenden Schritte bleiben Vorschlag und benötigen die unten genannten Entscheidungen.

## Kontext

- Heute vorhanden ist das read-only Blazor-Dashboard mit OctoMesh-Zugriff, SQLite-Cache, Container und lokalen `kind/`-Manifests. Forecast- und Handelsplattform-Anbindung sind noch nicht implementiert.
- Die bisherige Dokumentation nennt M2 (AIT-Tagessummen) als Ziel für den 20.11.2026. Dieser Termin ist vorbei; Lieferstatus und nächster Kursmeilenstein sind zu bestätigen.
- `Infos/HandelsplatformAPI.yaml` beschreibt OpenAPI 3.1.0, Vertragsentwurf 0.3.1. Noch offen sind unter anderem die tatsächlichen Plattform-Hosts und der Produktionsbetrieb. Vor einer produktiven Anbindung ist die dann gültige Vertragsversion zu bestätigen.
- Der Entwurf sieht für Systemzugriffe `X-API-Key` vor. `POST /positions` benötigt einen UUID-`Idempotency-Key`; Mengen und Preise werden als Dezimalwerte übertragen. Eine EG kann ihre eigene Position einreichen und eigene Positionen, Zuteilungen und Trades lesen. `GET /markets/{deliveryDate}` liefert Marktstatus und `closesAt`; die Tagesergebnisroute ist laut Entwurf nur für `ADMIN`.
- Das Projekt soll zunächst mit einem simulierten Handelsplattform-Endpunkt arbeiten. Dabei wird nur das Verhalten der EG gegen den API-Vertrag getestet; der Simulationsserver implementiert nicht die Handelslogik der echten Plattform.
- Das Dashboard enthält personenbezogene 15-Minuten-Zählerwerte und hat noch keine Anmeldung. Laut `docu/lab-platform.md` ist ein Ingress öffentlich erreichbar. Der sichere Zwischenstand ist daher ein Kubernetes-Service ohne Ingress und Zugriff ausschließlich per lokalem `kubectl port-forward`.
- Das Cluster-Namespace `grp-eg-ttm`, Registry-/Image-Push-Weg und konkrete Cloud-Lab-Zugänge sind noch zu bestätigen. Die vorhandenen Manifeste sind bisher für lokales `kind`.
- Die Repository-Anweisungen in `CLAUDE.md` stellen Kubernetes für das Dashboard bis zur Entscheidung über die systemweite Authentifizierung zurück. Der Cloud-Lab-Schritt ist deshalb blockiert, bis ausdrücklich bestätigt ist, dass lokales Port-Forwarding für diesen Einsatz die freigegebene Zugriffslösung ist; andernfalls bleibt es beim lokalen `kind`, bis Authentifizierung beschlossen und implementiert ist.

## Nächste Schritte

### 1. Handelsplattform-API anbinden und Datenaustausch simulieren — umgesetzt

**Ziel:** Einen testbaren, austauschbaren Client für die vereinbarten EG-Endpunkte bauen, obwohl der Plattformservice noch nicht verfügbar ist.

Umgesetzt am 27.11.2026: der Client ist im Web-Projekt registriert und standardmäßig deaktiviert. Er implementiert die authentifizierten Endpunkte der OpenAPI-Spezifikation 0.3.1, die einer `ENERGY_COMMUNITY` zur Verfügung stehen: `/me`, eigenes EG-Profil lesen/ändern, Märkte auflisten/lesen, Positionen einreichen/auflisten/lesen/ändern/stornieren sowie eigene Zuteilungen und Trades lesen. ADMIN-Operationen sowie öffentliche Registrierung, Browser-Login/-Logout und Health-Probes sind keine Funktionen des EG-Maschinenclients. WireMock simuliert alle unterstützten Endpunkte; Tests prüfen Methoden, Pfade, Query-Filter, Dezimalwerte, API-Key, Request-ID, wiederverwendeten Idempotency-Key und strukturierte Fehler inkl. `Retry-After` sowie Timeouts. Es gibt keine automatische Positionsübermittlung, keine automatischen Retries und keine Verbindung zu einer echten Plattform.

1. Vor produktiver Nutzung Vertragsversion, API-Basis-URL, Authentifizierungsweg für die EG, `communityCode`/EG-Zuordnung und verfügbare Testmärkte mit dem Kurs bzw. den IMC-Gruppen abgleichen. `0.3.1` bleibt bis zur Bestätigung ein Entwurf.
2. Der opt-in Trading-Client ist im Web-Projekt registriert: konfigurierbare Basis-URL, typed HTTP-Aufrufe, Startzeit-Validierung der Optionen, Timeouts und strukturierte Fehler ohne Zugangsdaten in Logs.
3. Die EG-Rollen-Endpunkte sind implementiert; Admin-Funktionen wie Markt schließen oder Tagesergebnis abrufen sind bewusst ausgeschlossen.
4. `FakeTradingPlatform` verwendet `WireMock.Net` wie `FakeOctoMesh`; der Fake bleibt auf automatisierte Tests beschränkt und löst keine echten Handelsrequests aus.
5. Tests prüfen jeden unterstützten Endpunkt und seine Requestform; zusätzlich werden Idempotenzwiederholung, strukturierte Fehler, 429/`Retry-After`, 5xx und Timeout abgedeckt. Unbekannte Antwortfelder werden toleriert.
6. Dezimalgenauigkeit und Request-IDs sind getestet; Positionen werden nicht automatisch aus tatsächlichen Zählerwerten abgeleitet. Spätere Positionen müssen aus der AIT-Prognose kommen.

**Abnahme:** erfüllt; `dotnet build` und `dotnet test` bestehen. Der echte Host und Zugangsdaten sind weiterhin nicht konfiguriert.

### 2. Dashboard im Kubernetes-Cluster starten und Zugriff festlegen

**Ziel:** Den bestehenden Container im Cloud-Lab starten, ohne das nicht angemeldete Dashboard öffentlich zu machen.

1. Zuerst entscheiden und dokumentieren, ob ein persönliches lokales Port-Forwarding die Nutzung abdeckt. Das Cloud-Lab-Deployment bleibt bis zu dieser Freigabe zurückgestellt; wenn teamweiter Zugriff nötig ist, erst Authentifizierung und Autorisierung beschließen und implementieren.
2. Vor dem freigegebenen Deployment den Infrastrukturservicekatalog und das k9s-Handout auf Clusterzugang, Namespace, Registry/Image-Verteilung, beobachtbare Ressourcen, Logs und Port-Forwarding-Vorgehen prüfen. Nicht dokumentierte Clusterannahmen mit dem Infrastrukturteam bestätigen.
3. Image lokal bauen und testen; nach Freigabe über den bestätigten Registry-/Importweg in das Cloud-Lab bringen. Vorhandene `kind/`-Manifeste als Ausgangspunkt verwenden und nur für bestätigte Cloud-Lab-Anforderungen anpassen.
4. Zugangsdaten ausschließlich als Kubernetes Secret bereitstellen. Ressourcenlimits, Readiness/Liveness, PVC, non-root und read-only root filesystem beibehalten; keine Secrets in ConfigMap, Git oder Container-Image ablegen.
5. Bei Freigabe zunächst `ClusterIP` ohne Ingress deployen und Dashboard lokal über `kubectl port-forward` erreichen. k9s zum Beobachten von Deployment/Pod, Events, Logs und Ressourcenstatus nutzen; Manifeste und `kubectl` bleiben die nachvollziehbare Deploymentschnittstelle.
6. Deployment, Secret-Erstellung, Port-Forwarding, Diagnose und Zugriffsentscheidung in `docu/operations.md` dokumentieren; tatsächlichen Clusterstatus und verifizierte Betriebsannahmen in `docu/lab-platform.md` nachtragen.

**Abnahme:** Pod ist Ready, Health-Endpunkte funktionieren, persistenter Cache ist verfügbar, Logs sind nachvollziehbar und die Anwendung ist nur über den beschlossenen sicheren Zugriff erreichbar.

### 3. Folgetermin vorbereiten und nächste Produktarbeit planen

Nach Abschluss der Schritte 1 und 2 den Folgetermin mit Demo, offenen Entscheidungen und konkreten Arbeitspaketen vorbereiten:

1. **Echte Handelsplattform statt Simulation:** bestätigte API-Version/URL/Zugangsdaten, Testmarkt und Freigabe für Live-Requests; WireMock-Tests bleiben als Regressionstests bestehen.
2. **AIT-Prognose-API:** Vertrag und Authentifizierung klären, Client und Antwortmodell definieren, Fehler-/Ausfallverhalten testen und Prognosedaten für den Liefertag bereitstellen.
3. **Kauf-/Verkaufsalgorithmus:** `E_net = Prognoseproduktion − Prognoseverbrauch`; positiv = `OFFER`, negativ = `DEMAND`, null = keine Position. Pro Liefertag höchstens eine Position; Mengen in kWh mit `decimal`, Vienna-Liefertag und `closesAt` beachten.
4. **End-to-End-Ablauf:** Prognose → Position → Marktergebnis/Zuteilung/Trade → Dashboard. Vor Live-Betrieb Idempotenz, Wiederanlauf, Korrekturen und Marktabschluss mit automatisierten Tests abdecken.

**Ergebnis für den Termin:** lauffähiger Kubernetes-Demoablauf mit simuliertem Handelsendpunkt, Entscheidungen zu API-Vertrag/Zugriff/Plattformtestumgebung sowie priorisierte Aufgaben mit Zuständigkeiten und Abnahmekriterien.

## Vor Implementierungsstart zu bestätigen

- Ist OpenAPI-Entwurf 0.3.1 für den ersten Client maßgeblich oder gibt es inzwischen eine neuere/freigegebene Fassung?
- Welcher Host und welcher API-Key bzw. welche EG-Zugangsdaten stehen für Tests zur Verfügung, und gibt es einen freigegebenen Testmarkt?
- Ist `kubectl port-forward` als Zugriffslösung für die nächste Demo ausdrücklich freigegeben? Wenn nicht, Cloud-Lab-Deployment bis zur abgestimmten und implementierten Anmeldung zurückstellen. Ein Ingress setzt vorher eine abgestimmte Anmeldung voraus.
- Wie lauten Namespace, Registry-/Image-Weg und die für unsere Gruppe vorgesehenen Services im Cloud-Lab?
- Ist M2 bereits abgenommen, und welcher Termin ist der nächste verbindliche Meilenstein?

## Gelesene und heranzuziehende Projektdokumentation

- `README.md`; `docu/architecture.md`, `data-contract.md`, `decisions.md`, `lab-platform.md`, `offline-dashboard-plan.md`, `operations.md`, `testing.md`
- `Infos/HandelsplatformAPI.yaml` (Entwurf 0.3.1)
- Vor dem Cloud-Lab-Deployment zusätzlich die Betriebsdetails aus `Infos/k9s.pdf` und `Infos/service-katalog.pdf` verifizieren und hier bzw. in `docu/lab-platform.md` nur bestätigte Anforderungen festhalten.
