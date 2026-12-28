# Kintune

App per Windows 10 e 11 (x64) che crea playlist private su Spotify, a partire da qualche canzone che scegli tu oppure dalla tua cronologia di ascolto. Vedi ogni brano prima di salvare e cambi quelli che non ti convincono. È un solo file, `Kintune.exe`, con .NET incluso.

![Una playlist generata con Custom Shuffle](docs/anteprima.png)

*Brani, artisti e copertine della schermata sono inventati.*

*The app is also available in English: press **EN** at the top left.*

## Avvio

1. Scarica [**Kintune.exe**](https://github.com/jesseaims/Kintune/releases/latest/download/Kintune.exe), circa 62 MB. Non c'è nulla da installare.
2. Aprilo. L'EXE non ha una firma digitale: al primo avvio SmartScreen può mostrare un avviso. Premi **Ulteriori informazioni**, controlla che il nome sia `Kintune.exe`, poi **Esegui comunque**.
3. Segui la **Guida**, che si apre da sola la prima volta e ti accompagna nel collegamento a Spotify.

**Cosa serve.** Un account **Spotify Premium**: Spotify lo richiede a chi crea la propria app per sviluppatori, che Kintune usa per collegarsi.

## Collegare Spotify

Si fa una volta sola, in pochi minuti. Gli stessi passi sono nella guida dell'app, con i pulsanti per aprire le pagine e copiare l'indirizzo.

1. Apri il [Dashboard Spotify](https://developer.spotify.com/dashboard) e accedi con il tuo account Premium.
2. Premi **Create app**. Nome e descrizione sono liberi; se ti chiede quali API vuoi usare, spunta **Web API**.
3. In **Redirect URIs** incolla `http://127.0.0.1:8765/callback`, premi **Add** e poi **Save**.
4. Copia il **Client ID** dalla pagina dell'app. Il Client secret non serve: non darlo a nessuno.
5. In Kintune premi **Collega Spotify**, incolla il Client ID e conferma nel browser.

![La guida dentro Kintune](docs/guida.png)

## Custom Shuffle

1. Cerca una o più canzoni, oppure spuntale da una tua playlist o dai Mi piace. Ogni artista prende un colore.
2. Scegli quanti brani vuoi, da 1 a 1.000: con la barra, con − e +, o scrivendo il numero. Puoi includere le canzoni di partenza ed escludere quelle che conosci già: i Mi piace, i brani delle tue playlist e, con il file della cronologia estesa, quelli già ascoltati.
3. Premi **Genera playlist**. Kintune cerca artisti e brani affini su Deezer, poi li ritrova nel catalogo Spotify.

Accanto a ogni brano c'è scritto perché è stato scelto, e il colore dell'artista da cui nasce. La freccia lo sostituisce con un altro affine, la × lo toglie, **Ripristina** torna indietro. In alto lo spartito mostra la playlist: ogni nota è un brano, e cliccandola lo raggiungi nell'elenco. Se le note sono tante si scorre con la rotella o dalla miniatura sotto. Se hai già una chiave API di Last.fm puoi aggiungerla per avere più suggerimenti; senza, funziona lo stesso.

## Dalla cronologia

Crea una playlist con gli artisti che ascolti di più. Servono due file che Spotify ti manda su richiesta, dalla [pagina Privacy](https://www.spotify.com/account/privacy/) del tuo account: la cronologia di streaming estesa e i dati dell'account. Possono servire giorni. Poi scegli periodo e numero di brani, usando solo i Mi piace oppure i Mi piace più brani affini.

## Dati

Kintune non ha un server suo e non raccoglie statistiche.

- **Sul PC.** Client ID, collegamento a Spotify, scelte, anteprima ed elenco dei brani nelle tue playlist restano in `%LOCALAPPDATA%\Kintune`, cifrati per il tuo utente Windows. I file della cronologia vengono letti sul PC.
- **A Spotify** vanno le ricerche, il nome della playlist e i brani da salvare.
- **A Deezer**, e a Last.fm se lo attivi, vanno titolo e artista dei brani scelti.
- **A GitHub** Kintune chiede solo qual è l'ultima versione, all'avvio. Il controllo si spegne dalla Guida, in **Aggiornamenti**.

Niente arriva nella tua libreria finché non premi **Salva su Spotify**. Le playlist sono private.

**Aggiornare.** Dalla 1.3.0 Kintune propone da solo le nuove versioni: **Aggiorna ora** la scarica, la sostituisce e riapre l'app, e i tuoi dati restano. Ogni versione è firmata dall'autore: se la firma non corrisponde non viene installato nulla. Dalla 1.2.0 o precedenti chiudi l'app e sostituisci il file a mano. **Disinstallare.** Scollega Spotify dall'app, poi elimina l'EXE e le cartelle `%LOCALAPPDATA%\Kintune` e `%TEMP%\.net\Kintune`.

## Prove

Provata su un PC con Windows 11. Le prove automatiche dell'interfaccia usano uno Spotify simulato. Windows 10 non è ancora stato provato.

## Compilare

Serve l'SDK .NET 10 su Windows.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Lo script crea `dist\Kintune.exe`.

| File | Contenuto |
|---|---|
| `src/ShuffleEngine.cs` | Ricerca delle affinità e scelta dei brani di Custom Shuffle |
| `src/PlaylistEngine.cs` | Lettura della cronologia e playlist dagli ascolti |
| `src/SpotifyClient.cs` | Collegamento e richieste a Spotify |
| `src/GuideView.xaml.cs` | Guida |
| `src/ScoreStrip.cs` | Spartito |
| `src/Updates.cs` | Ricerca e verifica degli aggiornamenti |
| `src/QrCode.cs` | QR con il Client ID per l’iPhone |
| `src/Lang.cs` | Italiano e inglese |
| `ios/` | Kintune per iPhone, in prova |
| `tools/firma.cs` | Firma delle release, solo per chi le pubblica |

## Licenza

Il codice è distribuito con licenza [MIT](LICENSE). Il logo, l'icona e il personaggio (`logo.png` e i file in `src/Assets`) non sono coperti da questa licenza.

Kintune è un progetto indipendente, non affiliato a Spotify, Deezer o Last.fm.
