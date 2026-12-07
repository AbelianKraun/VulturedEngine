# Revisione dell'editor (dicembre 2026)

Revisione fatta pilotando l'editor reale con `--input-script` su NightWorkshop, CisternAtDawn, AfterTheStorm e su un progetto nuovo creato con `init`. Gli screenshot prima e dopo sono in `artifacts/editor-review/before` e `artifacts/editor-review/after` (cartella ignorata da Git); i nomi dei file corrispondono tra le due cartelle.

## Cosa non andava e cosa è cambiato

In ordine di gravità.

### Flussi rotti o ambigui

1. **Add component non aggiungeva nulla.** La voce scelta apriva una bozza; il componente compariva nel nodo solo dopo **Apply component**, in fondo a una scheda lunga. Aggiungendo Cloth a un cubo, l'elenco dei componenti restava invariato (`before/08-cloth-draft.png`). Ora la voce si aggiunge subito con i valori predefiniti, in un passo di undo, e apre la sua scheda (`after/08-cloth-added.png`). Se i valori predefiniti non sono validi, la scheda resta una bozza con l'errore in rosso e il pulsante **Add component**.
2. **Il menu Add component era un elenco piatto di 30 voci** in ordine di dichiarazione, senza ricerca né icone distinte, e non diceva perché una voce non si poteva usare (`before/04-add-component.png`). Ora ha un campo di ricerca, sei gruppi (Rendering, Effects, Physics, Animation, Audio and video, UI) e un'icona per tipo. Le voci incompatibili sono disattivate e il tooltip spiega il motivo: componente già presente, superficie già guidata da Cloth, Soft body o River water, mesh o modello glTF mancante, conflitto tra Vehicle, Physics body, Character controller e Humanoid ragdoll (`after/04-add-component.png`, `after/04b-add-component-search.png`). Le regole stanno in `ComponentEditing.Unavailable`, accanto ai validatori.
3. **Gli errori di Apply comparivano solo nella barra di stato**, lontano dalla scheda. Ora appaiono anche nella scheda, sotto i campi.
4. **Il Mesh Renderer non diceva chi guida la mesh** se non aprendo la scheda. La riga dell'elenco ora mostra `Mesh Renderer (mesh driven by Cloth)` (`after/08-cloth-added.png`).
5. **Doppio clic su un materiale senza selezione non faceva nulla**, senza messaggi. Ora la barra di stato chiede di selezionare un nodo e conferma l'assegnazione. Una scheda Mesh Renderer aperta si aggiorna, così **Apply component** non riporta il materiale precedente.
6. **Il tasto Canc non cancellava la selezione** e i menu non indicavano le scorciatoie reali. C'è un comando **Delete** (Canc, riassegnabile in Preferences) con la stessa conferma del menu, un menu **Edit** (Undo, Redo, Rename, Duplicate, Copy, Paste, Delete, Frame selection) e **File → Save**. Le scorciatoie nei menu leggono le preferenze: prima il menu della gerarchia scriveva `F2` e `Ctrl+D` fissi anche dopo una riassegnazione.

### Incoerenze

7. **Rotazione come quaternione.** Transform, selezione multipla e i campi quaternione dei componenti mostravano quattro numeri X Y Z W. Ora `RotationField` mostra e modifica gli angoli in gradi; il formato salvato non cambia (`after/07-cube.png`).
8. **Maschere in tre formati.** Render layers era `0x00000001`, il Ray mask del Mesh Renderer `FF` in esadecimale, la Ray visibility mask della scena `255` in decimale. Ora `MaskCombo` le mostra tutte allo stesso modo: Everything, Nothing o i nomi dei bit attivi (layer del progetto, oppure Ray group 1–8) (`after/13-ray-tracing.png`, `after/03-mesh-renderer.png`).
9. **Chiavi grezze negli asset del Mesh Renderer**: `builtin:Cube`, `material:Materials/graphite.material.json`. Ora `Cube (built-in)` e `graphite`, con il percorso nell'elenco.
10. **Colori come quattro numeri compressi** (Color di Cloth, colori di 3D text, particelle e altri). I campi colore dei componenti ora usano il selettore; `ColorEdit3` e `ColorEdit4` disegnano un campione largo quanto il campo che apre il selettore, con HDR dove serve.
11. **Etichette in Title Case** generate dai nomi dei campi (`Ray Mask`, `Stretch Compliance`), mentre il resto dell'editor usa il sentence case. Ora `Ray mask`, `Stretch compliance`.
12. **Etichette del Transform in carattere monospaziato** e più piccole delle altre; ora usano Inter come tutte le etichette, e i valori restano in JetBrains Mono. La selezione multipla chiamava la sezione "Local transform" con un'altra icona; ora è "Transform" come per il singolo nodo.
13. **Icone generiche.** Sei sezioni della scheda Scene e metà dei componenti usavano la stessa icona. Ora ogni sezione e ogni componente ha un glifo Lucide proprio.
14. **Detach** per i componenti diventa **Remove component**.

### Rifinitura

15. **Gizmo delle luci.** Ogni luce puntiforme e spot disegnava sempre la sfera o il cono del raggio: in NightWorkshop la vista era coperta di linee gialle (`before/01-open.png`). Ora ogni luce mostra l'icona e solo la luce selezionata disegna il raggio (`after/01-open.png`).
16. **Inspector schiacciato.** History occupava un terzo della colonna destra. Nel layout iniziale l'inspector ha tutta l'altezza e la colonna è più larga (30%); Bake e History sono schede accanto. I progetti con un `.editor-layout.ini` salvato lo vedono dopo **View → Reset layout**.
17. **Stati vuoti.** Assets vuoto non mostrava nulla; ora suggerisce cosa fare, e lo stesso vale per una ricerca senza risultati. Source control senza repository mostrava solo **Init repository**; ora spiega a cosa serve. Il testo usa il widget condiviso `EmptyState`, come l'inspector senza selezione.
18. **GUI layout** compariva su ogni nodo; ora solo sui nodi con UI widget (resta in **View**).

Il formato di `--input-script` accetta anche `type <testo>` e `scroll <tacche>`. Servono per cercare nel menu dei componenti e scorrere l'inspector da script.

## Seconda tornata: modifica dal vivo (dicembre 2026)

Screenshot in `artifacts/editor-live/before` e `artifacts/editor-live/after`, presi pilotando l'editor su un progetto nuovo e su NightWorkshop.

1. **Fatto: niente più bozza e Apply.** Ogni campo di una scheda scrive nel nodo appena cambia (`after/02-live-edit.png`). Un trascinamento o un valore digitato è un solo passo di undo, chiuso al rilascio del campo (`after/03-history.png`). La scheda non copia le impostazioni: `ComponentCard` rilegge il nodo a ogni frame, quindi undo, redo, `component_set` da CLI o MCP e gli script si vedono senza riaprirla (`after/04-undo.png`, `after/06-external-change.png`). Un valore non valido non si scrive: il campo resta bordato di rosso con il motivo sotto (`after/05-invalid.png`). Il codice delle bozze è sparito, compresi gli aggiornamenti della bozza dal gizmo del collider, dal doppio clic su un materiale e dal GUI layout. Se i valori predefiniti di un componente non sono validi, la voce di Add component è disattivata con l'errore nel tooltip invece di aprire una bozza; Ripple emitter e Spline follower puntano al primo fiume o alla prima spline della scena.
2. **Fatto: Nav agent è un componente**, nel gruppo Navigation di Add component, con destinazione iniziale nella posizione del nodo (`after/07-add-component-navigation.png`). `NavAgentSettings` ha ora un costruttore senza parametri ed è già un campo di `NodeComponents`, quindi entra nel modello senza eccezioni. Il pulsante sotto Baking non c'è più.
3. **Fatto: C# behaviours ha un solo picker.** **Add behaviour** apre un menu con ricerca dei tipi compilati, come Add component; i tipi già sul nodo sono disattivati. Via il campo di testo libero e la combo duplicata.
4. **Fatto: etichette troncate.** La colonna delle etichette è circa il 42% del pannello invece di 104–126 pt fissi, e tutti i campi di una scheda usano la stessa larghezza, quindi i controlli sono allineati. Il tooltip mostra il testo intero; "Build acceleration structures" è diventato "Acceleration structures".
5. **Fatto: unità coerenti.** Le grandezze dei componenti scrivono l'unità nella forma `Label (unit)`: `Width (m)`, `Lifetime min (s)`, `Speed (m/s)`, `Mass (kg)`. Gli angoli sono tutti in gradi con `(°)`: Cone angle, Corner angle, Field of view della camera, Swing del joint, Roll dei punti spline e Sun radius restano salvati in radianti ma si modificano in gradi; `(deg)` e `(degrees)` sono diventati `(°)`.
6. **Fatto: "Light game UI theme"** è ora **Light theme** nella nuova sezione **Game UI** della scheda Scene (dentro Image and post-processing), insieme a **Backdrop blur (px)** (`after/09b-scene-tab-game-ui.png`).
7. **Fatto: menu Edit con Select all (Ctrl+A) e Parent to active (Ctrl+P)**, riassegnabili in Preferences. Parent to active sposta i nodi selezionati sotto quello selezionato per ultimo (`after/10-edit-menu.png`).
8. **Fatto: barra di stato in Play.** Ora dice "Playing · Scene edits are locked until Stop".
9. **Fatto: colori.** I colori della scheda Scene (sole, cielo, orizzonte, terreno) e delle luci erano tre numeri: ora usano il campione condiviso con HDR. Anche `tint` e `background` dei componenti usano il campione. Lo screenshot `after/08-cloth-added.png` della prima tornata mostrava ancora Title Case e quattro numeri per Color perché era stato preso con un binario precedente a quelle correzioni; `editor-live/before/01-cloth-card.png` mostra lo stato reale di partenza.
10. **Fatto: sentence case anche nei valori.** Le enumerazioni si leggono `First column`, non `FirstColumn`; il componente si chiama **Mesh renderer**.

## Cosa resta, in ordine di priorità

1. **Ordine dei componenti fisso.** L'elenco segue i gruppi del menu e non si può riordinare: i componenti sono campi di `NodeComponents`, non una lista.
2. **Luci e terreno con bozza.** Le luci e il terreno della scheda Scene usano ancora una bozza da confermare. Le luci diventeranno componenti con la voce "Entità come in Unity" del TODO; il terreno va portato alla modifica dal vivo con lo stesso schema di `ComponentCard`. Le impostazioni di progetto (finestra, layer, tag) restano un modulo da salvare, perché scrivono file condivisi da tutte le scene.
3. **Menu Edit senza Group**, e il menu Assets non ha "New → Material" disattivato con motivo quando manca la selezione per "Prefab from selection".
4. **"Scene View"** resta in Title Case: è l'ID della finestra nel layout salvato, e rinominarlo staccherebbe la vista dal dock nei progetti esistenti.
5. **Nomi propri nelle enumerazioni**: la conversione in sentence case scrive `Catmull rom` per `CatmullRom`.
