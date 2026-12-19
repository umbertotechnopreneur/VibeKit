# Come preparo una release di VibeKit

Dalla radice del repository eseguo `python scripts/release/release.py` per preparare i pacchetti di **un solo sottoprogetto**. Per le applicazioni Windows in questa guida, il canale `dev` (alias `test`) prepara una bozza di anteprima dal branch `dev` su GitHub. Il canale `stable` prepara una bozza stabile dal branch `main`. Ogni bozza contiene i pacchetti del progetto e `SHA256SUMS.txt`.

## Strumenti e accesso a GitHub

Uso Python 3.11 o successivo e GitHub CLI (`gh`). Con `gh auth status` verifico di essere collegato a GitHub con l’account autorizzato a leggere i run, avviare i workflow e scrivere le release su VibeKit. Per firmare seguo la [procedura Windows per le bozze GitHub](windows-development-signing.md#windows-github-release-drafts) sul PC con Certum SimplySign Desktop.

Per rendere disponibile un nuovo workflow manuale su GitHub, il suo file deve comparire sul branch predefinito. Porto le modifiche su `dev`, apro una PR da `dev` a `main` e la unisco dopo i controlli. Da quel momento posso avviare anche su `dev` i nuovi workflow di packaging. Prima di preparare i pacchetti controllo che i miei commit siano sul branch remoto scelto. Il comando usa quel branch anche quando il checkout locale è su un altro branch.

## Provare una build

Uso `--dry-run` per vedere commit, tag, workflow e pacchetti previsti prima di avviare la build.

```powershell
python scripts/release/release.py voiceducker --channel dev --dry-run
```

Riutilizzo i pacchetti di Actions per creare una bozza di anteprima firmata.

```powershell
python scripts/release/release.py voiceducker --channel dev
```

Il comando cerca un run riuscito per lo stesso branch e commit, con gli artefatti previsti ancora disponibili e muniti di hash. Accetta i run avviati tramite push o manualmente nel repository e, per i progetti compatibili, quelli del dispatcher VibeKit. Se non trova una build idonea, uso `--build` per avviare il workflow di packaging del progetto. Se il branch cambia durante l’avvio e il run riceve un altro commit, riparto dal nuovo piano.

```powershell
python scripts/release/release.py voiceducker --channel dev --build
```

Aggiungo `--prepare-only` per tenere i pacchetti firmati sul PC. Per una bozza Windows da un branch in revisione uso `--channel dev --preview-branch <branch>` se il workflow di packaging lo supporta.

## Preparare una bozza stabile

Dopo aver promosso la versione su `main`, controllo il piano e preparo la bozza.

```powershell
python scripts/release/release.py voiceducker --channel stable --dry-run
python scripts/release/release.py voiceducker --channel stable
```

Una bozza stabile usa il tag `release/<progetto>/v<versione>`. Il tag di test aggiunge `-test.<sha>` alla versione. Questi prefissi evitano di avviare di nuovo i vecchi workflow su tag. I tag e le release già esistenti restano disponibili ai loro indirizzi.

Il comando controlla i digest SHA-256 comunicati da Actions e seleziona i file previsti dal catalogo. Firma gli MSI e gli eseguibili dell’app contenuti negli ZIP, ricalcola i checksum e verifica i digest degli asset caricati. Il link finale apre la bozza. La pubblicazione è un passaggio separato su GitHub. Sul PC di destinazione confronto l’hash del file scaricato con `SHA256SUMS.txt`.

```powershell
Get-FileHash .\VoiceDucker-windows-x64.msi -Algorithm SHA256
```

## Pubblicare Ghostty Shaders

Per `ghostty-shaders` il comando verifica il pacchetto Linux e pubblica la release. Per una stabile specifico una versione con `--version`.

```powershell
python scripts/release/release.py ghostty-shaders --channel stable --version 1.0.0
```

## Pacchetti per sottoprogetto

Per ogni applicazione Windows della tabella preparo quattro file, tutti compilati in configurazione **Release**. Il canale `dev` sceglie i sorgenti di sviluppo e contrassegna la bozza come anteprima. Anche su questo canale i pacchetti sono ottimizzati. Le build Debug si preparano sul PC di sviluppo.

| Sul PC di destinazione | Intel o AMD a 64 bit | Windows su ARM |
| --- | --- | --- |
| Voglio estrarre il programma in una cartella | ZIP portatile x64 | ZIP portatile ARM64 |
| Voglio installare il programma | MSI x64 | MSI ARM64 |

| Sottoprogetti | Download disponibili |
| --- | --- |
| `voiceducker`, `markvibe`, `worktrail` | I quattro pacchetti Windows. |
| `ulanzideck`, `thermalright` | I quattro pacchetti Windows e il DEB Linux amd64. UlanziDeck offre anche il suo archivio Linux. |
| `helpme` | La bozza contiene i quattro pacchetti Windows per i manutentori e i DEB Linux amd64 e arm64. La release pubblica GitHub distribuisce i DEB. L’edizione commerciale per Windows segue il canale Microsoft Store. |
| `ghostty-shaders` | ZIP per Ghostty su Linux con shader, gestore e licenze. |

### Primo avvio su un PC Windows

1. In **Impostazioni → Sistema → Informazioni sul sistema** leggo il tipo di processore. Scelgo i download **x64** per Intel o AMD a 64 bit, **ARM64** per Windows su ARM.
2. Per provare tutte le app Windows installo una volta **.NET Desktop Runtime 10.0**, scegliendo la stessa architettura dei pacchetti e l’ultima patch disponibile. Include anche il runtime di base richiesto dalle app .NET. UlanziDeck è nativo e può essere eseguito senza .NET. [Download ufficiali Microsoft](https://dotnet.microsoft.com/it-it/download/dotnet/10.0)
3. In PowerShell eseguo `dotnet --info` per controllare l’architettura dell’host e `dotnet --list-runtimes` per verificare la presenza di `Microsoft.NETCore.App 10.0.x` e `Microsoft.WindowsDesktop.App 10.0.x`.
4. Installo l’MSI oppure estraggo **l’intero ZIP** in una cartella e avvio l’eseguibile da lì. Se su un PC ARM uso un pacchetto x64 in emulazione, serve anche il runtime x64.

Le applicazioni .NET per Windows usano il runtime di sistema sia con lo ZIP sia con l’MSI. Le app WinUI possono includere le proprie librerie **Windows App SDK**. Per gli MSIX destinati allo Store si usa la procedura dedicata.

Per MarkVibe specifico una versione a quattro componenti maggiore della revisione nei sorgenti. WorkTrail permette le versioni 0.x sul canale `dev` e richiede almeno 1.x per la stabile.

Questo esempio usa una versione esplicita di MarkVibe e il run che l’ha compilata.

```powershell
python scripts/release/release.py markvibe --channel stable --version 0.1.0.119 --run-id 50503365836 --dry-run
```

## Riprendere un'operazione

Se il caricamento si interrompe, uso l'ID del run stampato dal comando. Ripeto lo stesso comando, con gli stessi parametri e `--run-id`. Sostituisco il numero nel comando con quello del run scelto.

```powershell
python scripts/release/release.py voiceducker --channel dev --run-id 123456789
```

Con `--run-id` uso il commit registrato in quel run, anche se il branch è avanzato. Il run deve corrispondere al branch e al workflow del progetto e gli artefatti devono essere ancora disponibili. Gli asset già presenti devono avere i digest attesi. In caso di discrepanza il comando si ferma e lascia la bozza disponibile per l'ispezione. Per aggiungere un sottoprogetto aggiorno la mappa CI in `scripts/ci/projects.json` e i nomi degli artefatti e dei pacchetti in `scripts/release/projects.json`.
