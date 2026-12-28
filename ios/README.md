# Kintune per iPhone

Custom Shuffle di Kintune su iPhone, con iOS 26 o successivo. Prima versione, ancora in prova: non è nelle release.

## Installazione

Ogni compilazione su GitHub Actions (workflow **iPhone**) crea `Kintune.ipa` senza firma.

1. Collega l'iPhone al PC con il cavo e apri [Sideloadly](https://sideloadly.io).
2. Trascina `Kintune.ipa` nella finestra, scrivi il tuo Apple Account e premi **Start**.
3. Sull'iPhone apri **Impostazioni > Generali > VPN e gestione dispositivi** e autorizza il tuo account. Se iOS lo chiede, attiva **Impostazioni > Privacy e sicurezza > Modalità sviluppatore**.

Con un account gratuito l'app dura 7 giorni. Per rinnovarla ripeti i passi 1 e 2 senza disinstallarla: scelte, playlist e collegamento restano.

## Collegamento a Spotify

1. Nel [Dashboard Spotify](https://developer.spotify.com/dashboard) apri la tua app, poi **Settings > Edit**. Aggiungi `kintune-login://callback` ai **Redirect URIs**, senza togliere quello di Windows, e salva.
2. Sull'iPhone inquadra il QR di Kintune per Windows (menu Spotify, **Collega iPhone**, dalle versioni successive alla 1.3.0) oppure incolla il Client ID.
3. Premi **Collega Spotify** e accedi nella pagina di Spotify.

## Sviluppo

Il progetto Xcode si genera da `project.yml` con [XcodeGen](https://github.com/yonaskolb/XcodeGen):

```sh
cd ios
xcodegen
open Kintune.xcodeproj
```

`Tests/parity.json` contiene richieste, risposte inventate e risultati di Kintune per Windows: le prove controllano che l'iPhone chieda e scelga le stesse cose. Con l'argomento `-demo`, nelle build Debug, l'app usa un catalogo inventato.
