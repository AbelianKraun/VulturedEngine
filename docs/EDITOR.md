# Creare e pubblicare un gioco con Vultured Editor

## Apri un progetto

Dalla radice del repository esegui:

```powershell
dotnet run --project src/Vultured.Editor
```

Senza argomenti, Vultured Editor mostra il launcher. L'editor del progetto si apre sempre massimizzato, con la barra del titolo; la larghezza e l'altezza della finestra del progetto diventano la dimensione quando la riduci. Un avvio automatico con `--frames` o con `--size` usa invece la dimensione richiesta, così le catture restano uguali su ogni monitor.
- **Progetti recenti:** un clic su un progetto recente lo apre, e lo apre anche **Invio** sulla riga selezionata. Con più di quattro progetti compare un campo per filtrarli per nome o cartella. Un progetto la cui cartella non esiste più appare in rosso; la **X** sulla riga lo toglie dalla lista senza toccare i file.
- **Pulsanti in alto:** **Open folder** apre un progetto esistente e **New project** ne crea uno. Tutti e due mostrano un pannello a destra; con **New project** indichi il nome, il modello e la cartella.
- **Modelli:** **Starter 3D** crea una scena `Main` con un piano e un cubo. **Empty scene** crea una scena `Main` vuota.
- **Cartella proposta:** è quella accanto all'ultimo progetto aperto, oppure i Documenti.
- **Primo avvio:** senza progetti recenti il launcher apre subito **New project**.
- **Aggiornamenti:** nello ZIP portabile e nell'installazione con Setup, il launcher controlla GitHub Releases all'avvio e mostra il risultato nella barra di stato in basso solo se c'è una versione stabile più recente. Il download mostra una barra con MB, velocità e tempo rimanente; **Cancel** lo interrompe e lascia l'editor attuale com'è. Nello ZIP portabile **Install and open** estrae la nuova versione accanto a quella attuale e la apre. Con Setup, **Install** verifica il nuovo Setup, lo avvia e chiude Vultured; il Setup aspetta che l'editor si chiuda e alla fine propone di riaprirlo. L'icona di aggiornamento ripete il controllo a mano.

La lista dei progetti recenti è salvata nel profilo utente.

Per scegliere la cartella di un nuovo progetto, compila l'editor e usa l'eseguibile:

```powershell
dotnet build src/Vultured.Editor
$editor = ".\src\Vultured.Editor\bin\Debug\net11.0\Vultured.Editor.exe"
$project = ".\artifacts\MioGioco"
& $editor init $project "Mio gioco"
& $editor edit $project Main
```

Il progetto contiene un file JSON `<nome>.vulturedproj`, la cartella `Scenes/` per le scene e `Assets/` per gli asset e i sorgenti C#. Un progetto nuovo, creato con `init` o dal launcher, ha `Assets/Scripts/` con il comportamento di esempio `Rotate.cs`. Come in Unity, uno script può stare in una cartella qualsiasi di `Assets/`, anche accanto al modello e ai materiali che usa, ad esempio `Assets/Enemies/Zombie/Zombie.cs`. Un file `.cs` fuori da `Assets/` non fa parte del gioco.

Le scene usano il formato versione 4: mesh, materiale e maschera ray tracing di un nodo stanno nel componente `meshRenderer`, e luci e camera sono nodi con i componenti `pointLight`, `spotLight`, `areaLight`, `directionalLight` e `camera`. L'editor non apre le scene in versione 1 o 2. Per convertire una scena in versione 1, esegui `dotnet run tools/migrate-mesh-renderer.cs -- <cartella del progetto>` dalla cartella del motore; aggiorna anche i prefab. Poi, per passare dalla versione 2 alla 3, esegui `dotnet run tools/migrate-entities.cs -- <cartella del progetto>`: la camera di scena diventa il nodo "Main Camera", il sole il nodo "Sun" e le liste di luci i nodi "Point light 1", "Spot light 1", "Area light 1" e così via, con la stessa resa. I prefab non cambiano. Infine, per passare dalla versione 3 alla 4, esegui `dotnet run tools/migrate-water.cs -- <cartella del progetto>`: l'oceano della scena diventa il nodo "Ocean" con un componente **Water** infinito, ogni **River water** diventa **Water** con forma Mesh e onde Flow, e il **River node** di un Ripple emitter diventa **Water node**; aggiorna anche i prefab. Un progetto con la vecchia cartella `Scripts/` in cima va convertito con `dotnet run tools/migrate-scripts-to-assets.cs -- <cartella del progetto>`: sposta gli script in `Assets/Scripts/` mantenendo le sottocartelle (con `git mv` se il progetto è in un repository git), elimina `Scripts/` e aggiorna `Scripts.csproj`, la soluzione e `.vscode`. Classi e namespace non cambiano, quindi le scene restano valide. Tutti gli script si possono rieseguire senza effetti. Il componente `model` (Linked glTF model) non esiste più: una scena che lo contiene non si apre e va ricreata istanziando il modello, che diventa nodi con Mesh Renderer e, se animato, un Animator.

Usa **File → New project** o **File → Open project** per cambiare progetto. Se ci sono modifiche in una scena aperta, l'editor chiede se salvare o scartare. Usa **File → Open scene** e **File → New scene** per lavorare sulle scene del progetto corrente.

Nella scheda **Project** dell'inspector puoi impostare nome, versione, scena di avvio, finestra, layer, tag e associazioni di input. **Build settings** contiene l'elenco ordinato delle scene da esportare e le impostazioni del player. Il campo JSON `version` identifica il formato del manifest. `projectVersion` è la versione del gioco, usata come valore iniziale per l'export.

## Compila e avvia il debug degli script

Apri **File → Open in IDE**. L'editor apre la soluzione `<nome>.slnx` in Visual Studio se trova `devenv`. Altrimenti apre la cartella in VS Code. In VS Code, usa C# Dev Kit per caricare la soluzione. Entrambi gli IDE usano `Scripts.csproj` per IntelliSense e per compilare i file C# sotto `Assets/`. Un file `.cs` fuori da `Assets/` non fa parte del gioco. Se il progetto ha un `Scripts.csproj` generato da una versione precedente, **Open in IDE** lo aggiorna.

```powershell
& $editor ide $project
dotnet build "$project\Mio-gioco.slnx"
```

Il comando `ide` e **Open in IDE** aggiornano i file generati con i percorsi dell'installazione corrente. Se personalizzi un file, rimuovi il commento iniziale `Generated by Vultured Editor` per conservarlo al prossimo aggiornamento. Il progetto usa un `ProjectReference` se trova i sorgenti del motore nel checkout. Negli altri casi usa `Vultured.dll` e i riferimenti dell'installazione dell'editor. Ricompila l'editor quando aggiorni i sorgenti del motore.

Play e il player avviato da `play` compilano una copia dei sorgenti con Roslyn tramite l'SDK. La build dell'IDE usa le stesse impostazioni C# e la configurazione Debug predefinita. Il processo di gioco carica l'assembly compilato dall'editor. I simboli incorporati rimandano ai file originali in `Assets/`.

- In VS Code, apri **Run and Debug** e scegli **Vultured: Launch editor** o **Vultured: Launch player**. Il task **Vultured: Build scripts** esegue il build prima di avviare il processo. Nell'editor, premi **Play** per eseguire gli script.
- Per collegarti a un processo già avviato, scegli **Vultured: Attach** in VS Code oppure **Debug → Attach to Process** in Visual Studio. Seleziona il processo dell'editor o del player e imposta un breakpoint in un `Behaviour`.

### Leggi un'associazione di input

In **Project → Input bindings**, aggiungi `Jump=Space` e salva. All'avvio di Play, il nome `Jump` corrisponde al tasto Spazio. Lo stesso manifest inizializza le associazioni nel player esportato.

```csharp
using Vultured;

public sealed class JumpIndicator : Behaviour
{
    public override void Update(Vultured.Time time)
    {
        Node.Visible = App.InputBindings.IsDown("Jump");
    }
}
```

Collega `JumpIndicator` a un nodo per renderlo visibile mentre tieni premuto il tasto. Usa `Get`, `Set` e `Remove` per leggere, cambiare o rimuovere un'associazione durante la sessione.

## Modifica la scena

- Fai clic sulla geometria o sull’icona di un oggetto nella vista 3D. Puoi selezionarlo anche dalla gerarchia. Premi **F** per inquadrare la selezione e **G** per mostrare o nascondere la griglia. Per muovere la camera vedi [Naviga nella vista 3D](#naviga-nella-vista-3d).
- Aggiungi un oggetto con **+ Add**. Trascinalo nella gerarchia per cambiargli padre. Il cambio di padre conserva il transform locale.
- Luci e camere sono oggetti della gerarchia, con la loro icona. **+ Add → Light** crea una luce Point, Spot, Area o Directional, **+ Add → Camera** una camera (la prima di una scena senza camera principale diventa **Main**). Sposta e ruota il nodo con i gizmo per spostare e puntare la luce: illumina lungo l'asse locale −Z. Colore, intensità, portata, angoli, ombre e cookie si modificano dal vivo nella scheda del componente. Il sole è la prima luce Directional visibile; la scheda delle altre lo segnala. La camera con **Main** è la vista del gioco e del Play.
- Premi **Ctrl+D** per duplicare gli oggetti selezionati con tutti i figli. La copia compare subito dopo l'originale con il nome `Nome (1)`, ID nuovi e gli stessi componenti, comportamenti, mesh e materiali. I riferimenti fra nodi della copia, come i corpi di un giunto o la spline seguita da un follower, puntano ai nodi copiati. I riferimenti a nodi esterni restano invariati.
- **Ctrl+C** copia la selezione e i figli negli appunti di sistema come JSON di scena. **Ctrl+V** li incolla come figli dell’oggetto attivo, o della radice se non c'è selezione, con ID nuovi a ogni incolla. Puoi incollare anche in un'altra scena o in un'altra istanza dell'editor.
- Premi **F2** per rinominare il nodo selezionato nella gerarchia. **Invio** conferma e **Esc** annulla. Anche un clic altrove conferma. La rinomina si annulla con **Ctrl+Z**. Un doppio clic su un nodo della gerarchia lo inquadra nella vista, come in Unity.
- Il tasto destro su un nodo apre il menu con **Rename**, **Duplicate**, **Copy**, **Paste as child** e **Delete**. Gli stessi comandi, con **Undo**, **Redo**, **Select all** (Ctrl+A), **Parent to active** (Ctrl+G), **Frame selection**, **Follow selection**, **New empty node**, **Toggle active**, **Align with view**, **Move to view** e **Snap selection to grid**, sono nel menu **Edit**. **Parent to active** sposta i nodi selezionati sotto quello selezionato per ultimo, come trascinarli su di lui nella gerarchia. I menu mostrano le scorciatoie impostate in **Preferences**. **Canc** elimina la selezione dopo la conferma.
- Il campo **Search nodes** sopra la gerarchia mostra i nodi il cui nome contiene il testo cercato, senza distinguere maiuscole e minuscole. Gli antenati dei risultati restano visibili in grigio e si espandono da soli. Il campo di ricerca del pannello **Assets** filtra allo stesso modo asset e script, nella cartella aperta o in tutto il progetto.
- Modifica posizione, rotazione, scala e visibilità nell’inspector. La rotazione si inserisce in gradi (X beccheggio, Y imbardata, Z rollio) e la scena la salva come quaternione. **Render layers** elenca i layer del progetto per nome.
- Usa **Inspector → Scene → Main camera** per cambiare proiezione, clipping e inquadratura della camera.
- Importa un modello glTF, GLB o OBJ dal pannello **Assets**. Fai doppio clic sull'asset per aggiungerlo alla scena. L'editor crea un nodo per ogni nodo del file e un **Mesh Renderer** per ogni primitiva, con mesh e materiale `glb:<file>#<percorso>`. Per i modelli animati o con skinning aggiunge al nodo radice un **Animator** che nomina il file: le clip muovono i nodi e le skin deformano i Mesh Renderer sotto di esso. I nodi si modificano, si spostano e si cancellano come gli altri.
- Salva con **Ctrl+S**. Usa **Ctrl+Z** e **Ctrl+Y** per annullare e ripetere una modifica.

Le modifiche CLI e MCP vengono salvate subito. La finestra ricarica una scena modificata su disco quando non ci sono modifiche locali. Se la scena è aperta con modifiche locali, l'editor segnala il conflitto e blocca il salvataggio fino al ricaricamento.

## Disponi i pannelli e configura l’editor

Usa **View** per chiudere o riaprire un pannello; la **X** sulla scheda di un pannello lo chiude. Nel layout iniziale il pannello **Assets** occupa il fondo della finestra per tutta la larghezza, come la finestra Project di Unity, con **Source control** come scheda accanto. Sopra stanno la gerarchia a sinistra, la vista al centro e l'inspector a destra, con **Bake** e **History** come schede accanto. Trascina il bordo superiore di **Assets** per cambiarne l'altezza. Un progetto con un layout salvato prima di questa disposizione passa una volta al nuovo layout iniziale all'apertura; da lì in poi l'editor conserva le modifiche che fai. Nella vista, ogni luce mostra la sua icona; il raggio o il cono compaiono solo per la luce selezionata. In **Preferences**, scegli il tema del progetto. [Sistema visivo dell'editor](EDITOR_DESIGN.md).

Trascina il bordo tra due pannelli per ridimensionarli. Trascina una scheda fuori dal dock per renderla flottante nella finestra dell’editor. Per agganciarla, trascinala su uno degli indicatori di aggancio. Il layout viene salvato in `.editor-layout.ini` nella cartella del progetto. Usa **View → Reset layout** per ripristinare la disposizione iniziale.

Apri **Preferences** con l'icona a ingranaggio della barra superiore o da **View**. Scegli il tema **Charcoal** (predefinito), **Dark**, **Ocean**, **Forest**, **Amethyst** o **Midnight**. Per cambiare una scorciatoia, fai clic sulla combinazione corrente e premi il nuovo tasto con gli eventuali modificatori. **Esc** annulla l’assegnazione. Le preferenze si salvano in `.editor-preferences.json` nella cartella del progetto, con il campo `ShortcutsVersion`. Quando apri preferenze salvate con una versione precedente delle scorciatoie, l'editor conserva le tue assegnazioni tranne quelle che ora occupano il tasto predefinito di un altro comando: in quel caso vince il predefinito, che segue Unity.

### Scorciatoie

I comandi **Scena** funzionano solo quando hanno il focus la vista 3D o la gerarchia; gli altri ovunque. Mentre scrivi in un campo di testo i tasti vanno al campo. Il passaggio del mouse su un comando in **Preferences → Shortcuts** ne mostra l'ambito.

| Tasto | Comando | Ambito |
| --- | --- | --- |
| **Q** / **W** / **E** / **R** / **T** / **Y** | Strumento View (mano), Move, Rotate, Scale, Rect, Transform | Scena |
| **F** | Inquadra la selezione | Scena |
| **Shift+F** | Segui la selezione mentre si muove (un altro gesto di camera la ferma) | Scena |
| **Z** | Perno sul pivot dell'oggetto attivo o sul centro della selezione | Scena |
| **X** | Assi locali o globali | Scena |
| **V** (tieni premuto) | Snap ai vertici durante lo spostamento | Scena |
| **G** | Mostra o nascondi la griglia | Scena |
| **Ctrl+D** | Duplica | Scena |
| **Ctrl+C** / **Ctrl+V** | Copia e incolla nodi | Scena |
| **Ctrl+A** | Seleziona tutto | Scena |
| **Ctrl+G** | Sposta la selezione sotto l'oggetto attivo | Scena |
| **F2** | Rinomina | Scena |
| **Canc** | Elimina la selezione, dopo la conferma | Scena |
| **Ctrl+Shift+N** | Nuovo nodo vuoto | Globale |
| **Alt+Shift+A** | Attiva o disattiva la selezione | Globale |
| **Ctrl+Shift+F** | Porta la selezione nella posizione e nell’orientamento della camera di scena | Globale |
| **Ctrl+Alt+F** | Porta la selezione al perno della vista, senza ruotarla | Globale |
| **Ctrl+\\** | Allinea la selezione alla griglia di snap | Globale |
| **Ctrl+P** | Play / Stop | Globale |
| **Ctrl+Shift+P** | Pausa / Riprendi | Globale |
| **Ctrl+Alt+P** | Avanza di un frame in pausa | Globale |
| **Ctrl+S** / **Ctrl+Z** / **Ctrl+Y** | Salva, annulla, ripeti | Globale |
| **Shift+F1** | Libera il cursore durante il Play | Globale |
| **F11** | Gioco a tutta finestra durante il Play | Globale |

Apri **Profiler** da **View**. La finestra mostra FPS, oggetti disegnati e draw call, heap gestito, byte allocati per frame sul thread dell’editor e allocazioni GPU. Le sezioni CPU e GPU riportano le medie mobili dei tempi del renderer in millisecondi.

## Usa il gizmo e la camera di scena

- Tieni premuto **Shift** per aggiungere oggetti o **Ctrl** per invertire la loro selezione. Trascina nella vista 3D per selezionare gli oggetti i cui ingombri proiettati toccano il rettangolo. I modificatori valgono anche per il rettangolo. Le icone di audio, collider e giunti selezionano il nodo del componente.
- La barra in alto a sinistra della vista 3D è una pillola semitrasparente con gruppi di icone separati da una linea sottile: gli strumenti, poi **Pivot** / **Center**, **Global** / **Local** e la proiezione, poi lo snap e il menu **View**. Ogni icona ha un tooltip con il nome e la scorciatoia. Se la vista è stretta, la barra va su due righe e la croce degli assi scende sotto di lei.
- Scegli lo strumento nel primo gruppo della barra, dove quello attivo è evidenziato, o con **Q W E R T Y**, come in Unity. **View** (Q) non mostra il gizmo: il tasto sinistro trascina la vista. **Move** (W) ha frecce per gli assi e quadrati per i piani XY, YZ e XZ, sempre sul lato rivolto alla camera. **Rotate** (E) ha un anello per asse. **Scale** (R) ha un cubetto per asse e uno centrale per la scala uniforme. **Rect** (T) disegna il rettangolo che contiene la selezione sul piano più rivolto alla camera: trascina un angolo o un lato per ridimensionarla con il lato opposto fermo, oppure l'interno per spostarla sul piano. **Transform** (Y) unisce frecce, piani, anelli e scala uniforme.
- **Pivot** / **Center** (Z) mette il gizmo sull'origine dell'oggetto attivo o al centro delle origini dei sottoalberi selezionati. **Global** / **Local** (X) usa gli assi della scena o dell’oggetto attivo. L'icona mostra lo stato attuale (mirino per Pivot, quadrato con punto per Center, globo per Global, cubo per Local) e un clic passa all'altro.
- L’inspector **Object** mostra i valori locali dell’oggetto attivo. Una modifica di gruppo applica a tutti gli oggetti la stessa variazione di posizione, rotazione o scala locale. **Visible** imposta la visibilità del gruppo. Un trascinamento del gizmo o di un campo dell’inspector si annulla con un solo **Ctrl+Z**. **Esc** annulla un trascinamento del gizmo in corso.
- Apri **View → Component overlays** per mostrare o nascondere icone e wireframe. Attiva **View → Collider handles** o **Collider gizmo** nell’inspector del corpo per usare le maniglie del collider selezionato.
- Fai clic su un asse con segno per orientare la camera e passare alla vista ortografica. L'icona della proiezione, una piramide in prospettiva e un quadrato in ortografica, cambia proiezione al clic. In ortografica puoi regolare la dimensione della vista con **View → Ortho half height**.
- Usa **View → Camera bookmarks** per salvare, richiamare o liberare uno dei quattro slot. Ogni slot conserva posizione, orientamento, proiezione e perno della camera di scena. L’editor salva gli slot del progetto in `.editor-views/<scena>.json`.

### Naviga nella vista 3D

La navigazione segue Unity e non richiede di tenere premuto il tasto destro. I gesti valgono con il puntatore sulla vista; i tasti quando la vista ha il focus, che un clic qualsiasi le dà.

- **Tasto centrale** trascinato, o **tasto sinistro** con lo strumento **View** (Q): sposta la vista.
- **Alt + tasto sinistro**: orbita intorno al perno della vista.
- **Rotella**, o **Alt + tasto destro** trascinato: avvicina e allontana dal perno.
- **Frecce**: avanti, indietro e di lato sul piano orizzontale. **Shift** accelera.
- **Tasto destro** tenuto premuto: guarda intorno. Intanto **WASD** muove, **E** e **Q** salgono e scendono, **Shift** accelera e la rotella cambia la velocità di volo.
- **F** inquadra la selezione e porta lì il perno; **Shift+F** la segue finché non muovi la camera.

### Usa lo snap

- Tieni premuto **Ctrl** mentre trascini il gizmo per procedere a incrementi: spostamento in metri, rotazione in gradi, scala come fattore. La calamita nella barra della vista è **Always snap**: accesa, applica gli incrementi senza **Ctrl**. La freccia accanto apre il menu dei passi; il tooltip della calamita mostra quelli attuali. Con assi **Global** lo spostamento allinea il perno alla griglia; con assi **Local** procede a incrementi dall’origine del trascinamento.
- Tieni premuto **V** con **Move** o **Transform**: il vertice delle mesh selezionate più vicino al cursore si evidenzia. Trascinalo e la selezione si sposta finché quel vertice coincide con il vertice di un'altra mesh più vicino al cursore. Lo snap usa la geometria CPU delle mesh, incluse quelle generate a runtime.
- Tieni premuti **Ctrl+Shift** mentre trascini una freccia o un piano del gizmo di spostamento: il perno della selezione scorre sulla superficie sotto il cursore. Con **Align to surface normal** nel menu dei passi di snap ruota anche, allineando il suo asse Y alla normale.
- **Edit → Snap selection to grid** (**Ctrl+\\**) arrotonda la posizione nel mondo di ogni oggetto selezionato al passo di spostamento.
- La griglia sul piano y = 0 cambia passo con l’altezza della camera, rinforza una linea ogni dieci e sfuma in lontananza.

## Importa e riusa gli asset

Il pannello **Assets** mostra a sinistra l'albero della cartella `Assets/` del progetto e a destra il contenuto della cartella aperta. Il contenuto parte come griglia di riquadri con l'anteprima e il nome, come il Content Browser di Unreal. I pulsanti di zoom in alto a destra, o **Ctrl** + rotellina sopra il contenuto, ingrandiscono o rimpiccioliscono i riquadri; oltre il riquadro più piccolo la griglia diventa una lista. Lo zoom si salva nelle preferenze del progetto. Sopra il contenuto, il campo di ricerca filtra per nome o cartella, il menu **All types** mostra un solo tipo di file (modelli, materiali, prefab, texture, audio, video, codice o altro) e **This folder** / **Project** sceglie se cercare nella cartella aperta e nelle sue sottocartelle o in tutto `Assets/`. Con un filtro attivo, i risultati compaiono tutti insieme, senza sottocartelle. Trascina il divisore per allargare l'albero. Fai clic su una cartella per aprirla, oppure fai doppio clic su una sottocartella a destra. Crea una cartella con **New → Folder** o con il tasto destro su uno spazio vuoto a destra. Il tasto destro su una cartella dell'albero offre **Show in file explorer**. Trascina un file sulla finestra per importarlo nella cartella corrente oppure incolla il percorso nel campo accanto a **Import file**. Gli asset importati vanno sempre sotto `Assets/`. I file `.cs` sotto `Assets/` sono script: compaiono nella cartella con gli altri file, non vengono importati né cotti e non ricevono un file `.meta`. Per glTF e OBJ, tieni le dipendenze nella cartella sorgente o in una sua sottocartella. L'editor copia anche buffer, librerie MTL e immagini referenziate.

Trascina un asset dal pannello **Assets** nella vista 3D o nella gerarchia, come in Unity. Ogni rilascio si annulla con un solo **Ctrl+Z**.

- **Modello** o **prefab** nella vista: mentre trascini, l'oggetto compare appoggiato sulla superficie sotto il cursore, o sul piano y = 0 se sotto non c'è niente, e lo segue. Al rilascio diventa un nodo con i suoi **Mesh Renderer** (un prefab diventa un'istanza collegata) e resta selezionato. Con **Ctrl** la posizione si allinea al passo di snap. Se esci dalla vista o annulli, l'anteprima sparisce senza lasciare traccia.
- **Modello** o **prefab** sulla gerarchia: il quarto superiore di una riga lo inserisce prima del nodo, quello inferiore dopo, il centro come figlio.
- **Materiale**: si assegna al **Mesh Renderer** dell'oggetto sotto il cursore, che si evidenzia durante il trascinamento.
- **Texture**: crea una volta `Materials/<nome>.material.json` con la texture come albedo e lo assegna all'oggetto sotto il cursore. Rilasci successivi della stessa texture riusano quel materiale.
- **Script**: si aggiunge come comportamento all'oggetto sotto il cursore, nella vista o nella gerarchia.
- **Clip WAV**: aggiunge un **Audio Source** all'oggetto sotto il cursore, o crea un nodo con l'Audio Source nel punto indicato.

| Tipo | Sorgenti e impostazioni |
| --- | --- |
| Modello | glTF, GLB, OBJ e MTL. |
| Texture LDR | PNG, JPEG, TGA e BMP. **Color space** imposta sRGB o lineare. **Normal map** usa BC5 quando i campioni lo consentono. **Store RGBA8** conserva i canali senza compressione a blocchi. |
| Texture elaborata | KTX2 con formati supportati dal motore. Mantiene mip, formato e spazio colore. |
| Ambiente | Radiance HDR con componenti lineari a virgola mobile. |
| Audio e terreno | WAV PCM a 16 bit, mono o stereo. Heightmap PNG o RAW a 16 bit. |

OBJ supporta facce poligonali semplici, indici relativi, coordinate UV, normali e gruppi di smoothing. Il parser MTL legge `Kd`, `d`, `Tr`, `Ns` e `map_Kd` con un percorso relativo. FBX ed EXR sono importatori futuri. Richiederanno rispettivamente un lettore FBX nativo e una libreria OpenEXR.

Seleziona un asset e apri **Inspector → Asset** per vedere il GUID, l'anteprima e le impostazioni. Applica le modifiche con **Save import settings**. L'editor rielabora gli asset modificati in `Assets/` quando torni in modalità di modifica. Usa **Reimport** per copiare una nuova versione dal percorso sorgente.

Il progetto salva un file JSON `<sorgente>.meta` accanto a ogni asset importato. La migrazione crea i file mancanti e legge le impostazioni dei vecchi `.import.json`. Le scene esistenti continuano a usare i propri percorsi. Conserva i `.meta` nel controllo versione. Sposta l'asset con il suo `.meta` oppure usa `asset_move` da CLI o MCP. Il GUID resta stabile. Se una scena usa il vecchio percorso, aggiornalo dopo lo spostamento. Sposta insieme ai modelli anche le dipendenze relative.

Usa **New → Material** per creare un file `.material.json`. Modifica i parametri della superficie nell'inspector dell'asset e salva con **Save material**. Su un nodo con mesh, scegli l'asset in **Material** del componente **Mesh renderer**. Tutti i nodi che lo usano ricevono le modifiche salvate. Il componente **Surface material** applica una superficie locale al nodo.

## Crea prefab e varianti

Seleziona un nodo con i suoi figli e usa **Assets → New → Prefab from selection**. Fai doppio clic sul file `.prefab.json` per aggiungere un'istanza. Il prefab può contenere a sua volta istanze collegate. Se crei un asset a partire dalla radice di un'istanza, **Variant from selection** salva le modifiche come variante del prefab di partenza.

Modifica i nodi dell'istanza dalla gerarchia e dall'inspector. Le modifiche locali hanno la precedenza sugli stessi campi del prefab. **Apply overrides** aggiorna l'asset collegato, **Revert** ripristina i valori correnti dell'asset e **Unpack** stacca il collegamento esterno. **Refresh** nel browser rilegge gli asset modificati fuori dall'editor. I riferimenti fra nodi del prefab vengono rimappati a ogni nuova istanza.

## Apri più scene

Fai clic su una scena nella scheda **Scenes** per renderla attiva. Le altre scene aperte conservano selezione, cronologia e modifiche locali. Per vedere più scene insieme, usa **Open additively** dal menu contestuale o **Show alongside active scene** su una scena già aperta. Modifica e salva la scena attiva con **Ctrl+S**. Usa **Save all scenes** per salvare tutte le modifiche.

Il viewport mostra i nodi delle scene additive, luci comprese. Il Play e il player esportato caricano anche i componenti e i comportamenti. La scena attiva fornisce camera, terreno e impostazioni globali. I file delle scene restano separati nel progetto. Per avviare lo stesso gruppo dalla CLI, passa `--additive Props,Lighting` a `edit` o `play`.

## Usa Git nell'editor

Apri **Source control** dalla barra di stato. Puoi mostrare o nascondere il pannello anche da **Inspector → Project**. L'editor cerca `git` in `PATH`. Se il progetto è fuori da un repository, fai clic su **Init repository**.

Il pannello mostra il branch e i commit di vantaggio e ritardo rispetto all'upstream noto a Git. **Staged** elenca le modifiche pronte per il commit, **Unstaged** quelle su disco e **Untracked** i file nuovi. I simboli nelle liste **Assets** e **Scenes** riportano i due codici dell'indice e del file su disco. `[?]` indica un file non tracciato e `[!]` un conflitto.

- Seleziona un file per vedere il diff. Per le scene JSON con ID stabili, il diff elenca i nodi aggiunti, rimossi o modificati e le proprietà cambiate. In caso di conflitto o se il formato della scena impedisce il confronto, l'editor mostra il diff di Git.
- Usa **Stage** per aggiungere una modifica all'indice e **Unstage** per toglierla. Per registrare tutto l'indice del repository, scrivi un messaggio e fai clic su **Commit**.
- Usa **Discard** per ripristinare il file su disco dalla versione nell'indice. Su un file non tracciato, **Discard** elimina il file. Conferma l'operazione nella finestra di dialogo. Per scartare anche una modifica già in stage, usa prima **Unstage**. Salva le scene aperte prima di scartare.
- Usa **Pull** per aggiornare il branch con un fast-forward e **Push** per inviare i commit. Configura il remoto, l'upstream e le credenziali con Git. L'editor usa i credential helper e i prompt grafici di Git e mostra l'output in **Console**. Salva le scene aperte prima di fare pull.
- Usa **History** per leggere fino a 20 commit del file. Puoi aprirla anche con **Source control history** dal menu contestuale di un asset o di una scena.

`init` crea i modelli `.gitignore` e `.gitattributes` per il progetto. Il primo esclude gli output di build, le cache e il layout locale dell'editor. Il secondo identifica gli asset binari e suggerisce come scegliere Git LFS per file grandi. Git LFS è facoltativo.

### Registra il merge driver delle scene

Il driver confronta base, nostra versione e loro versione. Usa gli ID per seguire i nodi anche quando cambiano padre. Unisce le proprietà JSON indipendenti e tratta ciascun array di valori come un'unità. Salva nell'editor le scene legacy per rendere persistenti gli ID.

1. Aggiungi questa riga a `.gitattributes` del progetto e condividila tramite Git.

   ```gitattributes
   *.scene.json merge=vultured-scene
   ```

2. Esegui questi comandi in ciascun clone. Sostituisci il percorso con quello assoluto del tuo eseguibile.

   ```powershell
   git config merge.vultured-scene.name 'Vultured scene merge'
   git config merge.vultured-scene.driver '"C:/Vultured/bin/Vultured.Editor.exe" merge-scene "%O" "%A" "%B" "%A"'
   ```

Il comando diretto è `Vultured.Editor merge-scene <base> <ours> <theirs> <out>`. Git passa i tre file temporanei e usa la nostra versione come destinazione. Il comando esce con codice 0 dopo un merge riuscito. In caso di conflitto esce con codice 1, indica su stderr i nodi e le proprietà da rivedere e conserva nella scena i valori della nostra versione per le proprietà in conflitto. Se le due gerarchie non possono essere unite, conserva la scena della nostra versione per intero. Git mantiene le tre versioni nell'indice fino alla risoluzione. Apri la scena, risolvi i conflitti indicati e usa **Stage** per registrare il risultato.

## Leggi i log nella console

Fai clic su **Console** nella barra di stato, o sul messaggio di stato, per aprire il pannello **Console**. Il pulsante mostra il numero di errori e di avvisi. La console raccoglie i messaggi di `Log` dall'avvio, compresi gli errori di compilazione degli script, le eccezioni dei comportamenti in Play con lo stack trace e i messaggi della barra di stato. I log continuano ad andare anche su stderr.

- Le caselle **Info**, **Warnings** ed **Errors** mostrano o nascondono un livello e riportano quanti messaggi ne contiene la console.
- **Search** filtra i messaggi per testo, senza distinguere maiuscole e minuscole.
- **Collapse** raggruppa i messaggi identici nella posizione del primo e ne mostra il numero tra parentesi.
- **Auto-scroll** segue i nuovi messaggi finché resti in fondo all'elenco. **Clear** svuota la console.
- Un clic su una riga mostra il messaggio completo. Il tasto destro offre **Copy message**.

La console conserva gli ultimi 1000 messaggi.

## Usa le funzionalità di Vultured in una scena

| Funzionalità | ImGui | CLI e MCP |
| --- | --- | --- |
| Cielo e nuvole volumetriche | **Scene → Sky and clouds** | `environment_set` |
| Cielo fisico con ora del giorno | **Scene → Sky and clouds** | Non disponibile |
| Sole: direzione dalla rotazione del nodo, colore e intensità | **Add object → Light → Directional** | `node_add` con `primitive` `Directional light`, `component_set` con `directionalLight` |
| Luci puntiformi, spot e ad area con texture | **Add object → Light** (Point, Spot, Area), **Object → Add component → Lighting** | `node_add` con `primitive` `Point light`, `Spot light` o `Area light`, `component_set` con `pointLight`, `spotLight` o `areaLight`, `asset_import_image` |
| Camera principale e camere secondarie | **Add object → Camera**, componente **Camera** (`Main`) | `node_add` con `primitive` `Camera`, `component_set` con `camera`, `camera_set` |
| Skybox HDR, esposizione, bloom, god rays, lens flare, post-processing, nebbia volumetrica, GTAO e SSR | **Scene → Image and post-processing** | `presentation_set` |
| Contorni, subsurface scattering e nebbia del testo 3D | **Scene → Image and post-processing** | Non disponibile, `scene_inspect` li mostra in `rendering` |
| Risoluzione, MSAA e VSync | **Project** | `project_configure` |
| Mesh e materiale di un nodo | **Object → Add component → Mesh renderer** | `component_set` con `meshRenderer` |
| Materiali Lit e Toon, texture e sagoma inverted hull | **Object → Add component → Surface material** | `component_set` con `material` |
| Pittura di texture attraverso le UV | **Paintable surface** e **Texture paint** | `component_set` con `paint`, `surface_paint`, `scene_raycast` |
| Particelle e fiamme volumetriche | **Particle emitter**, **Volumetric flame** | `component_set` con `particles` o `flame` |
| Scie a nastro che seguono un nodo in Play | **Trail emitter** | `component_set` con `trail` |
| Audio mono 3D, WAV e anteprima | **Audio source**, **Assets** | `asset_import_audio`, `component_set` con `audio` |
| Skinning e animazioni glTF | **Mesh Renderer**, **Animator** | `asset_model_inspect`, `asset_instantiate`, `component_set` con `meshRenderer` o `animator` |
| Camere, viewport, monitor | **Camera** | `component_set` con `camera` |
| Testo 3D | **3D text** | `component_set` con `worldText` |
| Mare, fiume, piscina, pozzanghera e increspature | **Water**, **Ripple emitter** | `component_set` con `water` o `ripple` |
| Tessuti e corpi deformabili | **Cloth**, **Soft body** | `component_set` con `cloth` o `softBody` |
| Nomi di layer, tag e matrice delle collisioni | **Project** e inspector del nodo | `project_layers_set`, `node_labels_set` |
| Corpi, collider, giunti e controller PhysX | **Physics body**, **Physics joint**, **Character controller** | `component_set` con `body`, `joint`, `character` |
| Veicoli a quattro ruote con sospensioni, pneumatici, trasmissione e guida da tastiera o gamepad | **Vehicle** | `component_set` con `vehicle` |
| Raycast, sweep, overlap e punto più vicino PhysX | **Scene → PhysX queries** | `physics_query_defaults`, `physics_query` |
| Heightmap, terreno a strati, LOD, erba e vegetazione | **Scene → Terrain** | `terrain_set`, `terrain_paint`, `terrain_sample`, `asset_import_heightmap` |
| Spline, estrusione, deformazione e percorsi per nodi o camera | **Spline path**, **Spline follower** | `component_set` con `path` o `follower`, `spline_sample` |
| Tween di trasformazione, ripetizioni, easing e curve | **Transform tween** | `component_set` con `tween` |
| GUI 2D di gioco e layout gerarchici | **UI widget**, **GUI layout** | `component_set` con `widget` |

**Add component** apre un menu diviso in gruppi (Rendering, Effects, Physics, Animation, Navigation, Audio and video, UI) con un campo di ricerca. La voce scelta si aggiunge subito al nodo con i valori predefiniti, in un solo passo di undo, e il suo accordion si apre. Un **Ripple emitter** aggiunto increspa l'acqua sotto il nodo; uno **Spline follower** aggiunto a un nodo senza spline punta alla prima spline della scena; un **Nav agent** parte con la destinazione nella posizione del nodo. Le voci che il nodo non può ricevere restano disattivate e il tooltip spiega il motivo: componente già presente, superficie già guidata da Cloth, Soft body o Water, mesh, modello, acqua o spline mancante, corpo in conflitto con Vehicle o Character controller, oppure l'errore di validazione dei valori predefiniti.

La scheda modifica il componente dal vivo, come il Transform: ogni campo scrive nel nodo appena cambia, senza **Apply**. Un trascinamento o un valore digitato è un solo passo di undo, chiuso quando rilasci il campo. Un valore non valido non viene scritto: il campo resta bordato di rosso con il valore digitato e sotto compare il motivo, finché non lo correggi o il componente cambia per altra via. La scheda legge il nodo a ogni frame, quindi mostra subito undo, redo, le modifiche di `component_set` da CLI o MCP e quelle degli script. Gli angoli sono in gradi e le grandezze con unità la riportano tra parentesi, ad esempio `Width (m)`, `Lifetime min (s)`, `Cone angle (°)`; i valori delle enumerazioni sono in sentence case (`First column`). Ogni componente è un accordion: fai clic sull'intestazione, con icona e nome, per chiuderlo o riaprirlo. L'editor ricorda per tipo quali accordion hai chiuso, quindi un Mesh renderer chiuso resta chiuso su ogni nodo finché l'editor resta aperto. **Remove component**, nel menu **⋯** a destra dell'intestazione, rimuove il componente. Gli accordion seguono l'ordine dei gruppi e **Add component** sta sotto l'ultimo. La CLI e MCP espongono i tipi, i campi e i valori predefiniti tramite `component_types`. `component_set` accetta modifiche parziali e `component_remove` rimuove un componente. Cerca gli ID dei nodi e gli indici delle luci in `scene_inspect`.

Per un cookie puntiforme assegna sei immagini quadrate della stessa misura nell'ordine **+X, −X, +Y, −Y, +Z, −Z**. Per l'audio spaziale usa un WAV PCM mono a 16 bit. Crea un terreno procedurale con **Configure terrain** o importa una heightmap PNG in scala di grigi o RAW a 16 bit. La fisica in Play e nel player usa la DLL nativa prodotta da `tools/build-physx.ps1`.

### Lavora con componenti e anteprime

- Sul nodo radice di un modello glTF, aggiungi **Animator**, scegli il file in **Asset** e un nome in **Clip**. In modalità Edit l'anteprima posa solo le skin; i nodi animati si muovono in Play. Scorri la timeline dei canali o usa **Play preview**. La clip scelta e le impostazioni si salvano nel nodo appena cambiano. Il grafico di **Transform tween** e **Trail emitter** permette di trascinare le chiavi. **Dope sheet** mostra la loro sola posizione nel tempo.
- In **Camera**, imposta **Viewport** come `x, y, larghezza, altezza` in unità normalizzate. Lascia le dimensioni di uscita a zero per una vista su schermo. Per un monitor, assegna due dimensioni positive e un nodo mesh in **Monitor node**. Usa **Play** per vedere il risultato.
- Un nodo con mesh ha il componente **Mesh renderer**. Scegli una primitiva in **Mesh** e un materiale predefinito o un file `.material.json` in **Material**. Mesh e materiale mostrano il nome dell'asset, ad esempio `Cube (built-in)` o `Materials/brass`. **Ray mask** sceglie i gruppi ray tracing della mesh: con **Nothing** la mesh è esclusa dagli effetti ray tracing. La scena usa gli stessi gruppi in **Ray tracing → Ray visibility mask**. Se Cloth, Soft body, Water con forma Mesh o una Spline path generano la mesh, l'intestazione del Mesh renderer lo indica tra parentesi. Fai doppio clic su un materiale in **Assets** per assegnarlo ai nodi selezionati; la barra di stato conferma l'assegnazione o chiede di selezionare un nodo. Le primitive aggiunte dalla gerarchia e i modelli glTF hanno già il componente. Una **Spline path** con geometria aggiunge un Mesh renderer vuoto e genera la sua mesh. In Play, se uno script disegna una mesh creata con `App.CreateMesh`, la scheda del Mesh renderer ne mostra vertici, triangoli e uso (statico o dinamico). Le mesh salvate da script con `App.SaveMeshAsset` compaiono in **Assets** quando il Play si ferma e si assegnano come ogni modello glTF.
- Aggiungi **Water** a un nodo per dargli acqua al livello della sua Y. I pulsanti **Ocean**, **River**, **Pool** e **Puddle** della scheda impostano forma e onde in un passo. **Shape** sceglie Infinite (fino all'orizzonte), Rectangle, Circle o Mesh (la mesh del nodo, ad esempio quella di una spline); **Wave model** sceglie Ocean, Flow o Still, e la scheda mostra solo i campi del modello scelto. Nella vista, rettangolo e cerchio mostrano il contorno dell'acqua e l'acqua infinita il quadrato delle increspature; trascina il nodo per spostare l'acqua e alzarne il livello. **Rain ripples** lascia che la pioggia della scena increspi l'acqua ferma o corrente dove nulla la ripara. Per l'acqua ferma o corrente, **Shore blend (m)** sfuma l'acqua nel terreno dove è più bassa di questo valore, **Wet shore (m)** bagna il terreno attorno fino a quest'altezza sopra il livello, **Screen reflections** specchia la scena quando la scena ha i riflessi in screen space attivi e **Roughness** regola la nitidezza del riflesso. Il pulsante **Puddle** li imposta tutti per una pozzanghera. Aggiungi **Ripple emitter** sull'acqua o sopra di essa: con **Water node** su "Water under this node" increspa l'acqua sotto l'emettitore, altrimenti quella del nodo scelto. Il cerchio dell'emettitore nella vista mostra il raggio.
- Aggiungi **Cloth** o **Soft body** a un nodo vuoto. La posa mondo del nodo determina lo stato iniziale. Il tessuto parte sul piano locale XZ. Per una bandiera, ruotalo e fissa il bordo con **Pin**. In presenza di corpi PhysX, il mondo deformabile usa le loro forme. In Play la superficie simulata sostituisce la mesh del **Mesh renderer** del nodo e usa il suo materiale; il nodo resta uguale nella gerarchia. Se il nodo non ha un Mesh renderer, il Play ne aggiunge uno vuoto e usa il colore del componente. L'inspector del Mesh renderer indica quale componente guida la mesh.
- Apri **GUI layout** dall'inspector di un nodo con **UI widget**, oppure da **View**. Cambia la risoluzione di prova e fai clic su un rettangolo per selezionare il widget. Modifica dimensioni, margini e ancore. Per l'aspetto completo dei widget, apri la scena in **Play**.
- Seleziona un WAV in **Assets** oppure usa **Preview audio** sul componente. La prova del componente usa volume e pitch della scheda e riproduce il suono senza attenuazione spaziale.
- Apri **Project → Layers, tags and collision matrix**. Assegna un nome a ogni slot usato, scrivi un tag per riga e configura le coppie in **Allowed pairs**. Salva. Assegna il tag e i layer di rendering nel nodo, e il layer fisico in **Physics body**. La matrice salvata si applica al prossimo **Play** e al player esportato.

## Aggiungi un comportamento C#

Gli script sono file `.cs` in una cartella qualsiasi di `Assets/`, e compaiono nel pannello **Assets** come gli altri file. Nel pannello **Assets** apri una cartella, premi **New** (o il tasto destro su uno spazio vuoto), scrivi `Rotate` e scegli **C# behaviour**. Il file `Rotate.cs` nasce nella cartella aperta e contiene una classe `Scripts.Rotate` che ruota il nodo su cui gira. L'editor lo compila subito. Fai doppio clic su uno script per aprirlo nell'IDE: Visual Studio se è installato, altrimenti VS Code con la cartella del progetto. Lo stesso comando è nel menu del tasto destro dello script, insieme a **Rename**, **Delete** e **Source control history**. Per spostare uno script, trascinalo su una cartella dell'albero: la classe non cambia, quindi i nodi che lo usano continuano a farlo. **Rename** rinomina anche la classe nel file e aggiorna i nodi della scena aperta; le altre scene che usano il vecchio nome vanno aggiornate a mano. Il nome del file è anche il nome della classe, quindi due script con lo stesso nome non possono esistere nel progetto, nemmeno in cartelle diverse. La CLI e MCP usano percorsi relativi al progetto, come `Assets/Scripts/Rotate.cs` o `Assets/Enemies/Zombie/Zombie.cs`: `script_create` accetta `folder` (ad esempio `Assets/Enemies/Zombie`, predefinito `Assets/Scripts`), `script_move` sposta o rinomina e `script_delete` elimina.

Per collegare uno script a un nodo, trascinalo dal pannello **Assets** sul nodo nella gerarchia o sul pulsante **Add behaviour** dell'inspector. In alternativa, seleziona il nodo, premi **Add behaviour** nella sezione **C# behaviours** e scegli `Scripts.Rotate`: il menu elenca i tipi compilati, con un campo di ricerca, e disattiva quelli già sul nodo. Puoi anche selezionare lo script e usare **Attach to selection** nella scheda **Asset** dell'inspector o nel menu del tasto destro. Il trascinamento e **Attach to selection** usano la classe con lo stesso nome del file, come in Unity. Ogni comportamento del nodo è un accordion come i componenti: il nome della classe, e sotto il tipo completo e il file dello script. Il menu **⋯** offre **Edit script**, che apre il file nell'IDE come il doppio clic nel pannello **Assets**, e **Remove behaviour**, che si annulla con **Undo** come **Remove component**. Anche il doppio clic sull'intestazione apre lo script. L'editor trova il file dal nome della classe; se nessun file sotto `Assets/` ha quel nome, **Edit script** resta disattivato. Lo stato aperto o chiuso appartiene al tipo e vale per tutti i nodi finché l'editor resta aperto. Da script o da MCP, `script_bind` con `attached: false` rimuove un comportamento con la stessa operazione. **Compile**, in fondo al menu **Add behaviour** e nella scheda **Asset** di uno script, mostra gli errori di compilazione o aggiorna i tipi disponibili. L’editor compila anche quando salvi, rinomini o elimini un file C# sotto `Assets/`. Le modifiche agli altri file di `Assets/` non avviano la compilazione. Disattiva **Compile C# on save** in **Preferences** per compilare solo su richiesta. Gli errori e i risultati compaiono nella console.

Premi **Play** o **Ctrl+P** per compilare i sorgenti e avviare una copia della scena. La camera dell’editor appare in **Scene**, la camera del gioco e la sua interfaccia appaiono in **App**. Trascina il divisore per ridimensionare le due viste. Fai clic su **App** per dare il focus al gioco. Un gioco può catturare il cursore solo mentre **App** ha il focus. Premi **Shift+F1** per liberare il cursore e tornare all'interfaccia dell'editor senza fermare il Play. Gli script non possono intercettare questo tasto. Fai di nuovo clic su **App** per restituire il cursore al gioco. Mentre il gioco tiene il cursore, la barra di stato ricorda il tasto, e un clic fuori da **App** resta al gioco. **Stop** restituisce sempre il cursore normale all'editor, qualunque cosa abbia chiesto lo script. Puoi cambiare il tasto in **Preferences → Shortcuts → Release cursor**. **Pause** o **Ctrl+Shift+P** sospende la simulazione. Mentre è in pausa, **Step** o **Ctrl+Alt+P** esegue un frame di 1/60 s. **Stop** o **Ctrl+P** torna alla scena in modifica.

Premi **F11**, o il pulsante a destra di **Step**, per portare **App** a tutta la finestra dell'editor durante il Play: i pannelli spariscono e la vista **Scene** non viene disegnata. Il gioco riceve tastiera, mouse e cattura del cursore come in **App**; **Shift+F1** libera il cursore anche qui. Per tornare al layout premi di nuovo **F11** o il pulsante in alto a destra, che compare quando il puntatore è libero e vicino al bordo superiore. **Esc** resta al gioco. **Stop** chiude sempre la modalità a tutta finestra. Puoi cambiare il tasto in **Preferences → Shortcuts → Game fullscreen**. Per avere il gioco sull'intero monitor, massimizza la finestra dell'editor.

Un comportamento deriva da `Vultured.Behaviour` e ha un costruttore pubblico senza argomenti. `Start()`, `Update(Vultured.Time)` e `Stop()` sono opzionali. Usa `Node` per accedere all'oggetto, `Scene` per la scena in esecuzione e `Input` per tastiera, mouse e controller tramite Silk.NET. Il runtime carica una nuova assembly a ogni Play. Per applicare una modifica al codice durante Play, ferma e riavvia la simulazione.

Il progetto `Vultured` contiene `SceneRuntime`, i componenti serializzabili, il caricamento dell'assembly dei comportamenti e il ciclo di vita. Una classe derivata da `Application` può creare `new SceneRuntime(this, Scene, assemblyBytes)` e chiamare `Update(Time)` a ogni frame. Il parametro `SceneRuntimeResources` consente di risolvere percorsi, texture e istanze già caricate dall'applicazione.

L'editor compila i sorgenti e modifica i componenti salvati nella scena. Durante il gioco usa `App.AddBehaviour<T>(node)`, `App.GetBehaviour<T>(node)` e `App.RemoveBehaviour(behaviour)` per cambiare i comportamenti attivi. Per i componenti ECS usa `App.Entities.Add<T>` e `App.Entities.Remove<T>`. Il runtime carica i componenti dichiarativi all'avvio della scena.

Da un comportamento puoi usare le API di Vultured per la logica di gioco. `App` espone ECS, tween, PhysX, GUI, Canvas2D, audio, AssetManager, renderer e dispositivo grafico. Usa `App.AssetPath("file")` per trovare un asset sia nel progetto sia nel player esportato. Per collegare eventi a un widget creato nell'editor, recuperalo con `App.GetWidget<T>(node)`. Per flussi grafici programmabili puoi usare `RenderTexture`, `DynamicTexture`, `AdditiveBrushStamp` e `Renderer.BeforeScene` da C#.

Su desktop, `App.SupportsRayMaterials` indica se il renderer può usare i materiali di scena nei riflessi RT e nel DDGI. `App.IsDeterministic` indica una sessione a passo fisso per le catture.

## Usa la CLI e collega MCP

`tools` restituisce gli schemi JSON delle operazioni. `call` scrive il risultato JSON su stdout. Gli errori vanno su stderr con un codice di uscita diverso da zero.

```powershell
& $editor tools
& $editor call $project scene_inspect '{"scene":"Main"}'
& $editor call $project node_add '{"scene":"Main","primitive":"Sphere","name":"Player"}'
& $editor call $project node_duplicate '{"scene":"Main","nodeId":"<id>"}'
& $editor call $project script_compile
& $editor call $project component_types
& $editor call $project asset_import_file '{"source":"D:/Assets/crate.glb","folder":"Props"}'
& $editor call $project prefab_instantiate '{"scene":"Main","asset":"Props/Crate.prefab.json"}'
& $editor call $project scene_inspect '{"scene":"Main","additive":["Props"]}'
& $editor call $project render_capture '{"scene":"Main","output":"Preview.png","frames":12}'
```

Per indirizzare un nodo, leggi il suo `id` con `scene_inspect`. Passa `expectedRevision` alle operazioni di modifica per applicarle alla revisione letta. Anche `script_write` accetta la revisione restituita da `script_read`. In caso di conflitto, rileggi il file prima di applicare la modifica.

Avvia il server con `Vultured.Editor.exe mcp <cartella-progetto>`. Esempio di configurazione per un client MCP che usa `mcpServers`:

```json
{
  "mcpServers": {
    "vultured-editor": {
      "command": "D:/Projects/Vultured/src/Vultured.Editor/bin/Debug/net11.0/Vultured.Editor.exe",
      "args": ["mcp", "D:/Projects/Vultured/artifacts/MioGioco"]
    }
  }
}
```

`nodes_transform` applica la trasformazione di gruppo del gizmo ai nodi indicati in `nodeIds`. Passa `tool`, `axis` e `amount`. Usa unità di mondo per `move`, gradi per `rotate` e una variazione del fattore per `scale`. Con `local: true`, l’ultimo ID distinto fornisce gli assi. `scene_view_bookmarks` legge i quattro slot di una scena.

Usa i percorsi assoluti del tuo checkout e del progetto. Il server stdio funziona con la finestra chiusa e offre le stesse operazioni di `call`, tra cui `script_read`, `script_write`, `script_compile`, `script_bind` e `build_export`.

`render_capture` avvia una finestra Vulkan per il numero di frame richiesto e restituisce il percorso del PNG. Passa `"editor":true` per includere i pannelli dell'editor. In MCP, `"includeImage":true` allega il PNG alla risposta se pesa al massimo 8 MiB. Le modifiche di scena, le query della geometria e quelle PhysX funzionano senza una finestra.

## Esporta e avvia il player

Apri **Build settings** e scegli la scena di avvio tra quelle incluse. Imposta la configurazione e il runtime di destinazione. **Save settings** salva la selezione in il file `.vulturedproj`. **Export player** salva le impostazioni ed esporta in una nuova cartella.

Il nome del prodotto determina il nome dell'eseguibile e il titolo della finestra. **Application icon** e **Startup splash** accettano percorsi relativi ad `Assets/`. Lo splash è facoltativo e mantiene le proporzioni dell'immagine durante il caricamento iniziale. Se lasci vuoto **Bundle identifier**, l'editor lo genera dal nome. Per le versioni distribuite, imposta un identificatore stabile come `com.example.miogioco`.

```powershell
& $editor call $project build_export '{"output":"Builds/Windows","scenes":["Main","Level2"],"name":"Mio gioco","version":"1.2.0","company":"Mio studio","bundleId":"com.example.miogioco","copyright":"© Mio studio","description":"Mio gioco per PC","icon":"icon.png","splash":"splash.png","configuration":"Release","runtime":"win-x64"}'
& "$project\Builds\Windows\Mio gioco.exe" --frames 300 --validation --screenshot "$project\player.png"
```

Quando passi `scenes`, il primo nome è la scena di avvio. Puoi cambiarla con `scene` scegliendo un nome della lista. Se ometti i due argomenti, la CLI usa le impostazioni salvate o la scena di avvio del progetto. Avvia il player con `--scene Level2` per provare direttamente una delle scene incluse.

Distribuisci tutta la cartella. Il player richiede .NET 11 e Vulkan 1.3. Il player avvia Canvas2D e la GUI di gioco e carica gli script già compilati di `Assets/`. La configurazione Debug attiva la validazione Vulkan se il layer è installato.

- Su Windows l'export incorpora l'icona a più risoluzioni e le informazioni di prodotto, azienda, versione, copyright e descrizione nell'eseguibile. L'icona si applica anche alla finestra del player.
- Su Linux l'export scrive un launcher `<bundle-id>.desktop` e, se configurata, l'icona PNG in `share/icons/hicolor/256x256/apps/`. Installa il launcher in `~/.local/share/applications/`. Se sposti il player, aggiorna i percorsi assoluti `Exec` e `Icon`. Un export creato fuori da Linux usa `/opt/<bundle-id>/` come percorso di installazione. [Specifica Desktop Entry](https://specifications.freedesktop.org/desktop-entry/1.4/exec-variables.html)
- Su macOS l'export genera un bundle `.app` con eseguibile e dati in `Contents/MacOS/`, icona in `Contents/Resources/` e identificatore e versione in `Contents/Info.plist`. Il bundle usa la versione numerica a tre componenti. [Struttura dei bundle macOS](https://developer.apple.com/library/archive/documentation/CoreFoundation/Conceptual/CFBundles/BundleTypes/BundleTypes.html)

Per esportare serve l'apphost del runtime di destinazione nel SDK o nella cache NuGet. Se esporti da Windows per Linux o macOS, usa `chmod +x` sul player dopo averlo trasferito. Per distribuire il bundle macOS tramite Gatekeeper, applica firma e notarizzazione dopo l'export.

`game.pack` contiene scene binarie, script compilati, asset `.easset` e un indice da GUID a percorso. Includi in `extraAssets` i percorsi degli asset caricati solo da script, anche per il caricamento tramite GUID. I video rimangono file multimediali ed entrano nel pack con il proprio formato. L'export web divide `game.pack` in parti gzip con un manifest, come descritto in [Pacchetto in parti](WEB.md#pacchetto-in-parti).

Editor ed export usano `Library/Assets/` per la cache. La chiave include versione del formato, ricetta, contenuto sorgente e contenuto delle dipendenze. L'export salva le texture LDR in KTX2 con mip calcolate in anticipo. Usa BC7 per il colore, BC5 per le mappe normali compatibili e RGBA8 per la ricetta senza compressione a blocchi. Ignora `Library/` nel controllo versione. Puoi eliminare la cartella per ricostruire la cache.

Per provare una scena salvata prima di esportare, esegui `Vultured.Editor.exe play <cartella-progetto> <scena>`. I flag `--frames N --validation --screenshot PATH` valgono anche per `edit` e `play`. Usa `--size 1440x900` per impostare la risoluzione di una cattura da `edit` o `launcher`.

Per registrare un video usa `--capture-dir CARTELLA` al posto di `--screenshot`. Il flag salva ogni frame come `frame-00001.png`, `frame-00002.png` e così via. Con `--frames` il passo è fisso a 1/60 s, quindi la sequenza dura frame/60 secondi. Puoi codificarla con FFmpeg, per esempio `ffmpeg -framerate 60 -i frame-%05d.png -c:v libx264 -pix_fmt yuv420p video.mp4`. La cattura non registra l'audio.

In `build_export` puoi passare `"additive":["Props","Lighting"]` per caricare queste scene accanto alla scena principale all’avvio. Ogni scena resta disponibile separatamente tramite `App.Scenes`. Il cooker risolve prefab, varianti e override prima di salvare le scene binarie. I materiali condivisi mantengono le chiavi usate da `App.Materials` e le loro texture vengono cucinate. Il manifest del player conserva nomi di layer, tag e matrice di collisione.

Nell’editor, `--play-on-start` avvia Play prima del primo frame. Con `--input-script PATH` puoi pilotare le scorciatoie con input in-process. Il file usa lo stesso formato di `tools/input-test.ps1`. Le righe `key ControlLeft down`, `key ShiftLeft down`, `key P down`, `wait 0` e poi i rilasci (`key P up`, `key ShiftLeft up`, `key ControlLeft up`) mettono in pausa; `mouse X Y`, `mouseby DX DY` e `button Middle down` pilotano la navigazione e i gizmo. `type Crate` scrive testo nel campo attivo e `scroll -3` muove la rotella, così uno script può cercare un componente o scorrere l'inspector.

```powershell
& $editor edit $project Main --frames 300 --validation --input-script gestures.txt --screenshot viewport.png
```

### Prepara le librerie native del target

L'export supporta `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64` e `osx-arm64`. L'SDK deve avere l'apphost del RID richiesto nella cache locale. L'editor cerca il progetto `src/Vultured.Player/Vultured.Player.csproj` nel checkout. Imposta `VULTURED_PLAYER_PROJECT` al suo percorso se avvii l'editor da un'altra cartella.

Su Windows x64 usa `tools/build-physx.ps1` e `tools/fetch-ffmpeg.ps1` per preparare i binari nativi. Per Linux e macOS esegui sul target lo script seguente con Git, Rust, un compilatore C/C++, make, e l'assembler richiesto da FFmpeg.

```bash
bash tools/build-native-unix.sh all
```

Passa `physx` o `ffmpeg` per costruirne uno solo. Lo script scarica i sorgenti e prepara `src/Vultured/native/<rid>/`. Il player pubblicato trova PhysX in `runtimes/<rid>/native/` e FFmpeg in `ffmpeg/`. Su macOS installa un loader Vulkan con MoltenVK che esponga Vulkan 1.3. Se manca un font di sistema adatto, imposta `VULTURED_FONT_PATH` al percorso di un file TrueType. Dopo un trasferimento da Windows, assegna il permesso di esecuzione con `chmod +x Vultured.Player`. L'icona si applica alla finestra su Windows e Linux. L'export Windows la incorpora anche nell'eseguibile. L'export è stato provato su Windows x64.
