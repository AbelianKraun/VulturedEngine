# Sistema visivo di Vultured Editor

Vultured Editor e il launcher usano Dear ImGui con le palette e i componenti di SqlCraft. Il progetto salva il tema in `.editor-preferences.json` e la posizione delle finestre in `.editor-layout.ini`. Il launcher usa Charcoal.

## Colori

`EditorPalette` contiene i tredici ruoli. Usa un ruolo quando aggiungi un pannello o un controllo.

| Ruolo | Uso |
| --- | --- |
| `Chrome` | Barre dell'app e sfondo del dock |
| `Canvas` | Superficie della vista 3D e righe alternate |
| `Dock` | Pulsanti secondari e intestazioni |
| `Card` | Pannelli, dialoghi, menu e scheda attiva |
| `Field` | Campi e pulsanti disattivati |
| `Border` | Cornici e divisori |
| `InputBorder` | Bordo dei pulsanti secondari e superficie del campo attivo |
| `TabStrip` | Schede inattive |
| `Hover` | Superficie al passaggio del puntatore |
| `Selected` | Righe selezionate e testo selezionato |
| `Accent` | Indicatore della scheda, focus e link |
| `AccentStrong` | Riempimento delle azioni primarie |
| `Text` | Testo principale |

Charcoal è il tema predefinito. In **Preferences** sono disponibili anche Dark, Ocean, Forest, Amethyst e Midnight. Il testo principale ha un contrasto di almeno 7:1 sulle superfici e il testo secondario di almeno 4,5:1 sulle carte. I valori esadecimali sono gli stessi della [tabella dei temi di SqlCraft](../artifacts/sqlcraft-reference/DESIGN_SYSTEM.md#temi).

I colori fissi sono Muted (`#99a2b2`), Green (`#62cd9b`), Red (`#f06060`), PositiveFill (`#207851`) e DangerFill (`#b02c35`). La console usa anche l'ambra (`#e5bf74`) per gli avvisi.

## Misure e caratteri

| Elemento | Misura logica |
| --- | --- |
| Distanza tra controlli | 6 × 5 pt |
| Margine interno del pannello | 12 pt |
| Raggio di finestre, menu, controlli | 10, 8, 4 pt |
| Dense, Compact, Form | 22, 24, 32 pt |
| Azione della barra | 28 pt |
| Pulsante icona | 26 × 26 pt |
| Azione di dialogo | 32 pt di altezza, almeno 104 pt di larghezza |
| Schede del dock e divisori | 28 pt, 4 pt |

Inter Regular è il testo di base a 13 pt. Inter SemiBold distingue titoli, pulsanti e schede. Il titolo del launcher usa 24 pt. JetBrains Mono è usato per la console e i valori numerici principali. La scala di ImGui adatta misure e caratteri alla densità del monitor.

`EditorIcon` contiene i glifi ricavati da `Fonts/codepoints.json`. `EditorFonts` carica soltanto i glifi della tabella e li unisce ai due pesi di Inter. Usa il nome del glifo in `EditorWidgets` e aggiungi un tooltip ai pulsanti privi di testo.

## Componenti e stati

- Usa `Toolbar` per azioni con icona ed etichetta. Scegli Primary per l'azione principale, Secondary per gli strumenti, Positive per confermare un risultato e Danger per un'azione distruttiva.
- Usa `Dialog` per le azioni nei dialoghi. Usa `Search` per i filtri di alberi ed elenchi.
- Usa `TreeRow` nella gerarchia, `Section` per i gruppi di proprietà e `SectionCard` per i gruppi richiudibili. Le schede dei componenti offrono **Remove component** nel menu delle azioni. La casella **Enabled** appare per prima se il componente espone quel campo.
- Le proprietà si modificano dal vivo, senza bozza né **Apply**: ogni campo scrive nel modello appena cambia, e un trascinamento o un valore digitato è un solo passo di undo. Per i componenti lo fa `ComponentCard`, che non copia le impostazioni e rilegge il nodo a ogni frame. Un valore rifiutato dal validatore non si scrive: `OutlineInvalid` borda il campo di rosso e `ErrorText` sotto dice il motivo.
- Usa i controlli in `EditorWidgets.Fields.cs` per le proprietà. Allineano l'etichetta a sinistra e il controllo a destra. I campi numerici usano JetBrains Mono. Passa un ID che inizia con `##` quando hai già disegnato l'etichetta.
- I colori usano `ColorEdit3` e `ColorEdit4`: un campione largo quanto il campo che apre il selettore, senza quattro numeri compressi. Le rotazioni usano `RotationField` in gradi. Le maschere di bit usano `MaskCombo`, che nell'anteprima scrive Everything, Nothing o i nomi dei bit attivi.
- Etichette e valori delle enumerazioni sono in sentence case (`Ray mask`, non `Ray Mask`; `First column`, non `FirstColumn`); `ComponentEditing.FieldLabel` li ricava dai nomi. Una grandezza con unità la scrive tra parentesi alla fine: `Width (m)`, `Duration (s)`, `Speed (m/s)`. Gli angoli sono sempre in gradi con `(°)`, anche quando il valore salvato è in radianti. La colonna delle etichette occupa circa il 42% del pannello; un'etichetta troncata mostra il testo intero nel tooltip.
- Un elenco vuoto mostra `EmptyState`: testo Muted che dice cosa fare. Un errore di validazione accanto al controllo usa `ErrorText`. Nei menu lunghi, `MenuHeading` separa i gruppi e `Search` filtra le voci; una voce non disponibile resta disattivata con il motivo nel tooltip.
- Usa `Tab` per le schede interne. Le schede del dock usano `Card` quando selezionate e `TabStrip` a riposo. `EditorDock` sposta in basso il tratto di accento da 2 pt intervenendo sulla geometria di disegno di ImGui. ImGui gestisce i bersagli di chiusura, il trascinamento e l'aggancio.
- Usa `BeginPanel` per le finestre richiudibili. **View** le riapre e **Reset layout** ricrea il dock iniziale.
- Apri menu, popup e tooltip con `EditorWidgets`. Il widget disegna l'ombra nella lista della finestra, così segue l'ordine di sovrapposizione quando più pannelli sono aperti. Menu e tooltip usano raggio 8 pt, spostamento verticale 4 pt e sfocatura di 14 pt. Dialoghi e pannelli flottanti usano raggio 10 pt, spostamento 8 pt e sfocatura di 28 pt.

La gerarchia rappresenta i tipi di oggetto con glifi distinti. Luci e camere sono nodi con un componente, come in Unity: la gerarchia li mostra con il glifo del tipo di luce o della camera, e il loro componente si modifica dal vivo nella scheda **Object**. La scheda **Scene** contiene solo le impostazioni dell'ambiente. **Assets** mostra il glifo del formato accanto all'eventuale anteprima.

Nel launcher, ogni riga mostra il nome, il percorso e la data dell'ultima apertura registrata. Usa Tab per entrare nella lista, le frecce per spostare la selezione e Invio per aprire il progetto. Con il puntatore puoi usare il doppio clic o **Open selected**.

Il passaggio usa Hover o schiarisce dell'8% i pulsanti pieni. La navigazione da tastiera usa l'indicatore di focus nel colore Accent. I pulsanti condivisi disattivati usano Field e Muted al 60%.
