# PoolSpel – Stryktipset & Europatipset

Webbapplikation för att analysera aktuella omgångar i Stryktipset och Europatipset.
Data hämtas från Svenska Spels öppna API och presenteras med odds och spelarfördelning.

## Tech Stack

| Lager     | Teknik                                    |
|-----------|-------------------------------------------|
| Backend   | .NET 8 Web API (C#)                       |
| Frontend  | Angular 17 + Angular Material             |
| Cache     | In-memory (5 minuter), ingen databas i MVP |
| API-källa | Svenska Spels öppna API (ingen autentisering) |

---

## Kom igång

### Snabbstart (Windows)

Dubbelklicka på **`start.cmd`** i projektroten. Det startar backend och frontend i varsitt
fönster, installerar npm-paket första gången och öppnar http://localhost:4200 när allt är redo.
PostgreSQL måste vara igång. Stoppa med **`stop.cmd`** eller genom att stänga fönstren.

Från en terminal (PowerShell eller Git Bash):

```bash
./start.cmd              # starta allt
./start.cmd -NoBrowser   # starta utan att öppna webbläsaren
./stop.cmd               # stoppa
```

Vill du kunna skriva `poolspel` var som helst i Git Bash, lägg till en funktion i `~/.bashrc`
som anropar `powershell.exe -NoProfile -ExecutionPolicy Bypass -File <sökväg>\start.ps1`
(med `-Stop`, `-NoBrowser` eller `-Lan` vid behov).

### På mobilen

Datorn kör appen och mobilen visar den – ingen hosting behövs.

1. `./start.cmd -Lan` startar frontend så att den nås från andra enheter och skriver ut adressen,
   t.ex. `http://192.168.0.10:4200`. Backend och databas ligger kvar bara på datorn.
2. Första gången: `./start.cmd -Firewall` skapar en brandväggsregel för port 4200 på **privata**
   nätverk (Windows frågar om administratörsbehörighet). Är hemnätverket markerat som *Offentligt*
   i Windows behöver det ändras till *Privat* under Inställningar → Nätverk och internet.
3. Öppna adressen i Safari på mobilen och välj **Dela → Lägg till på hemskärmen** så öppnas den som en app.

Datorn får vara låst men inte i viloläge.

### Som app, även hemifrån (Tailscale)

`./start.cmd -App` (eller `poolspel app` i Git Bash) bygger produktionsversionen, låter backend
servera allt på port 5000 och delar den med HTTPS i ditt [Tailscale](https://tailscale.com/)-nätverk
via `tailscale serve`. Adressen skrivs ut, t.ex. `https://<datornamn>.<tailnet>.ts.net`.

- Installera Tailscale på datorn och mobilen och logga in med samma konto. Första gången
  ber Tailscale dig slå på Serve/HTTPS via en länk.
- Öppna adressen i Safari → **Dela → Lägg till på hemskärmen**. Med HTTPS fungerar service workern,
  så appen startar direkt; odds och analyser hämtas alltid färskt.
- Bara enheter i ditt eget tailnet når adressen – inga portar öppnas mot internet.
- Stäng av delningen med `tailscale serve --https=443 off`.

### Förutsättningar

- [.NET 8 SDK](https://dotnet.microsoft.com/download)
- [Node.js 18+](https://nodejs.org/) och npm
- Angular CLI 17: `npm install -g @angular/cli@17`

### Backend

```bash
cd backend
dotnet run --project PoolSpel.Api
```

Backend startar på **http://localhost:5000**

Swagger UI: http://localhost:5000/swagger

### Frontend

```bash
cd frontend
npm install
ng serve
```

App öppnas automatiskt på **http://localhost:4200**

Frontend proxyas mot backend via `proxy.conf.json` – inga CORS-problem under utveckling.

---

### Börsodds för plusspel i Oddset (valfritt)

"Sök värde" i Oddset-fliken jämför Oddsets odds med Betfair-börsens och Pinnacles marginalfria pris via
[The Odds API](https://the-odds-api.com) (gratisplan: 500 anrop i månaden, en liga kostar 2 och cachas 10 minuter).
Lägg nyckeln i `backend/PoolSpel.Api/appsettings.Development.json` (committas aldrig):

```json
"OddsApi": { "ApiKey": "<din nyckel>" }
```

Utan nyckel fungerar appen som vanligt, men hittar i stort sett inga plusspel.

### Odds-historik och automatisk rättning

När backend är igång sköter ett bakgrundsjobb två saker.

- **Odds-historik:** öppna omgångar sparas i tabellen `round_snapshots` när de först syns och sedan 24 h, 3 h,
  45 min och 10 min före spelstopp. `MinutesBeforeClose` visar när bilden verkligen togs, och inget sparas efter spelstopp.
  Bilder som missas när datorn är av går inte att ta igen.
- **Rättning:** resultat och utdelning hämtas från 8 timmar efter spelstopp, allt glesare i två veckor.
  Har datorn varit av kommer rättningen ikapp vid nästa start.
  Omgångar äldre än 60 dagar hämtas bara med knappen.

Det blir ungefär 30–35 anrop i veckan till Svenska Spel om datorn alltid är på. Stäng av med
`"Automation": { "Enabled": false }` i appsettings.

### Kupongen live och Kvar att göra

När spelstopp har varit visar sidan 376 (`/live`) de system som är markerade som spelade: ställning, vilka tecken som
sitter just nu och högsta möjliga antal rätt. Ställningen kommer från Svenska Spels omgång (`draws/{nr}`) och hämtas
högst en gång i minuten, bara när någon tittar. Inget sparas, rättningen sköts som vanligt.

Överst på alla sidor visas högst tre påminnelser: en omgång som stänger inom ett dygn utan spelat system (bara spel där
något system sparats de senaste 60 dagarna), en stängd omgång där inget sparat system är markerat, och spel i
Speldagboken som väntar på resultat. En dold påminnelse kommer inte tillbaka.

### Speldagboken

Tryck på **Jag har lagt kupongen** under en kupong, så sparas den under Oddset → Speldagbok. Välj spelbolag och ändra
oddsen till dem du faktiskt fick: stängningsvärdet räknas på dem. Resultat fylls i för hand.
Glömde du spara en kupong lägger du in den med **Lägg in ett spel i efterhand** i Speldagboken. Den räknas i netto
men inte i stängningsvärdet, eftersom det inte finns något pris att jämföra med.

Stängningsvärdet är oddset du tog delat med börsens rättvisa odds strax före avspark, minus 1. Priset hämtas
automatiskt cirka 7 minuter före avspark, om backend är igång, och bara för ligor med öppna sparade spel (2 krediter
per liga och avsparkstid). Ett pris som är äldre än 15 minuter före avspark räknas aldrig som stängningspris.
Källan har pris på 1X2, dubbelchans, pengarna tillbaka och över/under på matchens huvudlinje, inget annat.

Budgeten styrs i `appsettings.json` under `OddsApi`: `ClosingMonthlyMax` (högst så många krediter per månad)
och `ClosingReserve` (så många lämnas alltid till egna sökningar).

### Beräknat resultat för ett system

Appen visar ett intervall, chansen att gå plus och vad som är kvar utan 13 rätt. Så räknas det:

- **Omsättning vid spelstopp:** medianen av de sex senaste omgångarna, men aldrig mindre än det som redan är spelat.
  Europatipsets helg- och vardagsomgångar räknas var för sig, eftersom helgerna omsätter ungefär dubbelt så mycket.
- **Rullpott:** vinstgrupper som inte betalades ut i förra omgången läggs i potten för 13 rätt.
- **Sannolikheter:** när systemet värderas krymps vår bedömning mot folkets andelar, `p^0,65 · folket^0,35`.
  Sannolikheten per match på kupongen är okrympt.
- **Medvinnare:** folket delas upp i fem spelartyper, från dem som mest följer favoriterna till dem som sprider ut sig.
- **Intervallet** täcker normalt prognosfel i omsättningen och att vår bedömning är värd mer eller mindre (0,35–0,9).

Modellen är inte bevisad mot verkliga utfall, så siffrorna är en jämförelse mellan system och inget löfte om plus.
Extrapengar som Svenska Spel skjuter till själva syns inte i deras API och är inte med.

Siffrorna döljs tills en fjärdedel av den väntade omsättningen är inne. Riskläget Auto räknar ändå på samma prognos.
En struken match lottas av Svenska Spel och räknas med lottningens chanser, om de är kända.

Tidigare omgångar hämtas från Svenska Spel första gången de behövs, högst 14 anrop per spel, och sparas i
`backend/PoolSpel.Api/data/omgangar.jsonl`. Därefter blir det ett anrop per ny omgång.

### Testa modellen mot historiska odds

```bash
dotnet run --project backend/PoolSpel.Backtest -c Release
```

Hämtar två säsonger matcher och odds från football-data.co.uk (cachas i `backend/PoolSpel.Backtest/data/`),
räknar varje match med bara data som fanns före matchdagen och jämför modellerna mot marknaden med log loss.
Raden **Appen nu** är exakt det appen räknar. Lägg till varianter i `Predictors.cs`, och flytta in en variant
i appen bara om den slår **Appen nu**. Resultatet sparas i `data/resultat-*.txt`. Tar ett par minuter och
kostar inga Claude-krediter. Kör med `-c Release`, så krockar bygget inte med en server som är igång.

## API-endpoints

| Metod | Endpoint                      | Beskrivning                              |
|-------|-------------------------------|------------------------------------------|
| GET   | `/api/draws/{game}`           | Aktuell omgång med matcher och odds      |
| GET   | `/api/draws/{game}/all`       | Alla tillgängliga omgångar               |
| GET   | `/api/live`                   | Spelade kuponger med ställningen just nu |
| GET   | `/api/todo`                   | Sådant som kan ha glömts                 |

`{game}` är antingen `stryktipset` eller `europatipset`.

**Exempel:**
```
GET http://localhost:5000/api/draws/stryktipset
GET http://localhost:5000/api/draws/europatipset/all
```

---

## Projektstruktur

```
poolspel/
├── backend/
│   └── PoolSpel.Api/
│       ├── Controllers/DrawController.cs     ← REST-endpoints
│       ├── Services/
│       │   ├── IDrawService.cs / DrawService.cs   ← affärslogik + caching
│       │   └── ISystemService.cs / SystemService.cs
│       ├── HttpClients/SvenskaSpelClient.cs  ← typed HTTP-klient
│       ├── Models/Draw.cs, Match.cs, Outcome.cs
│       ├── Repositories/IDrawRepository.cs   ← redo för PostgreSQL
│       └── Program.cs                        ← DI-konfiguration
└── frontend/
    └── src/app/
        ├── core/
        │   ├── models/draw.model.ts, match.model.ts
        │   └── services/draw.service.ts
        ├── features/draws/
        │   ├── draws.component.ts
        │   └── draws.component.html
        ├── app.config.ts                     ← providers (HttpClient, router)
        └── app.routes.ts                     ← lazy-loadad routing
```

---

## Arkitekturella beslut

### In-memory cache (5 min)
Svenska Spels API uppdateras sällan – odds och omgångsdata är stabila under korta perioder. Caching förhindrar onödig belastning på deras servrar.

### Framtida PostgreSQL-integration
`IDrawRepository` är definierat men inte implementerat. När persistens behövs:
1. Lägg till `Npgsql.EntityFrameworkCore.PostgreSQL`
2. Skapa `DrawRepository : IDrawRepository`
3. Avkommentera registreringen i `Program.cs`

### Lazy loading i Angular
`DrawsComponent` laddas lazy via routing för att hålla initialbundeln liten.

---

## Vad som INTE ingår i MVP

- Ingen databas eller persistens
- Ingen autentisering
- Ingen systemoptimering/garderingsbyggare (nästa iteration)
- Ingen produktions-deploy
