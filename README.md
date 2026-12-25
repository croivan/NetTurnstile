# NetTurnstile

Windows aplikacija koja uživo prikazuje koliko koji program troši interneta i kamo se spaja, te omogućuje blokiranje programa i adresa jednim klikom.

> Rana verzija (0.2.0). Radi na Windowsu 11 (x64). Verzija za macOS još ne postoji.

## Mogućnosti

- Graf preuzimanja i slanja za zadnjih 5 minuta, osvježava se svake sekunde
- Trenutačna brzina i današnja potrošnja po aplikaciji
- Popis veza svake aplikacije: adresa, ime poslužitelja (kad je poznato), port i protokol
- Blokiranje aplikacije, IP adrese ili raspona (npr. `203.0.113.0/24`)
- Popis svega blokiranog, s odblokiranjem
- Obavijest kad se neki program prvi put spoji na mrežu
- Svijetla i tamna tema, rad u pozadini i pokretanje s Windowsima

## Korištenje

Pokreni `NetTurnstile.exe` i potvrdi administratorsko dopuštenje. Ono je potrebno za mjerenje prometa i promjenu pravila vatrozida.

- **Klik na aplikaciju** otvara njezine veze.
- **Blokiraj** zaustavlja aplikaciju ili adresu u oba smjera.
- **Blokirano** prikazuje sve blokade. Ondje se može upisati i vlastita adresa.
- **Poredak** mijenja redoslijed između današnje i trenutačne potrošnje.

### Postavke

| Postavka | Zadano |
|---|---|
| Tema: kao Windows, svijetla ili tamna | kao Windows |
| Pokreni s Windowsima (tiho, kao ikona pokraj sata) | isključeno |
| Zatvaranjem prozora nastavi pratiti | isključeno |
| Obavijesti o novim aplikacijama | uključeno |
| Brzina u megabitima (Mbit/s) | isključeno |

Pokretanje s Windowsima radi samo kad je aplikacija u mapi `Program Files`. Pokreće se s administratorskim pravima, pa mora biti u mapi koju drugi programi ne mogu mijenjati.

Promet se mjeri samo dok aplikacija radi, u prozoru ili u pozadini. Blokade vrijede i nakon što se zatvori.

## Kako radi

- **Mjerenje:** Windows (ETW) za svaki proces javlja broj poslanih i primljenih bajtova. Aplikacija ne vidi sadržaj prometa. Lokalni promet unutar računala ne broji se.
- **Imena poslužitelja:** čitaju se iz događaja Windows DNS klijenta. Programi s vlastitim sigurnim DNS-om (npr. neki preglednici) zato mogu prikazivati samo IP adresu.
- **Blokiranje:** za svaku blokadu nastaju dva pravila u Windows Firewallu, u grupi `NetTurnstile`. Druga pravila aplikacija ne dira.
- **Podaci:** dnevna potrošnja, popis poznatih aplikacija i postavke spremaju se lokalno u `%LOCALAPPDATA%\NetTurnstile`. Aplikacija nikamo ne šalje podatke o prometu.

Ključni Windows servisi, adresa računala, usmjerivač i DNS poslužitelji ne mogu se blokirati, da računalo ne ostane bez mreže.

### Uklanjanje svih blokada bez aplikacije

U PowerShellu, kao administrator:

```powershell
Remove-NetFirewallRule -Group NetTurnstile
```

## Izrada iz izvornog koda

Potreban je [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet build NetTurnstile.csproj -c Release -o bin/app
```

Za pokretanje na drugom računalu potrebni su .NET 10 Desktop Runtime i WebView2 Runtime (dio Windowsa 11).

Provjera mjerenja bez prozora, iz administratorskog terminala (zapisuje 15 sekundi prometa u datoteku):

```powershell
bin\app\NetTurnstile.exe --selftest rezultat.json 15
```

## Struktura

| Mapa | Sadržaj |
|---|---|
| `Core` | Zbrajanje prometa i sučelja, bez koda vezanog uz Windows |
| `Windows` | Mjerenje (ETW), prepoznavanje programa, Windows Firewall i automatsko pokretanje |
| `ui` | Sučelje aplikacije (HTML, prikazano kroz WebView2) |

## Ograničenja

- Nema blokiranja po državi ni po imenu web-stranice.
- Blokada aplikacije vezana je uz putanju. Ako program nakon ažuriranja promijeni mapu, treba ga ponovno blokirati.
- Svi Windows servisi prikazani su zajedno, kao „Windows servisi”.

## Planirano

- Prikaz i blokiranje država
- Povijest potrošnje po danu, tjednu i mjesecu
- Blokiranje na određeno vrijeme
- Mjesečno ograničenje podataka s upozorenjem
- Praćenje prometa na macOS-u. Blokiranje po aplikaciji ondje traži Appleovu dozvolu za Network Extension.
