# Vultured

Motore 3D scritto in C# su .NET 11, con rendering Vulkan 1.3 tramite [Silk.NET](https://github.com/dotnet/Silk.NET).

Per creare scene, aggiungere script C# ed esportare un player da Dear ImGui, CLI o MCP, consulta la [guida a Vultured Editor](docs/EDITOR.md).

In **Build settings** puoi impostare nome del prodotto, azienda, versione, identificatore del bundle, copyright, descrizione, icona e splash di avvio. CLI e MCP espongono le stesse impostazioni con `build_export`. Consulta la [guida all'esportazione del player](docs/EDITOR.md#esporta-e-avvia-il-player).

Scegli **Web** in **Build settings** per esportare un sito statico con .NET WebAssembly, WebGPU e file precompressi Brotli e gzip. Il player compila il runtime CPU di scena e scripting in `Vultured.Browser`. Il campione in `samples/Web` mostra ombre, un robot animato, picking, scene additive, audio 3D e video. Consulta la [guida all'export web](docs/WEB.md).

Avvia Vultured Editor senza argomenti per aprire il launcher e scegliere un progetto recente, aprire una cartella o creare un progetto da un modello. Il file `.vulturedproj` contiene le impostazioni del progetto. Gli script `Behaviour` sono file `.cs` in una cartella qualsiasi di `Assets/`, come in Unity; un progetto nuovo li tiene in `Assets/Scripts/`. **File → Open in IDE** apre la soluzione C# generata per Visual Studio o VS Code. Consulta la [procedura di compilazione e debug](docs/EDITOR.md#compila-e-avvia-il-debug-degli-script).

L’editor salva il layout e le preferenze nella cartella del progetto. Durante **Play** mostra le due camere affiancate. **Ctrl+Shift+P** mette in pausa o riprende la simulazione e **Ctrl+Alt+P** avanza di un frame mentre è in pausa. Per una verifica automatica, usa `Vultured.Editor.exe edit <progetto> Main --play-on-start --frames 300 --validation --screenshot editor.png`.

Nella viewport dell’editor puoi trasformare selezioni multiple, allineare le modifiche alla griglia o a passi angolari e salvare quattro inquadrature per scena. CLI e MCP espongono la trasformazione di gruppo con `nodes_transform` e la lettura delle inquadrature con `scene_view_bookmarks`. Consulta i [comandi della viewport e della camera di scena](docs/EDITOR.md#usa-il-gizmo-e-la-camera-di-scena).

Il pannello **Source control** usa Git da `PATH` per ispezionare, confrontare e registrare le modifiche al progetto. Il comando `Vultured.Editor merge-scene <base> <ours> <theirs> <out>` unisce le scene JSON per ID del nodo e proprietà. Per il flusso di lavoro e la configurazione del driver, consulta la [guida al controllo versione](docs/EDITOR.md#usa-git-nelleditor).

Nel pannello agganciabile **History**, fai clic su una modifica per ripristinare lo stato subito dopo quel passaggio. La riga evidenziata indica lo stato corrente. Puoi usare anche **Undo** e **Redo** nella barra. Ogni scena aperta ha la propria cronologia. Un trascinamento continuo occupa un passaggio. Se modifichi una scena dopo un annullamento, l’editor scarta i passaggi successivi.

La cronologia conserva fino a 200 passaggi e 32 MiB stimati di differenze per scena. Puoi cambiare entrambi i limiti in **Preferences → History**. Quando raggiunge un limite, l’editor rimuove i passaggi più vecchi. Una singola modifica oltre il budget diventa il nuovo punto di partenza. L’asterisco nella barra indica una differenza rispetto all’ultimo salvataggio, anche se il relativo passaggio è uscito dalla cronologia. Per registrare un’operazione nell’editor, usa `Mutate` con un nome, oppure `MutateNode` e `MutateSettings` per catturare un nodo o le sole impostazioni della scena.

## Requisiti

- .NET SDK 11
- Una GPU con driver Vulkan 1.3
- [Vulkan SDK](https://vulkan.lunarg.com/sdk/home), facoltativo: serve solo per i validation layer nelle build Debug. Senza SDK il motore lo segnala e prosegue.
- Per riprodurre video su Windows, usa le librerie condivise LGPL di FFmpeg 8.1. `pwsh tools/fetch-ffmpeg.ps1` le installa per la build, che le copia in `ffmpeg/` accanto all'eseguibile. Su Linux e macOS rendi disponibili le librerie FFmpeg 8.1 al loader di sistema.

## Uso

```powershell
dotnet run --project samples/Sandbox
```

Nel Sandbox: `WASD` per muoversi, `Spazio` e `Ctrl` per salire e scendere, `Shift` per andare più veloce, tasto destro del mouse premuto per guardarsi intorno, `Esc` per uscire.

### Scene del Sandbox

Il Sandbox mostra una scena di prova alla volta, una per funzionalità. Si sceglie con `--scene <nome>` (senza, parte `showcase`) oppure a runtime dalla lista "Scene" in cima alla finestra Vultured.

| Scena | Cosa mostra |
| --- | --- |
| `showcase` | Panoramica: tre sfere PBR, un cubo che ruota con la sua luna, sole, cielo e nuvole |
| `displacement` | Ciottoli e mattoni procedurali con parallax, tassellazione e sola normal map. `1` confronta, `2`–`4` cambiano modalità e `-` / `+` regolano il rilievo |
| `materials` | Griglia metallo/rugosità, normal map, vetro, cilindro, cono e capsula, sfera deformata (matrice delle normali), piramide glTF dall'`AssetManager` |
| `baking` | Stanza con luce cotta, visibilità per celle e agenti che girano attorno agli ostacoli. `N` mostra la navmesh, `L` cambia la luce cotta, `O` cambia l’occlusione |
| `shared-materials` | Tre oggetti condividono un materiale. `M` cambia colore e rugosità tramite un `Behaviour` |
| `decals` | Graffiti, sporco, segnaletica e crepe su una banchina. Clic sinistro o `F` proiettano un impatto. `C` cancella gli impatti |
| `asset-formats` | La stessa piramide da glTF e OBJ, con campioni PNG, JPEG, TGA e BMP. `M` scambia le mesh tramite un `Behaviour` |
| `compressed-textures` | La stessa texture in RGBA8, BC1 e BC7. `H` mostra la mappa d'errore |
| `advanced-materials` | Vernice, velluto, metallo spazzolato, trasmissione, iridescenza e pelle. `M` apre i controlli, `K` cambia SSS |
| `custom-shaders` | Dissolvenza, ologramma, acqua toon e filtro CRT. `C` attiva il filtro, `H` cambia lo stadio e `P` ferma la dissolvenza |
| `lights` | Al tramonto: 100 luci puntiformi colorate (clustered shading) e tre spot |
| `area-lights` | Di notte, illuminata solo da luci ad area LTC: soft box, TV che illumina coi suoi colori, pannello magenta e striscia rotante, riflessi sul pavimento lucido. `1`–`4` accendono e spengono le luci, `R` cambia la rugosità del pavimento, `P` ferma la striscia, `K` attiva i light cookie (spot con finestra, cube map a strisce) |
| `shadows` | Ombre a cascate su un pavimento grigio: recinzione alpha-tested, pannello sottile, anello di pilastri. Tutto fermo |
| `point-shadows` | Ombre puntiformi tra pilastri e sul terreno, con una lampada mobile e una lanterna oscillante. `K` cambia le ombre, `L` passa tra 2, 4 e 6 luci. |
| `projectors` | Cinema con video e ombre nella nebbia, accanto a un gobo rotante. `I` alterna immagine e video, `P` riproduce o mette in pausa, `J` e `K` spostano il video, `S` cambia le ombre, `B` il fascio e `F` l'ottica. |
| `raytracing` | Stanza con pareti rosse e verdi, finestra, pavimento lucido e oggetti in movimento. `B` cambia le ombre RT, `R` i riflessi RT, `G` il DDGI e `P` mostra le probe |
| `effects` | Scintille, fumo, falò con fiamma volumetrica e luce; con `--look-at-sun` la camera guarda vicino al sole per god rays e lens flare |
| `terrain` | Terreno con strati dipinti, erba e alberi; `F` lancia sfere, `C` cammina in prima persona |
| `grass-field` | Prato denso con fiori e una sfera che piega l'erba. `L` colora i LOD, `D` cambia densità, `V` il vento, `T` il calpestio, `F` la nebbia e `O` il culling Hi-Z |
| `authored-components` | Camera su monitor, testo 3D, fiume, stoffa e soft body. `C` cambia le collisioni del layer, `R` genera un'increspatura, `V` cambia il vento e `P` mette in pausa l'animazione |
| `physics` | Una pila di corpi PhysX cade sul pavimento; `F` lancia una sfera |
| `ecs` | Sfere in orbita e cubi che ruotano, mossi da due sistemi ECS |
| `audio-ui` | Beep con `B`, ronzio 3D vicino alle scintille, HUD disegnato con `Canvas2D` |
| `video` | Video con audio su un televisore e in un pannello GUI. `P` riproduce o mette in pausa, `J` e `K` spostano la posizione, `L` cambia il loop e `R` cambia velocità |
| `joints` | Giunti PhysX, trigger e inspector al clic. `1`–`3` cambiano la velocità del motore, `L` carica il giunto a rottura, `4`–`6` cambiano lo strumento del collider |
| `colliders` | Modifica box, sfera e capsula durante la simulazione. Clic sinistro per selezionare e trascinare, `4` per spostare, `5` per ridimensionare, `6` per ruotare e `F` per lanciare una sfera |
| `queries` | Raycast con UV sotto il mouse, `Q` per uno sphere cast, `E` per mostrare i corpi sovrapposti |
| `web-queries` | Query CPU del player web su primitive e mesh. Punta un oggetto per vedere raycast e overlap. Frecce e Spazio muovono il controller cinematico |
| `splines` | Strada con collider, guardrail deformati, auto e scia. `F` lascia cadere una sfera, `V` cambia camera, `T` cambia spline |
| `trails` | Scie di una spada, due comete, un'auto su spline e un proiettile. `P` mette in pausa e `U` cambia le UV |
| `animation` | Tutti gli easing, sequenza, gruppo e luce con curva ping-pong. `P` mette in pausa |
| `gui` | Galleria di widget con focus da tastiera e selettore del tema |
| `painting` | Pennello UV con il tasto sinistro, modalità di fusione con `1`–`4` e timbri GPU |
| `skinning` | Due copie del modello animato, opaca e con ritaglio alpha. `P` mette in pausa |
| `ragdoll` | Tre manichini animati con corpi PhysX. `F` lancia una sfera, `R` attiva o disattiva il ragdoll, `G` avvia il recupero, `P` attiva i drive |
| `sky` | Atmosfera fisica sul terreno. `[` e `]` cambiano l'ora solare, `N` accelera il tempo |
| `fog` | Fasci di luce nella nebbia tra i pilastri. `V` attiva o disattiva la nebbia |
| `fog-clearing` | Capanna nella nebbia fitta con un volume che dirada l'interno, aggiunto da uno script. `C` attiva o disattiva il volume, `1`–`3` ne cambiano l'intensità |
| `water` | Oceano Gerstner, fiume estruso e casse galleggianti. `F` lascia cadere una sfera |
| `ocean` | Costa e boe. `1` seleziona Realistic, `2` Stylized, `3` Gerstner e `F` genera un'increspatura |
| `water-shapes` | Un solo componente `Water` per mare infinito, piscina rettangolare e pozzanghere circolari sotto la pioggia. Le pozzanghere hanno riva sfumata, terreno bagnato attorno, riflessi a specchio e anelli di pioggia. Lo script `RainyCourtyard` riempie una pozzanghera e la schizza, la fontana `Ripple` increspa la piscina e la palla la colpisce con il suo corpo fisico. `1` pioggia o sereno, `F` tuffo, `P` svuota e riempie la pozzanghera, `M` riflessi a specchio |
| `text3d` | Testo SDF nel mondo. `T` attiva o disattiva contorno e ombra |
| `cameras` | Monitor, anteprima in Canvas2D e `1`, `2`, `4` viewport |
| `mirrors` | Specchio a parete, pavimento satinato e vetro deformante. `1`–`3` cambiano risoluzione, `M` gli specchi, `C` la camera e `F` la nebbia |
| `screen-space` | Materiali su pavimento lucido. `O` cambia GTAO e `R` cambia SSR |
| `post` | Oggetti in rotazione, mesh animata e pannello sfocato. `C` cambia camera, `M` cambia motion blur, `D` cambia profondità di campo, `F` cambia autofocus |
| `character` | Percorso in terza persona. WASD muove, Spazio salta, Maiusc corre, Ctrl abbassa. Supporta il gamepad |
| `cloth` | Bandiera, stoffa su una sfera e cubi deformabili. `V` cambia il vento |
| `toon` | Due esploratori su un tratto di terreno. `H` attiva le sagome, `E` i bordi screen space, `R` cambia rampa e `V` attiva la nebbia |
| `weather` | `1`–`4` cambiano il meteo, `L` innesca un fulmine e `V` sposta la camera sotto la tettoia. Due bobine mostrano un arco elettrico |
| `electric-arcs` | Scariche tra bobine mobili, lungo un cavo e tra piloni. `K` cambia le scintille, `B` le diramazioni e `M` alterna segmento e spline sulle bobine |
| `scene-loading` | Caricamento da `Behaviour`. `1` carica Blue, `2` carica Amber in asincrono, `3` aggiunge Accent e `4` lo scarica |
| `scripting` | Tutto il contenuto viene da script `Behaviour`: seconda vista, ora del giorno e nuvole, corpi fisici luminosi, pioggia e oceano. `F` nebbia, `R` SSR, `G` GTAO, `D` profondità di campo, `C` pass CRT, `T` accelera l'orologio, Spazio lancia un corpo, `1`–`4` meteo, `O` cambia oceano |
| `entities` | Luci e camere come nodi con componenti, creati e animati da uno script `Behaviour`: la lampada gira e cambia colore, lo spot segue un bersaglio, un pannello ad area illumina di lato. `C` sposta il flag Main sull'altra camera, `L` spegne la lampada nascondendo il nodo |
| `runtime-meshes` | Mesh create e modificate da uno script `Behaviour`: una griglia deformata dalle onde a ogni frame, un nastro che cresce un quadrilatero alla volta e ricomincia, una ciotola statica con collider PhysX ricostruito in cui cadono tre palline. `T` cambia la forma della ciotola e il suo collider, `S` salva la griglia in `Assets/Generated/wave-grid.glb` |
| `vehicles` | Pista con rampa, dossi, curva sopraelevata, erba e ghiaccio. WASD o frecce guidano, Spazio è il freno a mano, `Q`/`E` cambiano marcia, `M` passa al cambio manuale, `B` cambia backend (Raycast o PhysX Vehicle2), `R` riporta l'auto alla partenza. Supporta il gamepad |

I vecchi flag restano: `--terrain` e `--walk-test` aprono `terrain`, `--shadow-shimmer <metri>` apre `shadows`, `--look-at-sun` apre `effects`. `--cycle-scenes <frame>` passa alla scena successiva ogni tanti frame, per provare i cambi di scena senza input: a ogni cambio e all'uscita il log riporta le allocazioni GPU ancora vive, che non devono crescere da un giro al successivo.

Cambiare scena la scarica del tutto: `Scene.Clear()` toglie nodi (luci e camere comprese), emettitori, fiamme, testi 3D e viste, riporta `Scene.Rendering` ai valori predefiniti, `Renderer.Terrain` torna `null`, e la scena libera tutto ciò che ha registrato con `Own` (mesh, texture, materiali, mondo fisico, sorgenti audio). Poi `GraphicsDevice.WaitIdle()` esegue subito le distruzioni rimandate. Una scena crea solo quello che usa: niente `PhysicsWorld`, terreno o suoni se non servono.

Per aggiungere una scena:

1. Creare `samples/Sandbox/Scenes/NomeScene.cs` con una classe che deriva da `DemoScene` e definisce `Name`, `Description` e `OnLoad`. In `OnLoad` si posiziona la camera (`PlaceCamera`) e si riempie `Scene`; `Paint`, `Add` e `AddGround` aiutano con materiali e nodi, `Shared` dà cubo, sfera, pavimento e texture comuni.
2. Registrare con `Own` ogni risorsa creata, compresi i materiali (`Paint` lo fa da sé).
3. Se serve, ridefinire `Update` (ogni frame), `KeyDown` (tasti, quando ImGui non ha la tastiera) e `FreeCamera`.
4. Aggiungere la scena a `SceneRegistry.Factories` e una riga a `$scenes` in `tools/render-test.ps1`, poi generarne il riferimento con `-Update -Scene <nome>`.

## Verifica

```powershell
dotnet test
```

```powershell
pwsh tools/resize-test.ps1
```

```powershell
pwsh tools/input-test.ps1
```

I test unitari coprono camera, grafo di scena e generatori di mesh, e non richiedono una GPU. I due script avviano il Sandbox: il primo ridimensiona, minimizza e ripristina la finestra, il secondo tiene premuto `W`, trascina col tasto destro e controlla che la camera si muova e ruoti. Entrambi falliscono se i validation layer segnalano errori. Il test di input pilota tastiera, mouse e gamepad simulati in-process tramite `--input-script <file o passi>`. Il test di ridimensionamento opera sulla finestra reale. Con un gamepad, Back passa dalla camera alla navigazione ImGui, il D-pad raggiunge il selettore Scene e A lo apre.

### Test di rendering

```powershell
pwsh tools/render-test.ps1            # confronta con i riferimenti
pwsh tools/render-test.ps1 -Update    # rigenera i riferimenti
```

Lo script avvia il Sandbox con `--deterministic --screenshot <png>` per ogni scena del Sandbox più `sun` (la scena `effects` con `--look-at-sun`) e confronta ogni immagine con quella in `tests/render-references/`. La modalità deterministica (`ApplicationOptions.Deterministic`) fissa il passo a 1/60 s e `Time.Total` al numero di frame per il passo, pilota nuvole e riflessi del cielo con quell'orologio (`Renderer.SimulatedSeconds`), nasconde la finestra delle statistiche, conta le attese di `--input-script` in frame invece che in tempo reale (così un caricamento lento non anticipa i passi) e non aggiorna la camera libera; particelle e fiamme hanno già semi fissi. Lo screenshot è una lettura (readback) dell'immagine della swapchain a fine frame (`Renderer.RequestScreenshot`, `PngEncoder`), non una cattura del desktop: 1280x720, senza bordi né altre finestre.

Il confronto è in `tools/RenderCompare` (C#, con test unitari): un pixel è diverso se un canale RGB si discosta di più di `-Threshold` (8 su 255), e la scena passa se la frazione di pixel diversi è al più `-MaxFraction` (0,2%) e il PSNR almeno `-MinPsnr` (35 dB). Lo script stampa pixel diversi, PSNR e differenza massima per scena, scrive le immagini di differenza (rosso sui pixel diversi) in `%TEMP%\vultured-render-test` (`-OutDir`) ed esce con 1 se una scena fallisce, manca il riferimento o ci sono errori di validazione. `-Scene shadows` ne esegue una sola; `-ExtraArgs '--exposure','1.3'` passa argomenti al Sandbox, utile per vedere il test fallire. Come gli altri script GUI tiene il mutex `Global\VulturedGuiTest`.

I riferimenti dipendono da GPU, driver, risoluzione effettiva della finestra e font di sistema (il testo dell'HUD): su un'altra macchina vanno rigenerati con `-Update`. Vanno rigenerati anche dopo ogni modifica voluta al rendering (post-processing, luci, ombre, shader): controllare le immagini prima di fare commit.

## Struttura

| Percorso | Contenuto |
| --- | --- |
| `src/Vultured` | La libreria del motore |
| `src/Vultured.Browser` | Le sorgenti CPU del motore condivise con il player web |
| `samples/Sandbox` | Applicazione di esempio |
| `tests/Vultured.Tests` | Test unitari |
| `tests/render-references` | Immagini di riferimento dei test di rendering |
| `tools` | Script di verifica e di generazione degli asset di prova; `RenderCompare` confronta le immagini |
| `TODO.md` | Lavoro fatto e lavoro mancante |

Le classi principali di `src/Vultured`:

- `Application` possiede finestra, device, renderer e scena, ed esegue il ciclo principale. Un gioco deriva da questa classe e ridefinisce `OnLoad` e `OnUpdate`.
- `Scene` contiene l'albero di `Node`, l'ambiente (`Lighting`: cielo, nuvole, vento) e in `Rendering` le impostazioni d'immagine della scena, che il renderer legge a ogni frame. Luci e camere sono nodi con un componente.
- `Node` ha solo nome, id, trasformazione, visibilità, layer mask e tag; tutto il resto è un componente in `Node.Components` (come in Unity). La parte runtime di un componente (mesh e materiale GPU, cookie delle luci, camera, texture di decal e proiettori) si raggiunge da `App`.
- `Renderer` disegna una lista di `RenderItem` in tre passi: shadow map del sole, scena in HDR con materiali PBR e MSAA, post-processing con bloom, tone mapping, gradazione del colore, vignettatura, grana e FXAA (`Scene.Rendering.PostProcessing`, `--no-fxaa` nel Sandbox). Scarta gli oggetti fuori dalla vista.
- `GraphicsDevice` incapsula istanza, device e code Vulkan.
- `Mesh`, `Texture`, `Material` e `Model` sono le risorse. `MeshData` genera cubi, piani e sfere, `Model` carica file glTF 2.0.

## Convenzioni

- Mondo destrorso con Y verso l'alto. La camera a riposo guarda verso -Z.
- Le facce frontali hanno i vertici in senso antiorario.
- Le matrici sono `System.Numerics.Matrix4x4`, con vettori riga: un punto si trasforma con `modello * vista * proiezione`.
- Colori e luci sono in spazio lineare. Le texture di colore sono sRGB e la conversione la fa la GPU.
- Chi crea una risorsa GPU la possiede e la libera con `Dispose`, dopo che il renderer ha smesso di usarla. Vale anche per `Material`, che restituisce il suo descriptor set. `Application.Own` lo fa alla chiusura.
- Luci e camere sono nodi. Una luce prende posizione e direzione dalla trasformazione del nodo e illumina lungo il suo asse locale −Z; colore, intensità, portata, angoli, ombre e cookie stanno nelle impostazioni del componente. La luce emessa è `Color × Intensity`.
- Ogni feature si può pilotare da script. Un `Behaviour` deve poterla creare, leggere, modificare e rimuovere a runtime tramite `Scene` o `App` (`AppServices`), senza passare da `Application` o `Renderer`. Ogni feature nuova ha uno script di esempio, e un test verifica che lo stato cambiato da script arrivi al motore.

## Scripting

Un `Behaviour` riceve `Node`, `Scene`, `Input` e `App` e ridefinisce `Start`, `Update(Time)` e `Stop`. La scena `scripting` del Sandbox è costruita solo così, con `SceneRuntime` e `App.AddBehaviour<T>(node)`. Da uno script si raggiungono:

- `Scene.Rendering`: `Exposure`, `BloomStrength`, `GodRayStrength`, `LensFlareStrength`, `PostProcessing` (FXAA, profondità di campo, motion blur, vignettatura), `Fog` (nebbia volumetrica e volumi), `ScreenSpace` (GTAO e SSR), `Outlines`, `SubsurfaceRadius` e `SubsurfaceStrength`, `WorldTextFogDensity`, `TimeOfDay` (cielo fisico), `Skybox` e `SkyboxKey`, `CustomPostProcessing`, budget e distanza delle ombre puntiformi e `RayTracing`. Il renderer le legge dalla scena attiva a ogni frame; il salvataggio della scena le include tutte tranne `Skybox` (salvata per chiave) e i pass personalizzati.
- `Scene`: `MainCamera` e `MainCameraNode`, `SunNode`, `Views` (viste, viewport, target), `Lighting` (cielo, nuvole, vento), `CreatePointLight`, `CreateSpotLight`, `CreateAreaLight`, `CreateSun` e `CreateCamera`, `MirrorBudget`, `Trails`, `Emitters`, `Flames`, `WorldTexts`, `Weather`, `Landscape`, `LightUiTheme` e l'albero di `Node`.
- `App`: `CreateMaterial`, `CreateMesh`, `RebuildMeshCollider` e `SaveMeshAsset`, `CreateCustomPostPass`, `CreateSound` e `PlaySound`, `Videos` e `GetVideo`, `GetMeshRenderer`, `GetLight`, `GetCamera`, `GetDecal`, `GetProjector`, `Physics` e `GetBody`/`GetCharacter`/`GetRagdoll`, `Canvas` (Canvas2D), `Gui` e `GetWidget`, `Audio`, `Assets` e `AssetPath`, `Entities` e `Systems` (ECS), `Tweens`, `AddBehaviour`/`GetBehaviour`/`RemoveBehaviour` e `Own` per le risorse da liberare all'uscita. `App.Graphics` e `App.Renderer` restano per creare altre risorse GPU, come le texture.
- Un nodo disegna una mesh tramite il componente Mesh Renderer. `NodeComponents.MeshRenderer` contiene le chiavi `Mesh` e `Material` e `RayMask`, salvate nella scena. `App.GetMeshRenderer(node)` restituisce il `MeshRenderer` con la `Mesh` e il `Material` GPU, oppure null se il nodo non ha il componente. Usa `node.AddMeshRenderer(mesh, material)` o `new Node(nome, mesh, materiale)` per aggiungerlo e `node.Components = node.Components with { MeshRenderer = null }` per toglierlo. Cambia le impostazioni salvate con `renderer.Settings = renderer.Settings with { RayMask = 0 }`. Il caricamento risolve le chiavi; a runtime assegna `Mesh` e `Material`. Assegnare `Node.Components` per intero sostituisce tutti i componenti: per aggiungerne uno a un nodo con mesh usa `with`. La scena `asset-formats` aggiunge e scambia le mesh di due nodi da script.
- Le luci sono componenti Point light, Spot light, Area light e Directional light. Per spostare o puntare una luce muovi o ruota il suo nodo (`node.PointAlong(direzione)`, `node.LookAt(punto)`); per spegnerla nascondi il nodo. `App.GetLight(node)` restituisce la `Light` con `Color`, `Intensity`, `Position`, `Direction` e i cookie a runtime (`Cookie`, `CubeCookie`), oppure null se il nodo non ha una luce. Un nodo ha al massimo una luce. Il sole è il primo nodo visibile con una Directional light (`Scene.SunNode`); le altre luci direzionali sono ignorate e conta solo la rotazione del nodo, non la posizione.
- La camera è un componente Camera. Il nodo con `CameraSettings.Main` (il primo nell'albero) è la vista della scena: `Scene.MainCamera` legge e scrive il suo nodo (posa) e le sue impostazioni (lente), quindi muovere la camera muove il nodo e viceversa. Per cambiare camera principale togli `Main` a una e mettilo all'altra. Una camera non principale disegna in una propria vista. `App.GetCamera(node)` restituisce la camera di qualunque nodo con il componente. La scena `entities` del Sandbox sposta, punta e ricolora le luci e passa da una camera all'altra da script.
- `App.InputBindings` legge i tasti associati alle azioni del progetto. Usa `IsDown("Jump")` per leggere lo stato e `Get`, `Set` e `Remove` per modificare le associazioni durante la sessione di gioco.
- Per riprodurre un WAV PCM non spaziale da uno script, usa `App.PlaySoundEffect("beep.wav", 0.35f)`. Aggiungi il file agli asset extra del build. Il player usa OpenAL su desktop e Web Audio nel browser.

### Mesh create e modificate da script

`App.CreateMesh(data, usage)` crea da un `MeshData`, o da array di `Vertex` e indici, una mesh che lo script può cambiare in ogni momento. La mesh parte da una copia dei dati, può essere vuota e viene liberata con la scena. Assegnala con `node.AddMeshRenderer(mesh, materiale)` o con `App.GetMeshRenderer(node)!.Mesh = mesh`.

- `SetGeometry(vertici, indici)` sostituisce tutto, con qualunque numero di vertici e triangoli. `SetVertices` cambia solo i vertici, anche nel numero se gli indici restano validi. `SetIndices` cambia solo i triangoli. `Edit(data => ...)` riceve una copia di vertici e indici da modificare sul posto, per esempio per aggiungere triangoli, e la applica solo se è valida. Una modifica non valida (indici fuori intervallo o non multipli di 3) lancia `ArgumentException` e lascia la mesh com'era.
- `RecalculateNormals()` e `RecalculateTangents()` ricalcolano normali e tangenti su richiesta. I limiti (`Bounds`, `LocalBox`) seguono ogni modifica, quindi culling, ombre, picking dell'editor e `Scene.Raycast` vedono sempre la forma attuale. `Source` restituisce la geometria CPU corrente in sola lettura.
- `MeshUsage.Static` (predefinito) carica la mesh una volta in memoria GPU al primo disegno. Ogni modifica successiva ricarica una copia nuova e attende la coda. Dopo `Mesh.StaticEditsBeforeDynamic` modifiche, ognuna dopo un caricamento, la mesh passa da sola al percorso dinamico. `MeshUsage.Dynamic` è per le mesh modificate a ogni frame o che crescono. Ogni frame in volo (`Renderer.FramesInFlight`) ha la propria copia host-visible, aggiornata quando quel frame disegna la mesh. Le copie raddoppiano quando la geometria non ci sta più e non si riducono.
- Il ray tracing aggiorna il BLAS (refit) quando cambiano solo le posizioni e lo ricostruisce quando cambiano il numero di vertici o i triangoli. Il BLAS di una mesh statica modificata viene ricostruito al frame successivo.
- I collider PhysX non seguono la mesh da soli. Dopo una modifica che conta per le collisioni chiama `App.RebuildMeshCollider(node)`: ricuoce il collider Convex mesh o Triangle mesh del componente Body del nodo dalla mesh che il nodo disegna. La cottura gira sul thread dello script e cresce con il numero di triangoli, fino ad alcuni millisecondi per decine di migliaia di triangoli: non chiamarla a ogni frame.
- `App.SaveMeshAsset(mesh, "Generated/terreno.glb")` scrive la geometria in `Assets/` come glTF binario e restituisce la chiave `glb:Generated/terreno.glb#0`, da usare in `MeshRendererSettings.Mesh`. L'editor la mostra fra gli asset quando il Play si ferma.
- Le mesh caricate dagli asset sono condivise e in sola lettura (`IsEditable` è falso). Per modificarne una, creane una copia con `App.CreateMesh(mesh.Source!)`. Le mesh modificabili non supportano lo skinning.

```csharp
public sealed class Growing : Behaviour
{
    private Mesh _mesh = null!;

    public override void Start()
    {
        _mesh = App.CreateMesh(new MeshData(), MeshUsage.Dynamic);
        Node.AddMeshRenderer(_mesh, App.CreateMaterial(new Vector4(0.9f, 0.5f, 0.2f, 1)));
    }

    public override void Update(Time time) => _mesh.Edit(data =>
    {
        var first = (uint)data.Vertices.Count;
        var x = first / 3 * 0.3f;
        data.Vertices.AddRange([new(new(x, 0, 0), Vector3.UnitY, default, default),
            new(new(x, 0, -0.3f), Vector3.UnitY, default, default), new(new(x + 0.3f, 0, 0), Vector3.UnitY, default, default)]);
        data.Indices.AddRange([first, first + 2, first + 1]);
    });
}
```

La scena `runtime-meshes` del Sandbox ([RuntimeMeshesScene.cs](samples/Sandbox/Scenes/RuntimeMeshesScene.cs)) usa i tre casi: posizioni a ogni frame, triangoli aggiunti e un cambio di forma raro con collider ricostruito.

### Scripting nel player web

Usa `App.Scenes.Load`, `LoadAsync` e `Unload` per cambiare scene incluse nell'export. Le impostazioni di `Scene.Lighting`, `Scene.Rendering.Exposure` e dei componenti Surface, Model, Animator, Audio e Video si modificano a runtime dagli stessi oggetti serializzati nell'editor.

Nel browser, imposta `Node.Components.Body` per usare `App.Physics.Raycast` o `OverlapSphere` sulle primitive e sui triangoli. Usa `App.GetCharacter(node)` per comandare un controller cinematico. La [guida al player web](docs/WEB.md#api-e-limiti-del-player) descrive i limiti delle query CPU e come provare il campione.

### Asset importati

`App.Assets.LoadImported(percorso)` e `App.Assets.LoadImported(guid)` leggono dati CPU di tipo `NativeAsset`. Passa un percorso relativo ad `Assets/` con l'estensione sorgente oppure il `Guid` del file `.meta`. Per una mesh pronta da assegnare a un nodo, chiama `App.Assets.AcquireImportedModel(percorso)` o usa lo stesso metodo con il GUID. Conserva l'handle mentre il nodo usa la mesh. Puoi registrarlo con `App.Own` per liberarlo alla fine della scena.

```csharp
var handle = App.Own(App.Assets.AcquireImportedModel(new Guid("73c46ea7-c819-4226-8785-705958db18c0")));
App.GetMeshRenderer(Node)!.Mesh = handle.Asset.Root.Children[0].MeshRenderer!.Mesh;
```

Per trovare la mesh in un modello con gerarchia, visita i figli di `handle.Asset.Root`. La scena Sandbox `asset-formats` mostra il caricamento per percorso e per GUID, lo scambio delle mesh e lo scollegamento a fine scena. Per creare un suono, passa `AudioAsset.Pcm` a `App.CreateSound`. Per le texture da assegnare a un materiale usa `App.LoadTexture`. Per i materiali condivisi usa `App.Materials`.

`NativeAssetFile` usa il contenitore binario versionato `.easset`. I modelli conservano vertici, indici, submesh, skinning, scheletri, clip e morph target. I bounds delle submesh si ricavano dai vertici. I morph target e i canali dei pesi sono accessibili nei dati CPU. La riproduzione nel renderer applica le animazioni di trasformazione e lo skinning. Il payload per i materiali condivisi riusa `SurfaceSettings`. Le immagini LDR conservano le mip KTX2 e lo spazio colore. Radiance HDR conserva i campioni RGBA lineari e WAV conserva PCM a 16 bit.

Nell'editor e durante l'export, `AssetImporterRegistry` sceglie un `IAssetImporter` per estensione. L'importer dichiara le impostazioni predefinite, le dipendenze su disco e il risultato CPU. Il player legge i dati elaborati. Includi in `extraAssets` i percorsi degli asset che usi solo da script, anche quando lo script li cerca per GUID. [Guida all'importazione nell'editor](docs/EDITOR.md#importa-e-riusa-gli-asset).

### Materiali condivisi

Usa `App.Materials.Get("Props/Steel.material.json")` per leggere un materiale del progetto in Play e nel player esportato. `App.Materials.Assign(Node, "Props/Steel.material.json")` assegna la stessa risorsa a più nodi. Modifica le proprietà del `Material` per aggiornare tutti i nodi che la usano durante la sessione.

Per un materiale creato da script, usa `App.CreateMaterial` e registralo con `App.Materials.Register`. Il chiamante conserva la proprietà della risorsa. Passa `null` a `Assign` per scollegare un nodo e chiama `Remove` per rimuovere un nome registrato. La scena `shared-materials` mostra il ciclo completo in `SharedMaterialScript`.

Per creare asset, prefab e varianti, o aprire più scene, consulta la [guida dell'editor](docs/EDITOR.md).

### Componenti di presentazione e simulazione

- `CameraSettings.CreateView()` crea una vista con viewport normalizzato, maschera e ordine. `CameraSettings.Follow(camera, node)` copia la posa mondo. Da un `Behaviour`, usa `Scene.Views` per registrare o rimuovere viste. `App.GetView(node)` recupera la vista del componente. `App.CreateViewTexture` e `App.CreateViewMaterial` creano un'uscita e il materiale che la visualizza.
- `App.GetAnimator(node)` recupera il riproduttore del modello glTF. Usa `Select`, `Seek` e `Playing` durante il gioco. `App.SetAnimator(node, animator)` registra un riproduttore. Passa `null` per rimuoverlo. Nelle scene precedenti valgono le impostazioni del modello collegato.
- `WorldTextSettings.Create(node, font)` crea il testo SDF. Registra o rimuovi il testo in `Scene.WorldTexts`. Il componente usa il font di sistema del motore.
- Il componente `Water` (`WaterSettings`) disegna l'acqua del nodo: mare, fiume, piscina o pozzanghera. `App.GetWater(node)` restituisce il `WaterBody` del componente, `App.WaterAt(posizione)` l'acqua sotto un punto e `App.SplashWater(posizione, raggio, forza)` genera un'increspatura sull'acqua sotto il punto. Vedi [Acqua](#acqua).
- `ClothSettings.Create(node)` e `SoftBodySettings.Create(node)` creano gli oggetti deformabili. Usa `App.AddCloth` o `App.AddSoftBody` per disegnarli con il Mesh Renderer del nodo, che viene aggiunto vuoto se manca. In Play la superficie simulata sostituisce la mesh del Mesh Renderer e usa il suo materiale, oppure il colore del componente se il materiale manca. `MeshRenderer.Mesh` e `Material` restano quelli dell'autore e `MeshRenderer.DrivenBy` indica `Cloth`, `SoftBody` o `Water`. L'acqua con forma `Mesh` nasconde la mesh del Mesh Renderer e la usa come superficie. `App.SoftPhysics` espone il vento e la simulazione. `App.RemoveSoftObject` rimuove l'oggetto e la sua mesh simulata. `App.GetSoftObject(node)` recupera l'oggetto creato dal componente. In Play Vultured aggiorna le mesh dei componenti registrati.
- `Node.Tag` è il tag del nodo. `Node.LayerMask` controlla la visibilità nelle viste. `PhysicsBody.Layer` indica il layer di simulazione e query del corpo. Usa `App.Physics.SetLayerCollision(a, b, enabled)` per cambiare le coppie di simulazione durante il gioco. La coppia è simmetrica. `QueryFilter.LayerMask` continua a scegliere i layer inclusi nella query.

### Cuocere navigazione, occlusione e luce diffusa

1. Nell’inspector **Object**, marca le mesh con **Static geometry**. I collider statici contribuiscono alla navigazione, compresi quelli senza una mesh visibile.
2. Per l’occlusione, marca i blocchi opachi chiusi e allineati agli assi con **Opaque box occluder**. Il volume deve riempire l’intero ingombro della mesh.
3. Nel pannello **Bake**, regola la risoluzione e avvia **Bake navmesh**, **Bake occlusion** o **Bake lightmaps**. Puoi annullare il lavoro mentre il motore calcola il risultato sulla CPU.
4. Salva la scena. Il JSON conserva le impostazioni e i nomi dei file `.navmesh`, `.pvs` e `.lightmap` nella cartella `Scenes`. Il player esportato include i file referenziati. Ripeti il bake dopo aver spostato geometria statica o modificato le luci.

`Scene.Baking` contiene le impostazioni e i toggle `ShowNavigation`, `OcclusionEnabled` e `LightmapsEnabled`. Da un `Behaviour`, usa `BakeGeometry.Capture(Scene)` sul thread della scena. Passa la copia CPU a `NavMeshBaker.Bake`, `OcclusionBaker.Bake` o `LightmapBaker.Bake`. I baker accettano un token di annullamento e un oggetto `IProgress<float>`. Assegna i risultati sul thread della scena a `Scene.Navigation.Mesh`, `Scene.Occlusion` e `Scene.Lightmaps`. Assegna `null` per rimuoverli a runtime. `BakeAssets` legge e scrive i tre formati su stream.

- `App.Navigation.FindPath` restituisce i punti del percorso oppure un array vuoto. `SampleNearest` proietta un punto sul poligono più vicino entro una distanza. `Raycast` restituisce `true` quando il segmento incontra un bordo della navmesh. La navmesh conserva livelli sovrapposti, regioni, contorni e portali tra i poligoni. Distanza, raggio, altezza e gradino sono in metri. La pendenza è in gradi.
- Aggiungi **Nav agent** da **Add component** (gruppo Navigation) o chiama `App.Navigation.AddAgent(Node)` da uno script. L’origine del nodo è ai piedi dell’agente. Aggiorna `Destination` in coordinate mondo e `Speed` in metri al secondo. Assegna `null` a `Destination` per interrompere il percorso o usa `RemoveAgent` per rimuovere il componente. Gli agenti seguono la navmesh statica e orientano il nodo verso il movimento. L’evitamento tra agenti e gli ostacoli mobili richiedono logica di gioco.
- Il PVS conserva solo gli scarti dimostrabili per tutta la cella della camera. Le viste prospettiche usano il PVS per il culling degli oggetti opachi. Le ombre restano nella pipeline esistente. `Scene.OcclusionCulled` conta gli oggetti scartati nelle viste del frame.
- Il lightmap contiene luce diretta e fino a due rimbalzi diffusi in un atlante HDR `RGBA16F`. Il baker usa `TEXCOORD_1` quando le UV sono valide e genera chart per triangolo negli altri casi. Il bake usa i colori base e di emissione dei materiali, il sole, il cielo e le luci della scena. Le mesh statiche lit opache campionano l’atlante per la luce diffusa e conservano i riflessi speculari in tempo reale.

La scena `baking` del Sandbox mostra `BakedPatrol`, `BakedOcclusionControls` e `BakedLightmapControls`.

### Cambiare scena da uno script

In un progetto dell'editor usa `App.Scenes`. `Available` elenca le scene in build, `Active` dà il nome della scena principale e `Loaded` dà i nomi delle scene attive. In Play l'editor usa le scene del progetto.

```csharp
public sealed class SceneControls : Behaviour
{
    public Task OpenLevel() => App.Scenes.LoadAsync("Level2");
    public Task AddOverlay() => App.Scenes.Load("Overlay", SceneLoadMode.Additive);
    public Task RemoveOverlay() => App.Scenes.Unload("Overlay");
}
```

Le richieste entrano in coda e il player le applica tra due frame. `LoadAsync` legge e decodifica il documento in background e mostra la schermata di caricamento. Il thread di rendering crea le risorse GPU e avvia i comportamenti. Il `Task` termina dopo l'attivazione e riporta gli eventuali errori. Controlla il completamento da `Update` prima di modificare lo stato di gioco.

Il caricamento additivo conserva gli oggetti già in esecuzione. Ogni scena additiva ha la propria simulazione PhysX e contribuisce con oggetti, luci ed effetti. Camera, ambiente, terreno e post-processing seguono la scena principale. Per scaricare la scena principale, carica la successiva con la modalità `Replace`.

Usa `App.OpenAsset("percorso")` per leggere uno stream di un file di dati generico dal pack. Registra i file che lo script apre per nome in `extraAssets` al momento dell'export. Per i formati importati usa `App.Assets` o `App.LoadTexture`. Le API che richiedono un percorso locale per un file generico possono usare `App.AssetPath`, che estrae il file in una cartella temporanea nel player. La [guida all'export](docs/EDITOR.md#esporta-e-avvia-il-player) mostra un esempio.

## Luci ad area

Il componente Area light è un rettangolo luminoso ombreggiato con le LTC (linearly transformed cosines): dà luce diffusa morbida e riflessi rettangolari che si allargano con la rugosità. `Size` è larghezza (lungo l'asse locale −X) e altezza (lungo +Y) in metri. `Color × Intensity` è la radianza della superficie, nelle stesse unità del colore del sole. Un rettangolo piccolo di area `A` illumina come una luce puntiforme di colore `Color × Intensity × A`, quindi un soft box di 2 m² con intensità 10 a 4 m dà circa 1,2 di irradianza, un quarto del sole predefinito (4,5): di giorno sole e cielo la coprono e resta visibile soprattutto nei riflessi. La luce emette lungo l'asse locale −Z del nodo, o da entrambi i lati con `TwoSided`, e non proietta ombre. Il renderer disegna ogni rettangolo come un quad emissivo con l'eventuale `Image`.

## Ombre delle luci puntiformi

Imposta `PointLightSettings.CastShadows` per far partecipare la luce alla selezione delle ombre. `ShadowResolution` imposta la dimensione di ogni faccia. Usa `Low` per 128 texel, `Medium` per 256 e `High` per 512. `ShadowBias` moltiplica l'offset lungo la normale geometrica e il bias in funzione della pendenza. Aumentalo se vedi auto-ombreggiatura. Il valore predefinito è 1.

```csharp
Scene.CreatePointLight("Lamp", new Vector3(2, 3, 0), new PointLightSettings
{
    Color = new Vector3(22, 12, 6), Range = 9,
    CastShadows = true,
    ShadowResolution = PointShadowResolution.High,
    ShadowBias = 1f,
});
```

Nell'editor trovi questi campi nel componente **Point light** del nodo. Il file scena li conserva.

`Scene.Rendering.PointShadowBudget` limita la selezione a quattro luci per frame. Impostalo a zero per disattivare le ombre puntiformi. Il renderer ordina le luci per luminanza RGB divisa per il quadrato della distanza dalla camera, con un denominatore minimo di 1. Considera le luci il cui raggio raggiunge la zona d'ombra. `Scene.Rendering.PointShadowDistance` vale 60 unità di mondo. Le ombre sfumano nell'ultimo 20% di quella distanza.

Ogni slot usa sei strati consecutivi in un array di profondità D32 allocato al primo utilizzo. Questo riutilizza le view per strato, il confronto di profondità e le pipeline delle cascate del sole. Le facce più piccole usano una parte dello strato. L'array riserva 24 MiB di texel, con quattro slot da 512² per faccia. Le facce prospettiche usano proiezioni a 90° e il filtro PCF 3×3 riproietta i campioni oltre le giunzioni. Le luci spot usano cookie e attenuazione senza mappe d'ombra.

La cache mantiene le facce finché proiezione e caster vicini restano uguali. Ricalcola la profondità quando cambiano posizione, raggio o risoluzione della luce, oppure quando un caster entra, esce, si sposta, si deforma o cambia maschera alpha. Gli shader personalizzati e le maschere da render texture si aggiornano a ogni frame in cui possono influire sulla mappa. Le viste condividono la selezione della camera di scena. Una vista con caster diversi può aggiornare le facce per rispettare la propria maschera di layer.

Il terreno riceve le ombre delle mesh e proietta la propria geometria a dettaglio fisso nella cache. Mesh opache, alpha-tested, dinamiche e skinnate possono proiettare ombre. Erba, vegetazione del terreno, superfici trasparenti e acqua ricevono le ombre nei rispettivi pass di illuminazione. Sull'acqua la visibilità modula i riflessi speculari puntiformi.

In **Point shadows** nella finestra Vultured trovi budget, distanza, numero di luci selezionate e facce ridisegnate. **Timings (ms)** mostra il tempo GPU del pass.

## Ray tracing e illuminazione indiretta

Imposta gli effetti su `Scene.Rendering.RayTracing`. Gli interruttori partono spenti. La scena `raytracing` li attiva tutti e mantiene ferma la camera nelle esecuzioni con `--frames`.

```csharp
var ray = Scene.Rendering.RayTracing;
ray.Shadows = true;
ray.Reflections = true;
ray.DiffuseGlobalIllumination = true;
ray.Probes = new ProbeGrid(new Vector3(-2.7f, 0.42f, -4.1f), 0.9f, 7, 4, 7);
```

- `GraphicsDevice.SupportsRayQuery` e `Renderer.SupportsRayQuery` indicano la disponibilità di `VK_KHR_ray_query`, `VK_KHR_acceleration_structure` e delle relative feature. `Renderer.SupportsRayMaterials` indica anche la disponibilità dell'indicizzazione non uniforme delle texture per DDGI e riflessi.
- Il renderer compatta i BLAS delle mesh statiche. Le mesh dinamiche (`MeshUsage.Dynamic`, incluse le stoffe) e le coppie mesh/posa usano un BLAS aggiornabile per slot, aggiornato quando cambiano le posizioni e ricostruito quando cambiano vertici o triangoli. Una mesh statica modificata da script riceve un BLAS nuovo. La TLAS viene ricostruita a ogni frame attivo. `Scene.Rendering.RayTracing.BuildGeometry` la costruisce anche senza effetti, per misurare il lavoro di geometria.
- `MeshRendererSettings.RayMask` e `RenderItem.RayMask` controllano la visibilità dell'istanza. Una query vede l'istanza quando la maschera ha almeno un bit in comune con `RayTracing.Mask`. Usa zero per escludere una mesh. La TLAS include le mesh triangolari opache con i vertici di base, anche dopo skinning o aggiornamenti dinamici. La tessellazione hardware e la height map vengono valutate solo dai pass raster. I raggi per ombre, riflessi e DDGI vedono la geometria di base. Gli specchi piani conservano la propria cattura raster e la usano sulla loro superficie; il resto della vista può usare i riflessi RT. Terreno procedurale, vegetazione istanziata internamente e materiali con trasparenza o ritaglio alpha restano nel percorso raster.
- `SunRadius` è il raggio angolare del sole in radianti. `LocalLightRadius` è il raggio in unità di mondo per luci puntiformi e spot. Le luci rettangolari usano le proprie dimensioni. Il passaggio campiona una volta per pixel il sole e fino a tre luci locali. Dà precedenza alle luci puntiformi selezionate dal budget delle mappe cubiche e usa gli slot rimasti per spot e rettangoli. Le luci puntiformi oltre i tre slot mantengono le mappe cubiche. Poi filtra per profondità e normale e riproietta lo storico. Le cascate del sole servono anche alla nebbia e alle superfici fuori dal prepass.
- `ReflectionRoughness` limita la rugosità dei pixel tracciati. `ReflectionDistance` è la distanza massima in unità di mondo. Il passaggio compute usa profondità e normali del prepass. Colora il punto colpito con albedo, metallicità, emissione e luce diretta. Usa fino a 64 texture bindless, incluso il bianco di riserva, e valuta fino a otto luci locali al colpo. Quando il raggio manca, usa SSR e poi il cielo.
- `ProbeGrid` prende l'origine della prima probe, la spaziatura in unità di mondo e da 2 a 16 probe per asse. Il DDGI aggiorna 64 raggi per probe per frame. Conserva irradianza diffusa e momenti della distanza in due atlanti ottaedrici. Le probe si spostano vicino agli ostacoli e si disattivano dentro le superfici. `ProbeHysteresis` regola il peso dello storico. `DebugProbes` disegna i centri attivi in giallo, quelli riposizionati in azzurro e quelli inattivi in rosso.

Su una GPU senza supporto, il renderer usa le ombre a cascata, SSR e l'irradianza ambientale. Le viste con un filtro di layer usano lo stesso percorso raster. Prova il fallback con `--scene raytracing --no-ray-query`. Per misurare il solo aggiornamento della geometria usa `--rt-geometry`, per esempio con `--scene skinning` o `--scene cloth`.

La finestra **Vultured** espone gli interruttori in **Ray tracing**. L'inspector della scena in Vultured Editor salva gli effetti e la griglia in `Scene.Rendering.RayTracing`. I tempi GPU sono in **Timings (ms)** e nelle [misure di prestazioni](docs/PERFORMANCE.md).

## Materiali avanzati

Imposta `Material.Layers` per aggiungere uno o più effetti al materiale PBR. I materiali con i valori predefiniti usano la pipeline PBR di base. Per fornire le mappe opzionali, passa `MaterialLayerMaps` al parametro `layerMaps` di `Renderer.CreateMaterial`.

```csharp
var lacquer = Own(Renderer.CreateMaterial(albedo, layerMaps: new MaterialLayerMaps(ClearCoatNormal: coatNormal)));
lacquer.Roughness = 0.45f;
lacquer.Layers = new MaterialLayers { ClearCoat = 1, ClearCoatRoughness = 0.12f };
```

| Proprietà di `MaterialLayers` | Effetto |
| --- | --- |
| `ClearCoat`, `ClearCoatRoughness`, `ClearCoatNormalStrength` | Strato dielettrico sopra il materiale. Una mappa normale dedicata modula il riflesso della vernice. |
| `SheenColor`, `SheenRoughness` | Riflesso Charlie per tessuti, con compensazione dell'energia del materiale di base. |
| `Anisotropy`, `AnisotropyRotation` | Allunga il riflesso secondo le tangenti della mesh. La rotazione è in radianti e il segno scambia gli assi. |
| `Transmission`, `ThinTransmission`, `Thickness` | Con `ThinTransmission = true` simula il controluce diffuso di foglie e fogli. Il percorso predefinito usa la rifrazione in screen space, anche a spessore zero. |
| `IndexOfRefraction`, `AttenuationColor`, `AttenuationDistance` | Indice di rifrazione e assorbimento di Beer-Lambert per la trasmissione. Il colore indica la frazione di luce che resta alla distanza indicata. |
| `Iridescence`, `IridescenceIndexOfRefraction`, `IridescenceThicknessMinimum`, `IridescenceThicknessMaximum` | Interferenza del film sottile. Lo spessore è in nanometri. Senza mappa si usa il valore massimo. |
| `Subsurface` | Applica il profilo di diffusione della pelle ai materiali opachi e alpha-tested. |
| `DoubleSided` | Disegna entrambe le facce nel passaggio di illuminazione. È utile con la trasmissione sottile. |

I colori e le mappe dei fattori sono lineari. Carica in sRGB solo la mappa `SheenColor`. `Thickness` e `AttenuationDistance` in C# usano unità di mondo. Il vetro legge una copia del colore opaco della vista, condivisa con l'acqua quando presente. Fuori dallo schermo, la rifrazione usa la luce dell'ambiente. I materiali rifrangenti sovrapposti leggono lo stesso sfondo opaco.

Il clear coat usa la propria normale e rugosità per l'IBL. Lo sheen usa un termine Charlie nella LUT split-sum e approssima la radianza incidente con una lettura a bassa frequenza della mappa ambiente. L'IBL anisotropa piega la direzione di riflessione in base alla tangente.

Imposta `Scene.Rendering.SubsurfaceRadius` in unità di mondo e `Scene.Rendering.SubsurfaceStrength` tra 0 e 1. I controlli sono in **Subsurface scattering** nella finestra delle statistiche. Il renderer filtra il contributo diffuso in orizzontale e in verticale e usa la profondità per limitare la diffusione tra superfici. Speculare ed emissione rimangono nitidi.

`Model.Load` importa i fattori e le mappe di `KHR_materials_clearcoat`, `KHR_materials_sheen`, `KHR_materials_anisotropy`, `KHR_materials_transmission`, `KHR_materials_volume` e `KHR_materials_iridescence`. Usa le UV `TEXCOORD_0` del motore. L'import applica allo spessore del volume la scala lungo la normale. Nell'editor, i fattori si modificano in **PBR material** sotto **Advanced material layers**.

## Rilievo per materiali mesh

Da un `Behaviour`, crea un materiale con `App.CreateMaterial(Vector4.One, albedo, heightMap: height)`. Carica la height map in formato lineare (`srgb: false`). Il canale rosso contiene l'altezza normalizzata e usa le stesse UV delle altre mappe del materiale. `HeightScale` è il dislivello in metri nel mondo tra nero e bianco. `MidLevel` è il valore che coincide con la superficie della mesh.

```csharp
var material = App.CreateMaterial(Vector4.One, albedo, normalMap: normal, heightMap: height);
App.GetMeshRenderer(Node)!.Material = material;
material.Displacement = new DisplacementSettings
{
    Mode = DisplacementMode.Tessellation,
    HeightScale = 0.12f,
    MidLevel = 0.5f,
    ParallaxDepthWrite = true,
    MaxTessellationFactor = 32,
};
```

- `None` disattiva il rilievo. Puoi cambiare `Displacement` del materiale a runtime. Per cambiare o rimuovere la mappa, assegna a `MeshRenderer.Material` un materiale con la nuova mappa oppure senza mappa.
- `Parallax` usa da 8 a 32 passi e raffina l'intersezione tra i due campioni che attraversano la superficie. Il sole tiene conto delle occlusioni sulla mappa. Tra 12 e 25 m passa a un solo campione e tra 25 e 40 m sfuma fino a spegnersi. `ParallaxDepthWrite` sposta anche la profondità nei passaggi opachi, inclusi prepass, contatti e SSR. La silhouette e la geometria delle ombre proiettate seguono la mesh di base.
- `Tessellation` suddivide la mesh e sposta i vertici lungo le normali interpolate. I passaggi condividono la geometria tra colore, prepass, cascata del sole e profondità per la pioggia. `MaxTessellationFactor` va da 1 a 64. I bordi adiacenti coincidono quando condividono posizioni, normali e UV compatibili con la mappa. Sulle GPU senza `tessellationShader` usa `Parallax`. `App.SupportsTessellation` espone la disponibilità hardware.
- Nell'editor usa **Surface material** per scegliere mappa, modalità, scala, livello neutro, profondità POM e fattore massimo. Fisica, raycast CPU e terreno continuano a usare le rispettive geometrie.
- Nella scena `displacement`, **Material displacement** nella finestra Vultured mostra i conteggi della vista e **Timings (ms)** riporta i tempi complessivi di opachi e prepass con displacement. [Behaviour di esempio](samples/Sandbox/Scenes/DisplacementScene.cs)

## Cel shading e contorni

Ogni `Material` usa `ShadingModel.Lit` di default. Il modello `Toon` usa i parametri base del materiale e ignora `Material.Layers`. Imposta `ShadingModel.Toon` per applicare la rampa alla luce diffusa. Il modello Toon usa le luci a cluster con attenuazione e cookie. Le luci rettangolari conservano l'impronta LTC. La nebbia volumetrica e la prospettiva aerea si applicano al colore risultante.

```csharp
var material = Own(Renderer.CreateMaterial(albedo, toonRamp: ramp));
material.ShadingModel = ShadingModel.Toon;
material.OutlineWidth = 2.5f;
material.OutlineColor = new Vector3(0.015f, 0.01f, 0.025f);
Scene.Rendering.Outlines.InvertedHull = true;
```

- `ToonBands` imposta da 2 a 16 bande, 3 di default. Per una rampa personalizzata passa una `Texture` larga N texel e alta un texel a `CreateMaterial`. Ogni texel RGB moltiplica la luce diffusa di una banda. Il primo texel corrisponde alla luce radente, l'ultimo alla luce frontale. Tieni la texture in vita quanto il materiale.
- `ToonShadowThreshold` confronta la visibilità del sole con una soglia tra 0 e 1. `ToonSpecularStrength` scala il riflesso a scatto, la cui estensione dipende da `Roughness`. `ToonRimStrength` scala la luce ai bordi visibili della mesh.
- `Scene.Rendering.Outlines.InvertedHull` abilita la sagoma sui materiali con `OutlineWidth` maggiore di zero. La larghezza è in pixel del framebuffer, fino a 12. Il passaggio dilata le facce posteriori lungo le normali e usa `OutlineColor` in RGB lineare. Usa mesh chiuse con normali continue lungo la sagoma. Il passaggio supporta materiali opachi e con ritaglio alpha.
- `Scene.Rendering.Outlines.ScreenSpace` abilita un filtro Sobel sulla profondità e sulle normali geometriche del prepass opaco. `Thickness` imposta il raggio di campionamento in pixel. `Color` è RGBA lineare. `DepthThreshold` controlla la sensibilità alle variazioni relative di distanza e `NormalThreshold` quella ai cambi di normale. Il contorno si sovrappone alla scena HDR e può apparire sopra le superfici trasparenti.

I due interruttori partono disattivati e si possono usare insieme. Le statistiche del renderer espongono i controlli in **Outlines** e i tempi GPU in **Timings (ms)**. Nell'editor il componente **Surface material** salva le impostazioni del materiale. L'inspector della scena salva i controlli globali in **Image and post-processing**. Nell'editor i texel della rampa vengono letti in spazio lineare.

## Shader personalizzati

### Materiali di superficie

Crea un file GLSL con una funzione `void surface(inout SurfaceInput i, inout SurfaceOutput o)`. Il motore genera il codice del pass e chiama la funzione con i valori iniziali del materiale PBR. Il file contiene la funzione e gli eventuali helper. Il motore fornisce `#version` e `main`.

```glsl
void surface(inout SurfaceInput i, inout SurfaceOutput o) {
    float noise = texture(noiseMap, i.uv).r;
    o.alpha *= step(parameters.threshold, noise);
    o.emissive += parameters.rimColor.rgb
        * (1.0 - smoothstep(parameters.threshold, parameters.threshold + 0.06, noise));
}
```

```csharp
var material = Own(Renderer.CreateCustomMaterial(shaderPath, [
	new("threshold", ShaderParameterType.Float),
	new("rimColor", ShaderParameterType.Color),
	new("noiseMap", ShaderParameterType.Texture),
]));
material.AlphaMode = AlphaMode.Mask;
material.Parameters.SetFloat("threshold", 0.45f);
material.Parameters.SetColor("rimColor", new Vector4(2.4f, 0.4f, 0.1f, 1));
material.Parameters.SetTexture("noiseMap", noiseTexture);
App.GetMeshRenderer(node)!.Material = material;
```

- `SurfaceInput` espone `uv`, `worldPosition`, `worldNormal`, `worldTangent` e `viewDirection`. Il vettore `viewDirection` punta verso la camera.
- `SurfaceOutput` espone `albedo`, `normal` in spazio tangente, `metallic`, `roughness`, `occlusion`, `emissive` e `alpha`. Il renderer applica luci, ombre e nebbia. La prepass GTAO e SSR legge la rugosità risultante. Con `AlphaMode.Mask`, la scena e le ombre usano lo stesso test su `AlphaCutoff`.
- Per spostare i vertici, definisci `vec3 vertexOffset(VertexInput i)`. Restituisci lo spostamento in spazio locale della mesh. `VertexInput` espone `position`, `normal`, `uv` e `tangent`. Se usi operazioni disponibili solo in uno stadio GLSL, proteggile con `#ifdef CUSTOM_VERTEX` o `#ifdef CUSTOM_FRAGMENT`. I pass mesh e ombre applicano lo stesso spostamento. Imposta `VertexBoundsPadding` con lo spostamento massimo in metri nel mondo per il culling.
- Gli shader mesh leggono `shaderTime` in secondi e le uniform della vista in `frame`, per esempio `frame.cameraPosition` e `frame.sunDirection`. I cinque sampler PBR sono `albedoTexture`, `normalTexture`, `metallicRoughnessTexture`, `occlusionTexture` ed `emissiveTexture`.
- Dichiara i parametri alla creazione del materiale o del pass. Usa `SetFloat`, `SetVector` per `Vector2`, `Vector3` e `Vector4`, `SetColor` per RGBA lineare e `SetTexture` per un massimo di quattro sampler 2D. I valori partono da zero e gli slot texture da bianco. In GLSL usa `parameters.nome` per i valori nel buffer `std140` e il nome diretto per i sampler. Aggiorna i valori sul thread di rendering e mantieni vive le texture finché sono assegnate.

### Ordine di rendering e post-processing

Il prepass opaco scrive profondità, rugosità, normali geometriche e velocità in un unico passaggio. GTAO e SSR leggono la geometria del prepass. Sobel usa profondità e normali, la profondità di campo usa la profondità e il motion blur legge anche la velocità. Acqua e materiali rifrangenti leggono la stessa copia HDR della scena opaca.

Le sagome inverted hull si disegnano con la geometria opaca. Il renderer salva la scena HDR per le riflessioni del frame successivo prima di applicare Sobel. Poi applica motion blur, profondità di campo, effetti solari e bloom. Seguono i pass custom HDR, il tone mapping, i pass custom LDR e FXAA. Il blur di sfondo della GUI campiona l'immagine finale prima di Canvas2D e ImGui.

### Pass di post-processing

Definisci `vec4 postProcess(vec2 uv)` in un file GLSL. Crea il pass con `Renderer.CreateCustomPostPass(path, definitions)` e aggiungilo a `Scene.Rendering.CustomPostProcessing`. Imposta `Enabled` per attivarlo e `Stage` per scegliere `BeforeToneMapping` o `AfterToneMapping`, il valore predefinito. In ogni stadio, il renderer applica i pass nell'ordine della lista a ciascuna vista.

- Lo stadio HDR parte dal colore dopo bloom. Lo stadio LDR parte dal colore dopo tone mapping e precede FXAA, Canvas2D e ImGui. I colori sono lineari in entrambi gli stadi.
- `sceneColor` è il colore iniziale dello stadio. `previousPass` è l'uscita del pass precedente, oppure `sceneColor` all'inizio. `sceneDepth` è la profondità Vulkan 0..1 della scena, risolta a un campione quando MSAA è attivo. I sampler usano UV con origine in alto a sinistra. `resolution` contiene le dimensioni in pixel della vista e `shaderTime` il tempo in secondi.
- Conserva il pass con `Own` nell'applicazione o `App.Own` in un comportamento. `Dispose` lo rimuove dalla lista e rilascia le risorse quando la GPU ha terminato.

### Ricarica a caldo e verifica

Il renderer sorveglia i file passati a `CreateCustomMaterial` e `CreateCustomPostPass`. Al salvataggio, shaderc ricompila sul thread del renderer e sostituisce le pipeline insieme. In caso di errore continua a usare le pipeline precedenti e scrive il percorso e la riga del GLSL nel log. `ShaderVersion` e `ShaderError` riportano lo stato dell'ultima ricarica. Mantieni lo schema C# dei parametri durante gli edit GLSL.

Nell'editor, la finestra **Custom shaders** in modalità Play mostra materiali e pass creati dagli script. Puoi cambiare i valori durante la sessione. Avvia il Sandbox dalla radice del repository per sorvegliare i file in `samples/Sandbox/Assets/Shaders`. Da un'altra cartella il Sandbox usa le copie incluse nella build. Con `--custom-shader-dir` puoi indicare una cartella diversa. Lo script di test usa copie proprie, controlla che una modifica errata conservi l'immagine e verifica il nuovo risultato dopo una correzione.

```powershell
pwsh tools/custom-shader-test.ps1
pwsh tools/custom-shader-test.ps1 -Hdr
pwsh tools/perf.ps1 -Scene custom-shaders -Frames 300
```

## Camere e viste

Con `Scene.Views` vuota, il motore usa `Scene.MainCamera` a schermo intero. Aggiungi due viste per dividere la finestra in colonne.

```csharp
Scene.Views.Add(new View(Scene.MainCamera) { Viewport = new ViewportRect(0, 0, 0.5f, 1) });
Scene.Views.Add(new View(secondCamera) { Viewport = new ViewportRect(0.5f, 0, 0.5f, 1) });
```

Il rettangolo è espresso come `(x, y, larghezza, altezza)` in coordinate normalizzate con origine in alto a sinistra. Per una griglia 2×2, usa larghezza e altezza pari a `0.5f` e origini `(0, 0)`, `(0.5f, 0)`, `(0, 0.5f)` e `(0.5f, 0.5f)`. Le viste sono disegnate per `Order` crescente. A parità di ordine vale la sequenza di inserimento. Nelle zone sovrapposte prevale l'ultima vista.

Ogni vista calcola culling, cluster di luci e cascate del sole dalla propria camera. Le viste riutilizzano la stessa shadow map in sequenza. L'IBL è condivisa e usa la prima vista disegnata per l'eventuale aggiornamento del cielo. `View.PostProcessing`, `Exposure`, `BloomStrength`, `GodRayStrength` e `LensFlareStrength` ereditano i valori del renderer quando sono `null`.

`View.LayerMask` seleziona i nodi i cui bit in `Node.LayerMask` coincidono, anche per le ombre. Il valore predefinito dei nodi è `1`. Lo stesso bit controlla particelle e fiamme. Per il terreno usa `Renderer.TerrainLayerMask`. Cielo e luci sono comuni. Il serializzatore salva i layer dei nodi. Configura le viste di nuovo dopo il caricamento.

Per un'anteprima 3D, crea una `ViewTexture` in `OnLoad` e assegnala a `View.Target`. Mantieni in `Scene.Views` anche le viste della finestra che vuoi mostrare.

```csharp
preview = Own(Renderer.CreateViewTexture(320, 200));
Scene.Views.Add(new View(previewCamera) { Target = preview, Order = -1 });
```

In `OnUpdate`, usa `Canvas.DrawImage(preview, position, size)` per mostrare l'anteprima in unità logiche della finestra. Per un monitor nella scena, assegna `Renderer.CreateViewMaterial(preview)` al nodo che lo rappresenta. Usa `Order` per far disegnare la vista che produce la texture prima di quella che mostra il monitor. Se una vista legge la texture prima che venga prodotta, vede l'ultimo contenuto disponibile. Per escludere il monitor dalla sua stessa ripresa, usa un layer dedicato.

`ViewTexture.Resize` sostituisce l'immagine e la inizializza a nero sul thread di rendering. Canvas2D e i materiali già creati seguono la nuova immagine. Rimuovi la texture dalle viste e dai nodi prima di chiamare `Dispose` e smetti di passarla a Canvas2D. Il motore attende il completamento dei frame in volo prima di liberare le risorse GPU. Canvas2D e ImGui vengono disegnati una volta per frame sulla finestra.

## Specchi piani

Usa una mesh quadrangolare sul piano locale XZ, con normale verso +Y, come `MeshData.Plane()`. Assegna un materiale PBR al nodo. Nell'editor, aggiungi **Planar mirror** e usa **Surface material** per assegnare la normal map.

Da un `Behaviour`, imposta `Node.Mirror` e `Scene.MirrorBudget`.

```csharp
public override void Start()
{
	Node.Mirror = new MirrorPlane { ResolutionScale = 0.5f, UpdateInterval = 2 };
	Scene.MirrorBudget = 2;
}

public override void Stop() => Node.Mirror = null;
```

Leggi `Node.Mirror` per recuperare le impostazioni. Per cambiarle a runtime, assegna una copia con `with`, per esempio `Node.Mirror = mirror with { Roughness = 0.4f }`. Imposta `Enabled = false` per disegnare il materiale di base. La scena salva il componente e il budget nel JSON.

| Proprietà | Effetto |
| --- | --- |
| `ResolutionScale` | Frazione per asse della prima vista sulla finestra, da 0,125 a 1. Il valore predefinito è 0,5. |
| `UpdateInterval` | Numero minimo di frame tra le catture. Il valore predefinito è 1. |
| `Tint`, `FallbackColor` | Tinta del riflesso e colore di riserva, entrambi in RGB lineare. |
| `Roughness` | Sfoca il riflesso campionando i mip della cattura HDR, con valori da 0 a 1. |
| `Distortion` | Spostamento massimo delle UV, da 0 a 0,25. Usa la normal map e `Material.NormalStrength`. |
| `Reflectivity` | Peso del riflesso a incidenza normale, da 0 a 1. Il termine di Fresnel aumenta il peso agli angoli radenti. |

`Scene.MirrorBudget` limita le catture per frame e vale 3 di default. Il motore scarta i quad fuori vista e quelli ripresi da dietro. Aggiorna prima quelli che coprono più schermo e usa la distanza per risolvere le parità. Uno specchio in attesa conserva l'ultima cattura, se disponibile. Le viste secondarie, gli specchi ripresi dentro un riflesso e le superfici in attesa della prima cattura usano il colore di riserva.

La vista specchiata usa un piano vicino obliquo e legge le cascate d'ombra della vista principale. Disegna cielo, terreno, geometrie, trasparenze, nebbia e particelle nel target HDR. L'acqua e i pass di post-processing, compresi i motion vector, restano fuori dalla cattura. La sezione **Planar reflections** mostra il budget e i contatori. **Timings (ms)** riporta il tempo GPU delle catture, inclusa la generazione dei mip.

## ECS

`src/Vultured/Ecs` contiene un piccolo entity-component system. `World` crea le entità (handle con generazione, quindi un handle vecchio si riconosce con `IsAlive`) e conserva i componenti, struct o classi, in sparse set. `world.Query<A, B>()` si itera con `foreach` senza allocare; durante il ciclo creare, aggiungere o togliere componenti lancia un'eccezione, e `CommandBuffer` rimanda le modifiche a dopo il ciclo. `SystemRunner` esegue gli `ISystem` nell'ordine di registrazione. Il componente `SceneNode` collega un'entità a un `Node` della scena. Un esempio è la scena `ecs` (`samples/Sandbox/Scenes/EcsScene.cs`).

## Audio e UI 2D

- `AudioDevice`, `SoundBuffer` e `AudioSource` (cartella `Audio`) usano OpenAL Soft tramite Silk.NET. I buffer si caricano da WAV PCM a 16 bit o si sintetizzano con `ToneSynth`; un `AudioSource` ha volume, tono, loop e posizione 3D con attenuazione, e l'ascoltatore segue la camera. Senza scheda audio il motore resta muto e lo scrive nel log. OpenAL Soft è LGPL e resta una DLL separata caricata a runtime.
- Nel Sandbox, scena `audio-ui`: `B` suona un beep, un ronzio 3D viene dalla fontana di scintille.
- `Application.Canvas` (`Canvas2D`, cartella `Ui2D`) disegna testo, rettangoli e immagini in unità logiche della finestra (testo rasterizzato alla scala DPI, con kerning GPOS) dopo il tone mapping e sotto ImGui. `PushClip` e `PopClip` limitano il disegno a un rettangolo (uno scissor per batch). Il font si legge da `C:\Windows\Fonts` all'avvio (`ApplicationOptions.FontPath` per sceglierne uno) e non è mai incluso nel repository. I colori sono sRGB.

### Riprodurre un video

Da un `Behaviour`, apri un file locale con `App.Videos.Open`. Il player parte in pausa e presenta il primo fotogramma appena il worker lo decodifica.

```csharp
private VideoPlayer _video = null!;

public override void Start()
{
	_video = App.Videos.Open(App.AssetPath("video-signal.avi"));
	_video.BindMaterial(Node);
	if (App.GetWidget<Vultured.Ui.Image>(Node) is { } image) _video.BindImage(image);
	_video.Loop = true;
	_video.Volume = 0.25f;
	_video.Play();
}

public override void Stop() => App.Videos.Remove(_video);
```

- `BindMaterial` assegna al nodo un materiale emissivo. `BindImage` assegna la stessa texture a un widget `Image`. Per disegnare direttamente sul canvas, passa `VideoPlayer.Texture` a `Canvas2D.DrawImage` quando è disponibile. Leggi la proprietà a ogni disegno se il filmato cambia risoluzione.
- `Play()`, `Pause()` e `Stop()` controllano la riproduzione. `Stop()` riporta il cursore all'inizio. `Seek(secondi)` torna al fotogramma chiave e decodifica fino alla posizione richiesta, anche in pausa. `PrepareAsync()` attende un fotogramma decodificato senza richiedere un frame del renderer.
- `Position`, `Duration` e `PresentedTimestamp` sono in secondi. `PlaybackRate` va da 0,25 a 4 e varia anche il tono dell'audio. `Volume` va da 0 a 1. `EndOfStream` scatta sul thread di gioco anche a ogni giro in loop. `Error` riporta gli errori di decodifica video.
- FFmpeg decodifica su worker con code limitate. `libswscale` converte in RGBA, applicando la matrice BT.601 o BT.709 e il range segnalato dal video. Vulkan carica solo i nuovi fotogrammi da mostrare, con un buffer di staging per frame in flight. OpenAL riproduce il PCM stereo convertito da `libswresample` a 48 kHz. Il cursore di OpenAL guida il video mentre l'audio scorre. I clip senza audio usano il tempo reale. In **Video playback** trovi i fotogrammi mostrati, gli scarti e l'orologio attivo.
- Nell'editor, copia il media nella cartella `Assets` del progetto. Sul nodo con mesh o widget `Image`, aggiungi **Video player**. In **File** usa il percorso relativo ad `Assets`. Imposta **Loop**, **Autoplay** e **Volume**, applica il componente e prova la scena in Play. Lo script può recuperare il player con `App.GetVideo(node)`.
- Il Sandbox e i test condividono `samples/Sandbox/Assets/video-signal.avi`. Il file pesa 858.188 byte e contiene 48 fotogrammi I420 da 128 × 72 a 12 fps e impulsi PCM mono a 440 Hz. Rigeneralo con `python tools/generate-video-fixture.py`. Lo script scrive l'AVI con la libreria standard di Python.

### GUI a componenti

`Application.Gui` (cartella `Ui2D/Gui`, namespace `Vultured.Ui`) è l'interfaccia di gioco; ImGui resta l'overlay di debug e si disegna sopra. È un albero di widget persistente: si costruisce una volta e ogni frame viene misurato, disposto, riceve l'input e si disegna su `Canvas`, sopra quello che `OnUpdate` vi disegna.

- Widget: `Label`, `Button`, `Checkbox`, `Toggle`, `Slider` (con `Step = 1` è intero), `Select` (lista a comparsa sopra tutto, navigabile da tastiera), `TextInput` (cursore, selezione, appunti di sistema, niente IME), `Image`, `ProgressBar`, `ScrollView` (ritaglio con scissor), `Dialog` modale (`Gui.ShowModal`) e `Tooltip` su qualunque widget. Eventi: `Clicked`, `ValueChanged`, `Submitted`, `Closed`; i valori impostati da codice non li fanno scattare.
- Layout in unità logiche, quindi indipendente da risoluzione e DPI: `Stack` verticale o orizzontale con `Spacing` e `Grow`, `Grid`, `Panel` che sovrappone i figli. `Margin`, `Width`/`Height`, `MinSize` e l'allineamento (`Start`, `Center`, `End`, `Stretch`) ancorano un widget a bordi, angoli o centro di `Gui.Root`, che copre lo schermo.
- Focus: Tab e Maiusc+Tab seguono l'ordine dell'albero, le frecce vanno al widget più vicino in quella direzione, Invio attiva, Esc chiude liste e dialoghi. L'anello del focus si vede solo quando il focus arriva da tastiera o gamepad.
- Input: la GUI legge una coda di `GuiEvent` indipendente dal dispositivo (puntatore, caratteri, azioni `Up`/`Down`/`Left`/`Right`/`Accept`/`Cancel`/`Next`/`Prev` e tasti di modifica del testo). `SilkGuiInput` la riempie da tastiera e mouse; un gamepad basta che accodi le azioni di navigazione. Quando ImGui vuole mouse o tastiera la GUI non li riceve; `Gui.WantsPointer` e `Gui.WantsKeyboard` dicono al gioco cosa ha usato la GUI, e la camera di `CreateFlyCamera` li rispetta.
- Temi: `Theme.Dark()` e `Theme.Light()` (colori, dimensioni del testo, padding, raggio degli angoli); assegnare `Gui.Theme` cambia tutto al frame successivo. Lo skin predefinito è una maschera a angoli arrotondati generata nel codice e disegnata a nove sezioni (`NineSlice`), quindi non serve nessun file; `Panel.Skin`, `Button.Skin` o `Theme.PanelSkin` accettano una texture qualunque con i suoi bordi.
- `GuiGallery.Build(gui)` restituisce un pannello con un esemplare di ogni widget, da aggiungere a `Gui.Root` in una scena demo.
- Il testo usa le dimensioni del font già cotte (12-64 px per la scala DPI); quelle intermedie si scalano dalla più vicina.

## Texture a blocchi

Copia i file `.ktx2` in `Assets/` o importali dal browser degli asset di Vultured Editor. Puoi usarli negli stessi campi di una PNG. Il motore legge texture 2D con orientamento predefinito KTX2 e senza supercompressione. Supporta RGBA8, BC1 RGB e RGBA, BC3 e BC7 in UNORM e sRGB, oltre a BC5 UNORM.

All'esportazione il cooker crea tutte le mip e comprime albedo, colore con alpha e texture RGBA lineari in BC7. Le normali opache con Z positivo usano BC5. Le normali che richiedono più canali e le immagini glTF condivise tra slot di normali e altri slot usano RGBA8. I file KTX2 esistenti conservano formato e mip.

In **Build settings**, scegli **BC7 quality**. `Fast` usa il modo 6 e prova il modo 5 per i blocchi con alpha. `Balanced` aggiunge una ricerca limitata delle partizioni del modo 1 e raffina gli estremi. `High` prova tutte le partizioni del modo 1, le rotazioni del modo 5 e un passaggio di raffinamento in più. La scelta vale per l'intero progetto e fa parte della chiave di cache. Puoi impostarla anche con il parametro `textureQuality` di `build_export`.

Se Vulkan supporta il formato, il motore copia i blocchi di tutte le mip dal buffer di staging all'immagine GPU. Altrimenti decodifica ciascuna mip in RGBA8 e conserva lo spazio colore del file. Gli shader ricostruiscono Z per le normali BC5 dopo il campionamento. In **KTX2 textures** trovi memoria allocata per le immagini, numero di upload diretti e fallback, tempo di caricamento e tempo di upload GPU.

Da un `Behaviour`, carica un asset con `App.LoadTexture("texture.ktx2")`. Per una normal map cotta usa `normal: true`. La texture appartiene allo script e `Texture.PixelFormat`, `MipLevels` e `GpuBytes` descrivono l'immagine creata. `App.SetMaterialAlbedo(material, texture)` cambia l'albedo per tutti i nodi che usano il materiale. Riassegna l'albedo precedente o stacca il materiale prima di liberare la texture con `Dispose()`. Includi in `extraAssets` gli asset che carichi solo per nome da uno script.

La scena `compressed-textures` mostra il PSNR rispetto alla sorgente. Premi `H` per vedere l'errore RGB per texel. Per misurare la stessa immagine a 2048×2048, aggiungi `--texture-benchmark`. Il log riporta il tempo per creare il KTX2 con tutte le mip, i byte allocati sulla GPU e il tempo di caricamento da memoria.

## Texture dinamiche

`DynamicTexture` e `RenderTexture` derivano da `Texture`. Passale a `Renderer.CreateMaterial` in qualsiasi slot, oppure a `Canvas2D.DrawImage`.

### Dipingere sulla CPU

Modifica `DynamicTexture` sul thread del renderer, ad esempio in `OnUpdate`. La texture parte da nero trasparente oppure da un'immagine RGBA8 fornita al costruttore. `Rgba` espone i pixel correnti in sola lettura. `SetPixels` sostituisce un rettangolo con righe RGBA8 contigue.

Chiamando `PaintAt(uv, brush)` inizi il tratto. Per ogni nuovo punto, chiama `PaintStroke(uvPrecedente, uv, brush)`. I timbri distano al massimo mezzo raggio e ogni segmento include il punto finale. Le UV sono limitate a [0, 1], con V = 0 sulla prima riga. Ai bordi il pennello viene ritagliato. Se il raycast passa a un'isola UV discontinua, ricomincia il tratto con `PaintAt`. Gli indici di triangolo sono facoltativi e le UV arrivano dal chiamante.

`PaintBrush` usa un colore RGBA lineare, un raggio in texel e una durezza che definisce la parte piena del timbro. L'opacità moltiplica l'alpha del colore. `Normal` sovrappone il colore, `Additive` lo somma, `Multiply` scurisce l'RGB ed `Erase` riduce l'alpha. Usa `srgb: false` per mappe dati.

All'inizio del frame il renderer unisce le modifiche in un rettangolo e carica solo quella parte del livello base. Il buffer di staging del frame viene riutilizzato dopo il fence già previsto dal renderer. I blit rigenerano l'intera catena mip.

### Disegnare nella texture sulla GPU

`RenderTexture` è un attachment RGBA8 lineare a singolo campione, con un attachment di profondità opzionale. Il primo frame inizializza il colore a nero trasparente. `BeginRendering` apre un pass di dynamic rendering e imposta viewport e scissor. Il pass conserva il colore precedente salvo un `clearColor` esplicito, e azzera la profondità al valore `clearDepth` quando presente. `EndRendering` rende il colore campionabile dai pass successivi.

Registra il pass in `Renderer.BeforeScene`. Puoi usare `AdditiveBrushStamp` per accumulare timbri, oppure registrare i tuoi draw con una pipeline compatibile con `RenderTexture.AttachmentFormat` e `DepthFormat`. Mantieni l'ordine di registrazione e invio dei pass sulla coda grafica.

```csharp
var target = Own(new RenderTexture(Device, 512, 512));
var stamp = Own(new AdditiveBrushStamp(Device));
var brush = new PaintBrush(24, 0.5f, 0.4f, Vector4.One, PaintBlendMode.Additive);
Renderer.BeforeScene += cmd =>
{
    target.BeginRendering(cmd);
    stamp.Draw(cmd, target, new Vector2(0.5f, 0.5f), brush);
    target.EndRendering(cmd);
};
var material = Renderer.CreateMaterial(target);
```

## Animazione scheletrica

`Model.Load` e `Model.Create` preparano automaticamente le mesh glTF con una skin. Aggiungi `model.Root` alla scena e chiama `model.SampleAnimation(model.Animations[0], (float)Time.Total)` in `OnUpdate` per riprodurre la prima clip. Il tempo è in secondi. Passa `loop: false` per fermarti all'ultimo fotogramma, oppure una clip `null` per tornare alla posa iniziale. Per posizionare il modello animato nella scena, usa `model.Root.Transform`.

Il motore campiona le pose sulla CPU e deforma posizioni, normali e tangenti con uno shader compute. Il passaggio della scena e le ombre a cascate, comprese quelle dei materiali con soglia alpha, leggono gli stessi vertici deformati. Ogni skin usa fino a `SkinPose.MaxJoints` (256) giunti e quattro influenze per vertice (`JOINTS_0` e `WEIGHTS_0`). Le sfere dei giunti seguono la posa corrente e delimitano la mesh per il culling.

Per geometria procedurale, aggiungi un elemento in `MeshData.SkinWeights` per ogni vertice prima di chiamare `Mesh.Create`. Chi costruisce direttamente la lista di disegno può campionare `SkinPose.Sample` e assegnare la posa a `RenderItem.Skin`.

Il test Vulkan `dotnet run --project tests/SkinningSmoke` genera una mesh glTF a due giunti, anima più istanze e verifica otto frame con il validation layer Khronos. Non usa mouse o tastiera.

## Meteo ed effetti elettrici

Assegna un `WeatherSystem` a `Scene.Weather`. `WeatherPreset` include `Clear`, `Rain`, `Snow` e `Storm`. Chiama `SetPreset` per passare a un preset. La transizione usa `TransitionSeconds` o la durata passata alla chiamata. Con durata zero il cambio è immediato. Se cambi preset durante una transizione, il sistema riparte dai valori correnti.

```csharp
Scene.Weather = new WeatherSystem(WeatherPreset.Clear);
Scene.Weather.SetPreset(WeatherPreset.Rain, transitionSeconds: 4);
```

- `WeatherSystem.Current` espone copertura e oscurità delle nuvole, vento, intensità delle precipitazioni, bagnato, neve depositata, densità della nebbia e intensità del sole. Il vento è in metri al secondo lungo X e Z. Il meteo usa il sistema di nuvole e nebbia del renderer e può accompagnare `Scene.Rendering.TimeOfDay`.
- Pioggia, fiocchi e schizzi vengono istanziati sulla GPU in un volume attorno alla camera. Una mappa di profondità da 512 × 512 texel copre 64 × 64 m attorno a ogni vista. Mesh opache, mesh con ritaglio alpha e terreno formano il riparo della mappa. La stessa mappa limita il bagnato e l'accumulo di neve sui materiali e sul terreno. Pendenza e rumore determinano dove si formano le pozzanghere, con increspature animate dalla pioggia. Gocce e schizzi prendono la luce del cielo della scena: di notte o sotto un cielo scuro si attenuano con esso invece di brillare come di giorno.
- `Storm` genera fulmini periodici. Usa `WeatherSystem.Strike(inizio, fine)` per innescarne uno in coordinate mondo. Il lampo illumina la scena e le nuvole. `Application` riproduce il tuono sintetizzato in 3D con un ritardo di un secondo ogni 343 m.

### Archi elettrici

Aggiungi **Electric arc** nell'ispettore di un nodo. Seleziona il nodo per vedere la scarica e gli estremi nella viewport. Il file di scena salva il componente. Al caricamento, le vecchie voci `electricArcs` diventano nodi con il componente.

- In modalità **Segment**, l'arco parte dall'origine del nodo. **End node** sceglie il bersaglio e **End node offset** sposta l'estremo nelle coordinate locali del bersaglio. Senza un bersaglio risolto si applica **End offset** nelle coordinate locali del nodo di partenza.
- In modalità **Path**, scegli uno **Spline path** sullo stesso nodo o su un altro nodo. **Path start** e **Path end** sono frazioni della lunghezza della spline nelle sue coordinate locali. Usa l'intervallo da 0 a 1 per percorrerla tutta, anche se chiusa. Un intervallo vuoto o una spline mancante produce zero segmenti.
- `Jaggedness` limita lo spostamento perpendicolare alla tangente come frazione della lunghezza in coordinate mondo del tratto attivo. `BranchCount` prova fino a otto diramazioni a intervalli regolari. `BranchProbability` imposta la probabilità di ciascuna. `RefreshSeconds` e `Seed` governano la forma e il tremolio. `Sparks` attiva le scintille all'estremo finale.
- `Color` usa RGB lineare, `Width` è in metri, `Intensity` regola il bagliore e `LayerMask` seleziona le viste interessate. Il renderer usa al massimo una luce puntiforme per arco. Su una spline la posiziona al baricentro del tratto attivo con raggio pari al maggiore tra `LightRange` e metà della lunghezza del tratto. Imposta `LightRange = 0` per spegnerla.

Da un `Behaviour`, leggi o assegna `Node.ElectricArc`. Usa un nome o un ID per i riferimenti ai nodi della stessa scena. Il renderer Vulkan applica le modifiche nello stesso frame. `Scene.GetElectricArcSegmentCount(Node)` conta la geometria della scarica, incluse le diramazioni. Il conteggio per vista in **Electric arcs** include anche scintille e fulmini, con un limite di 4096 segmenti. La sezione mostra i tempi di preparazione, upload e disegno.

```csharp
Node.ElectricArc = new ElectricArcSettings { EndNode = "Terminale", Sparks = true };
Node.ElectricArc = Node.ElectricArc with
{
	Mode = ElectricArcMode.Path, PathNode = "Cavo", PathStart = 0.25f, PathEnd = 0.60f,
};
int segmenti = Scene.GetElectricArcSegmentCount(Node);
Node.ElectricArc = null;
```

```powershell
pwsh tools/render-test.ps1 -Scene electric-arcs
& tools/perf.ps1 -Scene electric-arcs -Frames 600 -ExtraArgs @('--electric-arc-stress','--deterministic')
```

## Nebbia volumetrica

`Scene.Rendering.Fog` espone le impostazioni `VolumetricFogSettings`. Attiva l'effetto con `Scene.Rendering.Fog.Enabled = true` o usa la sezione **Volumetric fog** nella finestra delle statistiche.

- `Density` imposta l'estinzione all'altezza `BaseHeight` e sotto di essa. `HeightFalloff` controlla il decadimento esponenziale sopra quella quota. Entrambi sono espressi in unità di mondo inverse.
- `Albedo` imposta la frazione di luce diffusa in RGB lineare. `Anisotropy` controlla la diffusione di Henyey-Greenstein. Con un valore positivo i fasci risaltano quando si guarda verso la sorgente.
- `Wind` sposta il rumore tridimensionale in unità di mondo al secondo. `NoiseStrength = 0` rende uniforme la densità a parità di quota e volume locale.
- `SetVolumes` sostituisce fino a 32 volumi locali. Crea una scatola allineata agli assi con `FogVolume.Box(centro, semiEstensioni, densità)` o una sfera con `FogVolume.Sphere(centro, raggio, densità)`: aggiungono la loro densità. Usa `Density = 0` per lasciare visibili solo i volumi locali.
- `FogVolume.ClearBox(centro, semiEstensioni, diradamento)` e `FogVolume.ClearSphere(centro, raggio, diradamento)` tolgono la frazione `diradamento` (da 0 a 1) di tutta la nebbia al loro interno, in altezza e dei volumi additivi, per gli interni e i ripari. I volumi che diradano si moltiplicano fra loro e l'ordine dei volumi non conta. Come gli altri volumi sfumano nell'ultimo quarto della loro estensione: dimensionali poco più grandi della stanza e un filo di nebbia entra dalle porte. `Center`, `HalfExtents`, `IsSphere`, `Blend` e `Amount` leggono un volume; `With(...)` ne restituisce una copia con posizione, dimensioni, quantità o modo diversi. La scena `fog-clearing` del Sandbox aggiunge, cambia e toglie un volume così da script.
- Con un meteo attivo vale la densità maggiore tra `Density` e quella del meteo: la pioggia può addensare la nebbia della scena, ma un cielo sereno non la dirada.
- `ResetHistory()` scarta la storia temporale dopo un taglio di camera. Il rumore animato usa `Renderer.SimulatedSeconds` in modalità deterministica e il jitter dipende dal numero di frame.

Il renderer usa una griglia di 160 × 90 × 48 froxel tra `Camera.Near` e `Camera.Far`, con due fette esponenziali per ogni fetta dei cluster. Nella nebbia contribuiscono l'irradianza ambientale, il sole con ombre a cascata e le luci puntiformi e spot con i rispettivi cookie. Il motore genera shadow map solo per il sole. Materiali opachi, trasparenti, cielo, particelle e fiamme campionano la nebbia prima del tone mapping.

## Occlusione e riflessi in screen space

`Scene.Rendering.ScreenSpace` espone le opzioni `AmbientOcclusion` (GTAO) e `Reflections` (SSR), entrambe disattivate all'avvio. Si possono attivare anche dalla sezione **Screen-space lighting** delle statistiche ImGui. `OcclusionRadius`, `ReflectionDistance` e `ReflectionThickness` sono in unità di mondo. `OcclusionStrength` va da 0 a 1.

Un prepass a 1× scrive profondità e rugosità delle superfici opache, incluse quelle alpha-tested. Il GTAO ricostruisce le normali dalla profondità, calcola la visibilità a metà risoluzione e la filtra nello spazio e nel tempo prima dell'upsampling bilaterale. La visibilità agisce sulla luce indiretta, con un'approssimazione del rimbalzo multiplo per la componente diffusa e un fattore di occlusione per quella speculare.

I riflessi percorrono la piramide Hi-Z a metà risoluzione e campionano i mip del colore HDR del frame precedente. Il contributo torna gradualmente all'IBL ai bordi e sulle superfici ruvide. Anche un raggio senza intersezioni valide usa l'IBL. Le normali ricostruite descrivono la geometria visibile e i buffer temporali usano la riproiezione della camera e un controllo della profondità. La sequenza di campionamento dipende dal numero di frame. La cronologia si azzera al ridimensionamento e quando cambiano proiezione o parametri. Per un taglio di camera o una sostituzione della scena, chiamare `Renderer.ResetScreenSpaceHistory()`.

## Sfocatura, profondità di campo e motion blur

Configura gli effetti in `Scene.Rendering.PostProcessing`, nella sezione **Post-processing** di ImGui o nell'inspector **Image and post-processing** dell'editor. Una vista può usare impostazioni proprie con `View.PostProcessing`. Il raggio dello sfondo GUI si imposta sul renderer per l'intera finestra.

- **Sfocatura riutilizzabile.** Crea un `BlurPass` con la dimensione dell'immagine e il formato di destinazione. Chiama `Record(cmd, frameSlot, imageView, radius)` una volta per slot dopo il completamento della sua fence. In un callback di `Renderer.BeforeScene` usa `Renderer.FrameSlot`. Passa una vista colore 2D a campione singolo e filtrabile linearmente, nello stato `ShaderReadOnlyOptimal`. La vista restituita è pronta per il campionamento nel fragment shader con `BlurPass.Sampler`. Ha la stessa dimensione dell'ingresso e resta valida fino al riuso o alla distruzione del pass. Il raggio è in pixel. A zero restituisce l'ingresso, fino a 8 usa un gaussiano separabile, oltre 8 usa dual Kawase fino a 96.
- **Sfondo per Canvas2D e GUI.** Imposta `Panel.BackgroundBlur = true` o chiama `Canvas.DrawBlurredBackground(position, size)`. Tutte le richieste dello stesso frame campionano una copia della finestra dopo tone mapping e FXAA, prima di Canvas2D e ImGui. `BackgroundBlurRadius` controlla il raggio condiviso in pixel del framebuffer. A zero il pannello disegna soltanto il colore semitrasparente del tema.
- **Profondità di campo.** Attiva `DepthOfField` su una vista prospettica. Imposta `FocusDistance` in metri, `Aperture` come numero f e `FocalLength` in millimetri. Il modello a lente sottile usa un sensore alto 24 mm e limita il raggio del cerchio di confusione a 24 pixel. Il filtro raccoglie il bokeh vicino e lontano a metà risoluzione e li compone sul colore HDR. `Autofocus` usa la profondità opaca al centro della vista e ripiega su `FocusDistance` se il centro mostra il cielo.
- **Motion blur.** Attiva `MotionBlur`, imposta `ShutterAngle` tra 0 e 360 gradi e `MotionBlurMaxRadius` tra 0 e 48 pixel. L'angolo è riferito a un fotogramma di 1/60 s: l'otturatore resta aperto `ShutterAngle / 360 × 1/60` s a qualunque frequenza, quindi un oggetto alla stessa velocità lascia una scia della stessa lunghezza a 60, 144 o 240 Hz. Il prepass a campione singolo scrive rugosità in R e lo spostamento UV dal frame precedente a quello corrente in G e B. Il filtro usa il vettore dominante per tassello, quello dei tasselli vicini e la profondità per ricostruire il colore lungo il moto. Le mesh con skinning usano anche le posizioni dei vertici del frame precedente. Terreno, erba e vegetazione usano il moto della camera. Per i `RenderItem` creati a mano imposta `MotionKey` a un riferimento stabile e univoco per oggetto. Dopo un taglio di camera o un teletrasporto, chiama `Renderer.ResetScreenSpaceHistory()`.
- La geometria opaca e con ritaglio alpha determina profondità e moto. Trasparenze, particelle e cielo condividono la profondità e il moto opachi sottostanti. I pass usano uno schema di campionamento fisso e funzionano in modalità deterministica.

## Testo nel mondo

`WorldText` disegna testo multilinea nel pass HDR, prima di bloom e tone mapping. Crea un `WorldTextFont` da un file TrueType locale e condividilo fra le etichette. L'atlante SDF viene calcolato sulla CPU alla creazione del font, caricato al primo uso e riutilizzato fino alla chiusura del renderer. I glifi di tutte le etichette che condividono il font vengono disegnati con una chiamata per modalità di profondità.

```csharp
var font = WorldTextFont.FromFile(SystemFonts.FindDefault());
var anchor = Scene.Root.Add(new Node("Cartello"));
anchor.Transform.Position = new Vector3(0, 2, 0);
Scene.WorldTexts.Add(new WorldText(anchor, font, "Officina\nIngresso")
{
    Alignment = TextAlign.Center,
    Size = 0.4f,
    Color = new Vector4(1f, 0.8f, 0.3f, 1f),
    OutlineWidth = 0.04f,
});
```

- `Orientation` è `Billboard` di default e orienta il testo secondo gli assi della camera. `Size` è l'altezza nominale del font in metri. Imposta `ScreenSize` a un valore positivo per fissare invece l'altezza nominale del billboard in pixel del framebuffer.
- `WorldTextOrientation.Plane` usa il piano XY locale del nodo e ne segue rotazione, scala e gerarchia. L'origine è in cima al blocco, sul bordo sinistro, al centro o sul bordo destro secondo `Alignment`. Metriche, kerning e caratteri disponibili sono quelli della UI 2D.
- I colori sono RGBA lineari. `OutlineColor` e `OutlineWidth` definiscono il contorno. `ShadowColor` e `ShadowOffset` definiscono un'ombra spostata a destra e in basso per valori positivi. Spessore e spostamento sono frazioni della dimensione nominale, con un limite di 1/16 per asse.
- La geometria davanti al testo lo occlude. `DrawOnTop = true` ignora il depth buffer e disegna l'etichetta dopo il resto della scena HDR. `Scene.Rendering.WorldTextFogDensity` applica al testo una nebbia esponenziale nel colore dell'orizzonte, con densità in metri inversi e valore predefinito zero.

## Terreno

`Terrain` disegna una heightmap a chunk con LOD per distanza (geomipmapping con transizioni graduali e gonne anti-crepe), ombre a cascate, quattro layer di materiale dipinti in una splat map, erba istanziata con vento e alberi e cespugli sparsi con Poisson disk. `Renderer.Terrain` lo attiva. `Heightfield` (`GetHeight`, `GetNormal`, `Raycast`, `Heights`) non usa la GPU, quindi serve anche alla fisica. Il Sandbox lo mostra con `--scene terrain`, e `pwsh tools/terrain-test.ps1 -ExtraArgs --terrain -Screenshot out.png` ne fa uno screenshot.

`Terrain.Paint` e `Terrain.AutoPaint` modificano subito i pesi di `Terrain.Splat`. Il renderer unisce i rettangoli modificati tra due frame e copia il rettangolo risultante nella texture, tramite un buffer di staging per ciascun frame in volo. Le tile d'erba interessate vengono rigenerate quando servono. Per rigenerare alberi e cespugli dopo la pittura, richiamare `Terrain.ScatterVegetation`.

#### Prato denso

Imposta `Scene.Grass = new GrassSettings { GpuDriven = true, Density = 48 }` da un `Behaviour` in una scena con terreno. `Scene.Grass` legge le impostazioni correnti. Sostituiscile con `with` per cambiare densità, specie, LOD o vento. Assegna `null` per rimuovere l'erba. Nei terreni creati in editor, la scena salva le impostazioni in `Landscape.Grass`. Nell'inspector **Terrain** apri **Grass field settings**. I terreni esistenti senza `GpuDriven` usano l'erba istanziata precedente.

`Density` indica i candidati per metro quadrato sullo strato scelto da `Layer`. `FieldMap` accetta mappe quadrate opzionali ordinate per righe lungo Z e colonne lungo X. `Density` moltiplica il peso dello strato con byte da 0 a 255. `Height` scala l'altezza del filo da 0,25 a 1,75. `ColorRgb` contiene tre byte RGB lineari per texel. `Species` usa 0 per il piazzamento basato sui pesi e 1, 2 o 3 per erba bassa, erba alta o fiori. Sostituisci l'oggetto mappa per aggiornare i dati sulla GPU. `MaxInstances` limita le istanze complessive per vista.

Aggiungi `Scene.GrassInteractions[node] = new GrassInteraction(1.5f)` per seguire il nodo di un personaggio, veicolo o corpo fisico. `Offset` sposta il contatto in coordinate mondo. Rimuovi la voce per lasciare recuperare il prato con il tempo di dimezzamento `RecoveryHalfLife`. Il renderer considera fino a 64 sorgenti attive. `WindStrength` moltiplica `Scene.Lighting.WindVelocity` e `GustStrength` controlla le raffiche.

La scena `grass-field` contiene un esempio di script e mostra la ripresa del prato dietro una sfera. La UI **Terrain grass** mostra le istanze GPU per LOD. Le misure GPU sono in **Timings (ms)** e in `pwsh tools/perf.ps1 -Scene grass-field -Width 1920 -Height 1080`. Consulta il [confronto delle tecniche per l'erba](docs/GRASS.md).

## Particelle e fiamme

`ParticleEmitter.SoftnessDistance` e `VolumetricFlame.SoftnessDistance` impostano la distanza di dissolvenza dalle superfici opache, in unità del mondo lungo l'asse di vista. Il valore predefinito è 0,1. Imposta 0 per disattivare la dissolvenza. Con MSAA il renderer usa il campione zero della profondità. La stessa impostazione vale per le particelle con blending alfa e additivo.

`ParticleEmitter.Count` indica quante particelle sono vive. In `Renderer.Stats`, `LiveParticles` è il totale e `ParticlesPerEmitter` riporta i conteggi del frame nell'ordine degli emettitori passati al renderer. `Particles` conta le istanze inviate alla GPU, fino alla capacità del buffer. La finestra ImGui mostra il totale e i conteggi per emettitore su una riga.

## Nuvole volumetriche

Il cielo procedurale calcola le nuvole a metà larghezza e altezza, accumula i campioni nel tempo e li ricostruisce usando la profondità degli opachi. L'offset di campionamento dipende dal numero di frame. Il renderer azzera la cronologia al ridimensionamento e rileva i salti di posizione, direzione e campo visivo. Per uno stacco di camera deciso dall'applicazione si può chiamare `Renderer.ResetCloudHistory()` prima di disegnare il nuovo fotogramma.

## Cielo fisico

Imposta `Scene.Rendering.TimeOfDay` in `OnLoad` per attivare il cielo fisico, ad esempio:

```csharp
Scene.Rendering.TimeOfDay = new TimeOfDay
{
    Hour = 6.5,
    Date = new DateOnly(2026, 6, 21),
    Latitude = 45,
    Speed = 0.1,
};
```

`Hour` è l'ora solare locale, con il Sole al culmine alle 12. Il mondo usa +X per l'est, −Z per il nord e metri sopra il livello del mare lungo Y. La data e la latitudine determinano il percorso del Sole e una fase lunare approssimata. `SunDirection` e `MoonDirection` puntano dall'osservatore verso i due corpi.

`Speed` indica quante ore passano per secondo di simulazione. Usa `0` per fermare l'orologio o un valore negativo per andare indietro. `Application` lo avanza con `Time.Total`, che in modalità deterministica dipende dal numero di frame presentati e dal passo fisso. Se usi il renderer direttamente, chiama `TimeOfDay.Advance(seconds)` con il tuo passo di simulazione.

Lo scattering di Rayleigh e Mie e l'assorbimento dell'ozono sono calcolati con LUT compute per un'atmosfera terrestre. Il Sole o la Luna, in base alla luce diretta più intensa, orientano la luce direzionale e le sue ombre. Le nuvole ricevono il colore di questa luce e un gradiente ambientale. Le stelle scintillano e sfumano al crescere della luminanza del cielo. L'elevazione solare moltiplica `Scene.Rendering.Exposure` da 1 di giorno fino a 4 di notte. L'IBL si aggiorna quando il Sole si sposta di un grado, con una soglia analoga per la Luna e un aggiornamento periodico per le nuvole. Dopo la prima generazione, il cielo viene catturato in un frame e la convoluzione è distribuita sui tre successivi.

La prospettiva aerea usa il volume di froxel in HDR per mesh opache e trasparenti, terreno, erba e vegetazione. Il campionamento delle mesh trasparenti avviene alla profondità di ogni superficie prima dell'alpha blending. Una `Scene.Rendering.Skybox` HDR ha la precedenza sul cielo fisico. Assegna `null` a `Scene.Rendering.TimeOfDay` per tornare al cielo procedurale con `Scene.Lighting`.

## Acqua

Un nodo ha acqua quando ha il componente `Water` (`WaterSettings`). Il livello dell'acqua è la Y mondo del nodo; posizione, rotazione e scala orizzontale collocano la forma.

- `Shape` sceglie la forma. `Infinite` copre l'orizzonte con una mesh che segue la camera ad anelli LOD raccordati. `Rectangle` e `Circle` usano `Size` (lati in unità del nodo) e tagliano l'acqua sul bordo, così una piscina o una pozzanghera non esce dal contorno. `Mesh` usa la mesh del Mesh Renderer del nodo, che l'acqua nasconde, e segue le modifiche a runtime della mesh. Per `Infinite`, `Size` è il lato del quadrato delle increspature attorno al nodo.
- `Waves` sceglie il modello. `Ocean` anima le onde del `Preset`; nelle forme chiuse le onde si spostano solo in verticale e restano nel bordo. `Flow` scorre una normal map lungo una flow map. `Still` è acqua ferma che si muove solo con le increspature.
- `WaterPreset.Gerstner` è il valore predefinito e somma otto onde pesate dallo spettro di Phillips. `WaterPreset.Realistic` usa JONSWAP con diffusione direzionale e tre cascate da 256 × 256 su periodi di 250, 37 e 7 metri. La GPU evolve lo spettro, esegue l'IFFT di Stockham e aggiorna le mip di spostamento, derivate e Jacobiano. Il Jacobiano alimenta la schiuma persistente, che decade nel tempo. La luce del sole produce riflessi e diffusione approssimata sulle creste retroilluminate. `WaterPreset.Stylized` usa tre onde sinusoidali, colori a fasce secondo la profondità, riflessi a soglia e linee di schiuma animate alle intersezioni. `WindSpeed` regola il vento del preset realistico in m/s (0–35). `WindDirectionDegrees` misura l'angolo da +X verso +Z.
- Con `Flow`, le UV della mesh campionano la flow map lineare `FlowMap` con il vettore in RG (`0,5` equivale a zero). Il flusso scorre la normal map lineare e ripetibile `NormalMap` in due fasi alternate. `NormalTiling`, `FlowRate` (cicli/s) e `FlowDistance` (spostamento UV per ciclo) regolano il movimento. `WaterBody.FlowMap` e `WaterBody.NormalMap` sostituiscono da script le texture del progetto.
- Tutte le forme usano riflessi IBL e rifrazione da colore HDR e profondità della scena opaca. `Absorption` e `DeepColor` regolano il colore in profondità. Il preset Realistic sfuma verso il cielo all'orizzonte e usa la prospettiva aerea quando l'atmosfera fisica è attiva.
- L'acqua `Still` e `Flow` ha anche impostazioni di riva, tutte spente per default:
  - `ShoreBlend` (m) assottiglia l'acqua sul fondo: dove la profondità misurata dalla profondità della scena opaca scende sotto questo valore, l'acqua sfuma nel terreno sottostante. Il bordo segue quindi il livello;
  - `WetShore` (m) inzuppa il terreno attorno a rettangolo, cerchio o mesh: un decal interno, largo un terzo in più della forma, scurisce l'albedo e abbassa la rugosità da mezzo metro sotto il livello fino a `WetShore` sopra, con una sfumatura verso l'alto e verso il contorno. Il terreno bagnato passa per l'illuminazione normale, quindi riceve anche SSR e riflessi ray tracing. Conta nel budget dei decal visibili e richiede `Scene.DecalsEnabled`;
  - `ScreenReflections` specchia la scena quando la scena ha `Rendering.ScreenSpace.Reflections` attivo. L'acqua entra nel prepass in screen space come superficie piatta con la sua `Roughness`, quindi il pass SSR dei materiali la traccia come una superficie opaca: piramide Hi-Z, mip dell'HDR del frame precedente con riproiezione, cono di sfocatura dalla rugosità e storico temporale. Lo shader dell'acqua legge quel riflesso spostato dalle increspature: il raggio increspato sposta il punto specchiato come se fosse dietro la superficie alla stessa distanza dell'occhio, e la lettura resta sui pixel coperti dall'acqua. Dove l'SSR non trova nulla resta il cielo IBL. Nel prepass l'acqua copre il fondo, quindi GTAO, ombre RT, profondità di campo e motion blur vedono la superficie dell'acqua;
  - `Roughness` (0,02–1, predefinito 0,16) regola la nitidezza del riflesso;
  - con `RainRipples` la pioggia disegna anche anelli procedurali sulla normale, proporzionali all'intensità della pioggia e assenti sotto una tettoia (mappa di occlusione delle precipitazioni). Il riflesso del sole su queste acque tiene conto delle ombre.
- Da un `Behaviour`, `App.GetWater(node)` restituisce il `WaterBody`. `Level` legge e imposta il livello in coordinate mondo; `Settings` cambia forma, onde e colori e convalida i valori. `Contains(x, z)` dice se il punto è dentro la forma e `GetHeight(x, z)` restituisce l'altezza della superficie con onde e increspature, oppure `float.NaN` fuori dalla forma. In Realistic l'altezza valuta sulla CPU fino a 96 modi dominanti della cascata da 250 metri, con lo stesso seme della GPU: è una stima delle onde lunghe senza readback, adatta alla galleggiabilità.
- Le increspature avanzano a 120 Hz in compute su una griglia 128 × 128 con smorzamento e due buffer, che copre la forma (o il quadrato `Size` attorno al nodo per `Infinite`). Nascono in quattro modi:
  - da script, con `App.SplashWater(posizione, raggio, forza)` o `WaterBody.Splash`. Il raggio è in unità mondo e la forza è un incremento di velocità verticale in unità mondo/s;
  - dal componente `Ripple` del nodo, a intervalli, sull'acqua sotto il nodo oppure sul nodo indicato da `WaterNode`;
  - dalla pioggia di `Scene.Weather`, sull'acqua `Still` e `Flow` con `RainRipples` attivo: circa sei gocce al secondo per metro quadro a pioggia piena (al massimo 150 al secondo per acqua). Una goccia sotto una mesh, verificata con un raggio verso l'alto, non cade;
  - dai corpi fisici dinamici il cui centro attraversa la superficie scendendo, con raggio dal collider e forza dalla velocità di caduta.
- Per gli schizzi, assegna a `WaterBody.SplashEmitter` un emettitore registrato in `Scene.Emitters`. Le increspature con forza almeno pari a `SplashThreshold` emettono un gruppo di gocce.

```csharp
public sealed class FillingPuddle : Behaviour
{
    private WaterBody _water = null!;

    public override void Start()
    {
        Node.Components = (Node.Components ?? new()) with
        {
            Water = new WaterSettings { Shape = WaterShape.Circle, Size = new(2, 2), Waves = WaterWaves.Still },
        };
        _water = App.GetWater(Node)!;
    }

    public override void Update(Time time)
    {
        _water.Level = MathF.Min(_water.Level + time.Delta * 0.01f, 0.05f);
        if (time.Total % 1 < time.Delta) App.SplashWater(Node.WorldMatrix.Translation, 0.2f, 1.5f);
    }
}
```

Per una pozzanghera usa un cerchio o una mesh più larghi della conca: il terreno nasconde l'acqua fuori dalla conca, `ShoreBlend` di circa 1 cm sfuma la riva e `WetShore` di 2–3 cm lascia l'anello bagnato. Uno script che alza `Level` mentre piove riempie la pozzanghera e la riva si sposta da sola; `water-shapes` ne mostra un esempio, con il tasto `M` che cambia `ScreenReflections` da script.

Il formato di scena 4 ha introdotto il componente. Le scene in formato 3 con `ocean` o `river` si convertono con `dotnet run tools/migrate-water.cs -- <cartella> [...]`: l'oceano diventa un nodo "Ocean" con acqua `Infinite` e onde `Ocean`, ogni `river` diventa acqua `Mesh` con onde `Flow` e il `riverNode` di un `Ripple` diventa `waterNode`. Il comando si può ripetere senza effetti.

## Fisica (PhysX)

`src/Vultured/Physics` simula corpi rigidi con NVIDIA PhysX 5 tramite il binding [MagicPhysX](https://github.com/Cysharp/MagicPhysX). Il pacchetto NuGet contiene solo la parte gestita, quindi la libreria nativa si compila una volta per macchina:

```powershell
pwsh tools/build-physx.ps1
```

Servono Git, [Rust](https://rustup.rs) (`cargo`) e gli strumenti C++ di Visual Studio. Lo script clona MagicPhysX 1.0.0 in `%LOCALAPPDATA%\Vultured\deps`, lo compila con `cargo build --release` (circa un minuto la prima volta, scarica la crate `physx-sys` con i sorgenti di PhysX) e copia `libmagicphysx.dll` in `src/Vultured/native/win-x64/`, cartella ignorata da git. Si può rilanciare senza danni. Ricompilando il progetto la DLL finisce in `runtimes/win-x64/native/` di ogni applicazione che usa `Vultured`. Senza DLL la build riesce lo stesso, i test di fisica vengono saltati e `new PhysicsWorld()` lancia `PhysicsUnavailableException` con le istruzioni.

- `PhysicsWorld` crea fondazione, scena e dispatcher, e li rilascia tutti in `Dispose`. Corpi statici e dinamici (`CreateStatic`, `CreateDynamic`) con forme `ColliderShape`: box, sfera, capsula lungo Y come `MeshData.Capsule`, convesse (cilindro e cono si cuociono da `MeshData`), e un campo di altezze (`CreateHeightfield`) pensato per il terreno. `PhysicsMaterial` imposta attrito statico e dinamico e restituzione; `Raycast` restituisce corpo, punto e normale.
- `Advance(deltaSeconds)` esegue passi fissi da 1/60 s con un accumulatore (`FixedTimestep`). `Alpha` è la frazione del passo successivo già trascorsa e serve a interpolare le pose.
- Integrazione ECS: il componente `RigidBody` lega un'entità a un `PhysicsBody`, e `PhysicsSyncSystem` scrive posizione e rotazione interpolate nel `SceneNode`, lasciando la scala com'è. Si esegue ogni frame dopo `Advance`.
- Nel Sandbox: una pila di scatole, sfere, capsule e un cilindro cade sul pavimento (scena `physics`); `F` lancia una sfera dalla camera. Esempio in `samples/Sandbox/Scenes/PhysicsScene.cs`, con `PhysicsPlayground.cs` condiviso con il terreno.
- Terreno e personaggio: `CreateHeightfield(Heightfield)` crea il collider dal campo di altezze con la stessa origine, passo e orientamento della mesh (un test confronta i raggi PhysX con `Heightfield.GetHeight`; le altezze sono a 16 bit, circa 1,5 mm su 48 m). `CreateCharacter` restituisce un `CharacterController`, una capsula sul character controller di PhysX: `Move(velocitàDesiderata, dt)` usa solo la parte orizzontale, `Jump()` chiede un salto, mentre gravità, gradini (`StepOffset`) e pendenza massima (`SlopeLimitDegrees`, oltre la quale scivola) sono gestiti dentro. La classe non legge input, quindi tastiera o gamepad la pilotano allo stesso modo.
- `CharacterOptions` regola il controllo in aria (`AirAcceleration`, in m/s²), i tempi di salto (`CoyoteTime` dopo il distacco e `JumpBufferTime` prima dell'atterraggio, in secondi), `MaxFallSpeed` (m/s) e `GroundSnapDistance` (metri). Un contatto laterale può spingere corpi dinamici con massa inferiore a `PushMassLimit` (kg), con un impulso limitato da `PushForce` (N) e dal tempo del passo.
- `Crouch()` riduce la capsula a `CrouchingHeight` mantenendo fermi i piedi. `TryStand()` ripristina l'altezza in piedi se c'è spazio sopra il personaggio e restituisce `false` se un ostacolo impedisce di rialzarsi. `Height` e `IsCrouching` espongono lo stato corrente.
- Per una piattaforma mobile usa `CreateKinematic` e imposta posizione e rotazione con `SetKinematicTarget` prima del passo di fisica. Dopo `Advance`, `Move` applica al personaggio appoggiato la traslazione della piattaforma e lo spostamento dovuto alla rotazione attorno al suo perno.
- `ThirdPersonCameraRig` pilota una `Camera` con `Yaw` e `Pitch` in radianti e con `Distance` e `ShoulderOffset` in metri. Chiama `Update(camera, perno, dt, world)` dopo aver mosso il personaggio, usando come perno un punto sopra i piedi. Con `world` il rig esegue uno sweep con una sfera di raggio `CollisionRadius`, accorcia subito la distanza quando incontra un ostacolo e la ripristina gradualmente. Passa `ignoredBody` se il bersaglio è un corpo rigido da escludere dallo sweep. `FollowRate` e `ReturnRate` regolano lo smorzamento dell'inseguimento e del ritorno. `Reset()` azzera lo storico dopo un teletrasporto.
- Nella scena `terrain`: `F` lancia sfere che rotolano giù per le colline, `C` passa dalla camera libera al personaggio in prima persona (WASD, Maiusc per correre, Spazio per saltare, tasto destro del mouse per guardare). `--walk-test` esegue una camminata con salti scriptata e registra la distanza dal suolo (`walk-test PASS/FAIL`). Piante ed erba non hanno collisione. Codice in `samples/Sandbox/Scenes/TerrainScene.Walk.cs`.
- Giunti: `CreateFixedJoint`, `CreateRevoluteJoint` (limiti e motore), `CreatePrismaticJoint` (limiti), `CreateSphericalJoint` (cono), `CreateDistanceJoint` (minimo, massimo, molla) e `CreateD6Joint` (ogni asse `Locked`, `Limited` o `Free`, con limiti e drive). Si danno due corpi, o un corpo e `null` per il mondo, e i punti di attacco come `JointFrames`; `JointFrames.FromWorld(a, b, punto, asse)` li ricava da un punto del mondo e dall'asse del giunto (l'asse X del frame). `SetBreakLimits(forza, coppia)` rompe il giunto sopra la soglia: `IsBroken`, l'evento `Broken` e `PhysicsWorld.JointBroken` scattano dentro `Advance`. `CollideConnected` abilita le collisioni tra i due corpi. I giunti appartengono al mondo: `Destroy()` li libera, distruggere un corpo distrugge i suoi giunti, e `Dispose` libera il resto prima della scena. I corpi con un giunto usano 16 passate del solver invece di 4, altrimenti i limiti cedono sugli urti forti.
- Collider modificabili a runtime: `PhysicsBody.Colliders` elenca i `PhysicsCollider`; su ognuno si cambiano `Shape` (stessa categoria: modifica sul posto, altra categoria: la forma nativa viene sostituita, il corpo resta), `Offset`, `OffsetRotation`, `Material` e `IsTrigger`. `AddCollider` aggiunge forme (anche composte). `PhysicsBody` offre `IsKinematic` (con `SetKinematicTarget`), `Mass` e `Density`: massa e inerzia si ricalcolano da sole dopo ogni modifica, a densità costante o a massa fissata. I `PhysicsMaterial` sono condivisi e hanno proprietà modificabili.
- Trigger: un collider con `IsTrigger` non blocca e non ha massa; `PhysicsWorld.TriggerEntered` e `TriggerExited` scattano da `Advance` con un `TriggerEvent` (serve almeno un corpo dinamico o cinematico che entri nel volume).
- Strumenti per l'editor: `PhysicsInspector.DrawBody`, `DrawCollider` e `DrawJoint` disegnano in ImGui pannelli modificabili (forma, dimensioni, offset, materiale, massa, cinematico, limiti e motori) dentro una finestra aperta dal chiamante. `PhysicsDebugDraw.AddWorld`, `AddBody`, `AddCollider` e `AddJoint` riempiono una lista di `DebugLine` (segmenti nel mondo) per i contorni dei collider e i frame dei giunti; il renderer li disegna tramite DebugDraw.
- `ColliderGizmo` riceve camera, dimensione del framebuffer, forma e posa nel mondo. Passa a `Pick` un raggio da `Camera.ScreenPointToRay`. `BeginDrag` blocca il riferimento iniziale e `TryDelta` restituisce metri o radianti. Usa `LocalTranslation`, `Resize` o `LocalRotation` per aggiornare il `PhysicsCollider` tra due passi di simulazione. `RaycastHit.Collider` identifica la forma colpita anche nei corpi composti. `Draw` usa `DebugDraw.OverlayLine` nel pass esistente, con il timing GPU **Debug overlay**.
- In Vultured Editor aggiungi **Physics body** e imposta **Shape** su Box, Sphere, Capsule o ConvexMesh. **Collider gizmo** disegna le maniglie sul nodo selezionato. **Collider tool** sceglie lo spostamento dell'offset, il ridimensionamento o la rotazione locale. Ogni trascinamento produce una voce di undo. L'inspector salva `offset` in unità locali del nodo e `offsetRotation` come quaternione, che il campo mostra in gradi. Per le mesh convesse, il contorno mostra gli spigoli dell'inviluppo cotto. Se PhysX non è disponibile, mostra gli spigoli della mesh sorgente.
- Il ridimensionamento cambia un semiasse del box, il raggio della sfera o uno dei due parametri della capsula. L'altezza salvata della capsula include le calotte. La maniglia dell'altezza modifica la distanza tra il centro della capsula e il centro di una calotta. A zero, PhysX usa una sfera.
- PhysX è BSD-3-Clause: chi distribuisce la DLL deve includere `licenses/PhysX-LICENSE.md` e `licenses/MagicPhysX-LICENSE.md`.

### Veicoli

`src/Vultured/Physics/Vehicles` simula auto a quattro ruote sul `PhysicsWorld`. Il binding MagicPhysX non espone PhysX Vehicle2, quindi il backend predefinito, `VehicleBackend.Raycast`, è scritto in C# sopra le query di PhysX; `VehicleBackend.PhysX` usa invece Vehicle2 tramite uno shim nativo. Entrambi leggono la stessa descrizione e offrono la stessa API.

- `VehicleDescription` raccoglie i dati: `Chassis` (massa, dimensioni, baricentro, area aerodinamica), una `WheelDescription` per ruota (attacco nel telaio, asse, raggio, molla, smorzatori in compressione ed estensione, corsa, `TyreDescription`), `Engine` (curva di coppia, minimo, limitatore, freno motore), `Gearbox` (rapporti, retromarcia, rapporto finale, tempo di cambiata, soglie del cambio automatico), `Clutch`, `Differential` (trazione anteriore, posteriore o integrale; aperto, autobloccante o bloccato), `Steering` (angolo massimo, riduzione con la velocità, Ackermann), `Brakes` (coppia, ripartizione, freno a mano) e le barre antirollio. `VehicleDescription.Sedan(layout)` è una berlina da 1350 kg e 330 N·m. Lo spazio del telaio ha l'origine a terra sotto l'auto, +Y in alto, avanti −Z e destra +X.
- `new Vehicle(world, descrizione, posizione, rotazione, backend)` crea il corpo del telaio e si aggancia ai passi fissi del mondo. Ogni valore della `Description` si può cambiare a runtime e vale dal passo successivo. Comandi: `Throttle`, `Brake`, `Handbrake`, `ClutchPedal` in 0..1, `Steering` in −1..1, `SetGear`, `ShiftUp`, `ShiftDown`. Stato: `SpeedKmh`, `ForwardSpeed`, `EngineRpm`, `Gear` (−1 retromarcia, 0 folle), `IsShifting` e `WheelStates` (carico, compressione, slittamento, forze, superficie). `GetWheelWorldPose(i, world.Alpha, out posizione, out rotazione)` dà la posa interpolata della ruota per il disegno. `Reset(posizione, rotazione)` riporta l'auto ferma.
- Backend Raycast: ogni ruota esegue uno sphere cast lungo la sospensione. Molla e smorzatore danno il carico, applicato lungo la normale del contatto; le barre antirollio spostano carico tra le ruote dello stesso asse. Lo pneumatico usa la magic formula di Pacejka con slittamento combinato a ellisse di attrito. La rotazione delle ruote si integra in 4 sottopassi, la frizione si innesta in base ai giri e il differenziale autobloccante ripartisce la coppia. Sotto `TyreDescription.LowSpeed` l'auto ferma con il freno resta immobile anche in pendenza.
- `TyreSurfaceTable` associa un `PhysicsMaterial` a una `TyreSurface` (aderenza e resistenza al rotolamento): `Asphalt`, `Grass`, `Gravel`, `Ice`. Ogni `Vehicle` ha la sua tabella in `Surfaces`, ma più auto possono condividerne una.
- Con `VehicleBackend.PhysX`, la stessa `VehicleDescription` guida un'auto PhysX Vehicle2 (trazione a motore). `tools/build-physx.ps1` compila nella DLL anche Vehicle2 e lo shim C `engine_vehicle_*` (`tools/physx-patches`), quindi una DLL compilata prima va ricompilata; senza quegli export `Vehicle.IsPhysXBackendAvailable` è `false` e il costruttore lancia `PhysicsUnavailableException`. La descrizione si rimappa a ogni passo e si inviano solo i valori cambiati, quindi tutto si modifica a runtime. Limiti della mappatura: lo pneumatico è il modello Michigan di Vehicle2, tarato perché il picco cada a `PeakSlipRatio` e `PeakSlipAngleDegrees` e la tenuta in slittamento valga quella di `LongitudinalShape`, ma senza `Curvature`, `LateralShape` e `LowSpeed`; a bassa velocità la rigidezza longitudinale viene ridotta perché la ruota resti stabile. La frizione è viscosa e limitata a `Clutch.MaxTorque`, il rendimento del cambio riduce la coppia del motore, la curva si ricampiona a 8 punti e il `Preload` del differenziale autobloccante non ha equivalente. Sterzo con Ackermann, riduzione con la velocità, ripartizione dei freni e resistenza aerodinamica si calcolano in C#.
- Input e camera: `VehicleControls.Read(tastiera, gamepad, ref latch)` legge WASD o frecce, Spazio, `Q`/`E`, oppure grilletti, levetta sinistra, `A` e dorsali; `ApplyTo(vehicle)` mette la retromarcia quando si frena da fermi e torna in prima quando si accelera. `VehicleCameraRig` insegue l'auto con un `ThirdPersonCameraRig` e allarga il campo visivo con la velocità.
- Aspetto e suono: `VehicleVisual` aggiunge sotto un nodo carrozzeria e abitacolo procedurali e ruote che seguono sospensione, sterzo e rotazione. `SkidMarks` disegna le frenate come una mesh dinamica a nastro quando una ruota slitta. `VehicleEngineSound` riproduce un tono sintetizzato (`ToneSynth.EngineLoop`) con intonazione e volume legati a giri e acceleratore.
- Componente e script: in Vultured Editor il componente **Vehicle** (`VehicleSettings`) su un nodo senza altri componenti di fisica e senza scala sceglie backend, massa, trazione, motore, cambio, geometria, sospensioni, aderenza, freni e colore; può guidare l'auto da tastiera, seguirla con la camera e suonare il motore senza script. Gli script ottengono l'auto con `App.GetVehicle(node)`. Esempio in `src/Vultured/Physics/Vehicles/VehicleController.cs`: guida, camera, HUD e cambio di trazione e aderenza a runtime.
- Nel Sandbox la scena `vehicles` mette insieme pista, superfici, auto parcheggiate di entrambi i backend, casse, HUD su Canvas2D e la sezione **Vehicle** di ImGui per aderenza, coppia e trazione. Codice in `samples/Sandbox/Scenes/VehiclesScene.cs`.

### Ragdoll

`RagdollHumanoid.Create(colore)` genera sulla CPU il modello skinnato con 12 ossa e due clip cicliche, `Idle` e `Walk`. Dopo `Model.Create`, passa `model.GetSkinPose(0)` a `RagdollBuilder.Build(world, skin, descrizione, model.Root.WorldMatrix)`. Puoi usare `RagdollHumanoid.Description` o descrivere uno scheletro con un'unica gerarchia di ossa mappate. I nomi si riferiscono alla palette della skin. Ogni voce specifica capsula (asse Y locale, lunghezza totale), offset e rotazione rispetto all'osso, e massa in kg. I giunti D6 usano un asse di twist in coordinate dell'osso e limiti di twist e swing in radianti. L'opzione `Hinge` blocca lo swing. Il giunto sferico limita lo swing con un cono ellittico e lascia libero il twist. PhysX esclude le collisioni fra i corpi collegati dallo stesso giunto. I frame delle ossa pilotate e la trasformazione della radice devono essere rigidi, con scala unitaria.

- Chiama `rig.SetAnimation(clip, secondi, model.Root.WorldMatrix, dt)` prima di `world.Advance(dt)` e `rig.UpdateSkin()` dopo. In `Animated` i corpi sono cinematici e lo scheletro segue la clip. `EnterRagdoll()` rende dinamici i corpi, che pilotano le ossa con le pose interpolate di PhysX. Le ossa prive di collider continuano a seguire la loro gerarchia.
- `EnterPowered(new RagdollDrive(...))` usa i drive D6 per inseguire la rotazione relativa dei frame animati. Le ossa con `KinematicWhenPowered` continuano a seguire direttamente la clip. I giunti sferici restano passivi.
- `BeginRecovery(durata)` cattura la posa fisica e interpola le trasformazioni locali fino alla posa animata. Durante il recupero i corpi sono cinematici. Il chiamante sceglie la clip e la posizione finale della radice. Il Sandbox riparte dalla posizione orizzontale del bacino.
- `ImpactThreshold` imposta la soglia d'impulso in N·s per il passaggio automatico da `Animated` a `Ragdoll`. `AcceptImpactFrom` può limitare i corpi che attivano il passaggio. Per usare i contatti anche al di fuori del ragdoll, abilita `PhysicsBody.ReportContactImpulses` e leggi `PhysicsWorld.ContactImpulse` dopo ogni passo fisso. Libera il ragdoll prima del mondo fisico.
- In Vultured Editor, aggiungi il componente **Humanoid ragdoll** a un nodo per scegliere colore, clip, modalità iniziale, soglia e guadagni dei drive. In Play il componente crea mesh e corpi. Gli script possono recuperare il rig con `App.GetRagdoll(node)`.
- Nel Sandbox, la sezione **Ragdoll** di ImGui mostra corpi, giunti e attivazioni per impatto. **Timings (ms)** riporta aggiornamento CPU e tempo del pass di skinning esistente.

### Soft body e stoffe

`Vultured.Physics.Soft` simula stoffe e solidi deformabili su CPU con XPBD. Ogni passo esegue dieci sottopassi per impostazione predefinita, con una proiezione per vincolo a ogni sottopasso. Regola `SoftWorld.Substeps` per bilanciare costo e convergenza dei vincoli.

- `Cloth.Create` genera una griglia triangolata con vincoli di allungamento e di piegatura. `Pin` fissa una particella nel mondo, `PinToBody` la fa seguire alla posizione e alla rotazione di un `PhysicsBody`, e `Unpin` la libera. `SoftWorld.Wind` imposta la velocità dell'aria in m/s. La resistenza e la portanza agiscono su ogni triangolo.
- `SoftBody.Create` applica vincoli di lunghezza e volume ai tetraedri di `TetMesh.Box`, `TetMesh.Sphere` o di una mesh tetraedrica propria. La superficie segue i tetraedri tramite coordinate baricentriche. Per una sfera liscia, passa `MeshData.Sphere` come mesh visiva.
- Aggiungi gli oggetti con `soft.Add`. Con `new SoftWorld(physics)`, chiama `physics.Advance(deltaSeconds)` una volta per frame. Il solver XPBD segue ogni passo fisso di PhysX. Le particelle collidono con le forme rigide, incluse box, sfere, capsule, convesse e campi di altezze. I contatti possono dare impulsi ai corpi dinamici. I pin sul corpo agiscono in una sola direzione.
- In un `SoftWorld` autonomo, chiama `soft.Advance(deltaSeconds)` oppure usa `soft.Step(dt)` con un intervallo fisso. `SoftWorldOptions.GroundHeight` aggiunge un piano orizzontale utilizzabile anche senza PhysX. Il solver usa contatti discreti fra particelle e forme rigide. Non gestisce autocollisioni o collisioni fra deformabili.
- Crea un `SoftMesh` per ogni oggetto da disegnare, assegna `SoftMesh.Mesh` a un nodo con trasformazione identità e chiama `Update(soft.Alpha)` dopo la simulazione di ogni frame. Le posizioni sono in coordinate mondo. La stoffa ha facce con normali opposte sui due lati. Per altre deformazioni, usa una mesh modificabile (vedi [Mesh create e modificate da script](#mesh-create-e-modificate-da-script)): `SetVertices` sostituisce i vertici e aggiorna i limiti usati per il culling.

I test `SoftBenchmarks` misurano il passo CPU di una stoffa 64×64 con vento e di un cubo di 2.058 tetraedri su un piano. Ogni test esegue 60 passi di riscaldamento e misura 300 passi da 1/60 s. Il tempo include il solver e gli eventuali contatti col piano. Il rendering e PhysX restano fuori dalla misura.

```powershell
dotnet test Vultured.slnx -c Release --filter FullyQualifiedName~SoftBenchmarks --logger "console;verbosity=detailed"
```

## Query di gioco: camera, raycast, overlap, DebugDraw

**Spazi di coordinate.** Le conversioni di `Camera` lavorano in *pixel del framebuffer* con l'origine in alto a sinistra e Y verso il basso, e vogliono la dimensione del framebuffer (`screenSize`), non quella della finestra: con scala dei contenuti diversa da 1 (`Canvas2D.Scale`) le due differiscono. Il mouse arriva in unità finestra, quindi si converte con `Camera.WindowToFramebuffer(punto, dimensioneFinestra, dimensioneFramebuffer)`. I punti *viewport* sono 0..1 sul rettangolo `Camera.Viewport` della camera (anch'esso con origine in alto a sinistra, default 0,0,1,1), quindi (0,5, 0,5) è sempre il centro di ciò che quella camera disegna. Con due camere affiancate basta `Viewport = new(0, 0, 0.5f, 1)` e `new(0.5f, 0, 0.5f, 1)`: tutte le conversioni e `AspectRatio(screenSize)` ne tengono conto, e `ContainsScreenPoint` dice quale camera sta sotto il mouse. Per disegnare nel sotto-rettangolo, imposta anche il rettangolo del `View` registrato in `Scene.Views`.

- `Camera`: `ScreenPointToRay`, `ViewportPointToRay` (origine sul piano vicino, direzione unitaria), `ScreenToWorldPoint(pixel, distanza, screenSize)` (distanza misurata lungo `Forward`), `ScreenPointToPlane`, `WorldToScreenPoint` e `WorldToViewportPoint` (restituiscono `ProjectedPoint`: posizione, profondità 0..1 e `ViewDistance`; `Behind` è vero dietro la camera e allora la posizione non va usata), `ScreenToViewport`/`ViewportToScreen`, `GetFrustumCorners`, `FrustumHeightAt`, `GetFrustum`. `Projection = ProjectionMode.Orthographic` con `OrthographicSize` (metà altezza) dà una proiezione parallela.
- Geometria (`src/Vultured/Geometry`): `Ray` (`Intersects` con `Plane`, `BoundingSphere`, `Aabb` e triangolo, Möller-Trumbore), `Aabb` (`Encapsulate`, `Transform`, `Intersects`, `ClosestPoint`), `Geometry` (punto più vicino su segmento, triangolo, tra due segmenti, coordinate baricentriche), `Frustum.Contains` e `Frustum.Intersects(Aabb)`.
- Raycast senza fisica: `scene.Raycast(ray, out SceneHit hit, maxDistance, precision, cullBackFaces)` e `RaycastAll` (ordinato). `RaycastPrecision` sceglie sfera di bounds, box o triangoli; con i triangoli il risultato contiene nodo, distanza, punto, normale interpolata e piatta, indice del triangolo, baricentriche e UV (per dipingere sulle texture). Servono i dati CPU: `Mesh.Create` conserva il `MeshData` in `Mesh.Source`, mentre le mesh costruite da span restano al livello box. La `MeshBvh` (SAH a bin) si costruisce al primo uso per ogni `MeshData` e si rifà da sola se cambia il numero di vertici o indici; dopo aver spostato vertici senza cambiarne il numero, `MeshBvh.Invalidate(data)`. Nodi invisibili e i loro figli sono saltati, come nel renderer.
- Query fisiche (`PhysicsWorld.Queries.cs`): `Raycast(Ray, ...)`, `RaycastAny`, `RaycastAll`, `SphereCast`, `CapsuleCast`, `BoxCast` (con le varianti `...All`), `OverlapSphere`/`OverlapBox`/`OverlapCapsule` su una `List<PhysicsBody>`, `CheckSphere`/`CheckBox`/`CheckCapsule`, `ClosestPoint(body, punto, out chiuso, out distanza)`. Ogni query accetta un `QueryFilter` (maschera di layer, `IncludeTriggers`, corpo da ignorare). `PhysicsBody.Layer` (0..31, scritto nel `PxFilterData` delle forme) e `PhysicsBody.IsTrigger` si impostano dopo la creazione; un trigger non collide ma le query lo trovano se richiesto. I controller del personaggio non hanno un `PhysicsBody` e non compaiono nei risultati. Gli sweep partiti da dentro un corpo danno distanza 0 e normale nulla.
- `DebugDraw` (`Line`, `Ray`, `Point`, `Circle`, `Sphere`, `Box`, `Capsule`, `Axes`, `Frustum`): linee disegnate dopo la geometria opaca e dopo particelle, con depth test, colore (`DebugColors`) e durata in secondi (0 = un solo frame). Un buffer di vertici mappato per ogni frame in flight, al massimo 65536 linee per frame; `DebugDraw.Enabled = false` le spegne.
## Decal

Nel renderer Vulkan, aggiungi **Decal projector** nell'inspector di un nodo. Ruota il nodo in modo che l'asse locale +Z punti verso la normale della superficie. Il gizmo mostra il box centrato sul nodo e l'asse di proiezione. `Size` imposta larghezza, altezza e profondità locali. Il box segue anche la scala e la rotazione della gerarchia.

- `AlbedoTexture` usa il colore sRGB e l'alpha della texture. `Tint` moltiplica entrambi, `Blend` controlla il peso comune e `AlbedoWeight` regola il solo colore. Usa 0 per lasciare il colore della superficie e applicare gli altri canali.
- `NormalTexture` accetta una normal map lineare. `NormalStrength` ne regola il rilievo. `Roughness` e `Metallic` accettano valori da 0 a 1. Usa -1 per mantenere il valore della superficie.
- I decal con `SortOrder` più alto si applicano dopo quelli con ordine più basso. A parità di ordine si segue la gerarchia della scena, poi l'ordine di spawn.
- `ReceiveMask` deve avere almeno un bit in comune con `Node.LayerMask` della mesh ricevente. Per escludere un personaggio, assegna alle sue mesh un layer fuori dalla maschera. Mesh opache, mesh con ritaglio alpha e terreno possono ricevere decal.
- `AngleStart` e `AngleEnd` definiscono la sfumatura in gradi rispetto alla normale del box. `FadeStart` e `FadeEnd` definiscono la sfumatura rispetto alla distanza dalla camera in metri. Con `FadeEnd = 0` disattivi la sfumatura per distanza.

Da un `Behaviour`, modifica `Node.Components.Decal` per un proiettore persistente. Le chiavi delle texture si salvano nella scena. Assegna `Node.DecalMaterial` per usare texture già caricate a runtime. Per un impatto temporaneo usa la posizione e la normale restituite da un raycast.

```csharp
if (Scene.Raycast(ray, out var hit, precision: RaycastPrecision.Triangles))
{
    var mark = App.Decals.Spawn(material, hit.Point, hit.FaceNormal,
        new Vector3(0.35f, 0.35f, 0.15f), lifetime: 20,
        new DecalSettings { ReceiveMask = hit.Node.LayerMask, SortOrder = 10 });
}
```

`material` è un `DecalMaterial` con texture albedo e normale facoltative. Tieni in vita le texture finché il decal le usa. Usa `TryGet` e `Set` per leggere o aggiornare un impatto, `Remove` per rimuoverlo e `Clear` per svuotare il pool. `Scene.Decals` espone lo stesso pool. La durata è in secondi di simulazione. `float.PositiveInfinity` lascia l'impatto nel pool fino alla rimozione o all'espulsione.

In **Scene → Decals** puoi attivare la proiezione e impostare il budget dei decal temporanei. Da script usa `Scene.DecalsEnabled` e `Scene.Decals.Budget`. Al limite, il pool espelle il più vecchio. Il renderer raccoglie fino a 1024 volumi visibili per vista e usa due texture array da 128 layer e 128×128 texel, una per tipo di mappa. Applica la proiezione per tile dello schermo dopo la rasterizzazione e prima dell'illuminazione in `surface_lighting.glsl`. La sezione **Decals** delle statistiche mostra i volumi visibili e i tempi CPU e GPU disponibili. **Opaque with decals** misura l'intero pass opaco.

```powershell
pwsh tools/render-test.ps1 -Scene decals
& tools/perf.ps1 -Scene decals -Frames 600 -Width 1920 -Height 1080 -ExtraArgs @('--decal-stress')
& tools/perf.ps1 -Scene decals -Frames 600 -Width 1920 -Height 1080 -ExtraArgs @('--decal-stress','--no-decals')
```

Il test immagine usa un input in-process per creare un impatto e controlla che il renderer conti cinque decal. Per la misura GPU, confronta **Opaque with decals** con **Opaque**. La modalità `--decal-stress` prepara 100 volumi nella vista.

## Proiettori

In Vultured Editor, aggiungi **Projector light** a un nodo. Orienta l'asse locale −Z verso la superficie. L'asse +Y corrisponde al bordo alto dell'immagine. Seleziona il nodo per vedere il frustum nella viewport.

- `Image` accetta la chiave di una texture di colore sRGB. `Aspect = 0` usa il rapporto larghezza/altezza della sorgente. Un valore positivo imposta il rapporto del frustum.
- `FieldOfView` indica l'angolo verticale in gradi. `Near` e `Far` indicano le distanze dei piani in metri. Con `Projection = ProjectionMode.Orthographic`, `OrthographicSize` imposta la metà dell'altezza in metri.
- `Color` moltiplica l'immagine in RGB lineare. `Intensity` indica l'intensità luminosa in candela per la prospettiva e l'illuminamento in lux per la proiezione ortografica. In prospettiva si applica la legge dell'inverso del quadrato. In entrambi i modi l'intensità sfuma a zero sul piano lontano.
- `EdgeSoftness` indica la larghezza della sfumatura ai bordi in UV. `Vignette` regola la perdita di luce dal centro agli angoli da 0 a 1.
- `ReceiveMask` deve avere almeno un bit in comune con `Node.LayerMask` della mesh che riceve la proiezione. Le ombre considerano gli ostacoli opachi e con ritaglio alpha nei layer visibili dalla vista. `VolumetricBeam` aggiunge il fascio quando la nebbia volumetrica è attiva. Il fascio usa il colore proiettato e la stessa mappa d'ombra.

Per riprodurre un video in Play, aggiungi **Video player** allo stesso nodo e imposta **File**, **Loop**, **Autoplay** e **Volume**. Il primo fotogramma disponibile sostituisce l'immagine. Usa `App.GetVideo(node)` per recuperare il player di un video configurato nell'editor.

Da un `Behaviour`, crea e modifica il proiettore tramite la scena e il nodo.

```csharp
var node = Scene.CreateProjector("Cinema", new ProjectorSettings
{
	Image = "Cinema/still.png", FieldOfView = 30, Intensity = 500, VolumetricBeam = true,
});
node.Transform.Position = new Vector3(0, 3, 5);
node.Projector = node.Projector! with { FieldOfView = 35, Intensity = 450 };

var video = App.Videos.Open(App.AssetPath("Cinema/clip.avi"));
node.ProjectorVideo = video;
video.Play();
```

Assegna `Node.ProjectorImage` per scambiare la texture a runtime. Chiama `Pause`, `Seek` e `Play` sul player per controllare la riproduzione. Assegna `null` a `Node.ProjectorVideo` per tornare all'immagine. Assegna `null` a `Node.Projector` per rimuovere il componente. Rimuovi i player aperti dallo script con `App.Videos.Remove` quando hai terminato di usarli.

Il renderer Vulkan usa fino a quattro proiettori visibili per vista in ordine di scena. Ogni mappa d'ombra usa uno strato da 512×512 texel. Il pannello **Projectors** mostra il conteggio e i tempi CPU e GPU disponibili. La misura del pass opaco comprende anche lo shading delle superfici. Il riferimento del Sandbox usa l'immagine statica e un cambio di ottica da `Behaviour`.

```powershell
pwsh tools/render-test.ps1 -Scene projectors
& tools/perf.ps1 -Scene projectors -Frames 600 -Width 1920 -Height 1080 -ExtraArgs @('--deterministic')
& tools/perf.ps1 -Scene projectors -Frames 600 -Width 1920 -Height 1080 -ExtraArgs @('--deterministic','--no-projectors')
```

## Spline e animazione

`src/Vultured/Splines` e `src/Vultured/Animation` producono dati sulla CPU. I test unitari verificano mesh, vertici dei nastri e valori delle curve.

- `Spline` ha punti di controllo (`SplinePoint`: posizione, rollio in radianti, scala, maniglie di Bézier) e tre tipi: `Linear`, `CatmullRom` (centripeto, passa per i punti senza cuspidi) e `Bezier`, aperta o chiusa. Il parametro `u` va da 0 a `SegmentCount`; `GetPosition`, `GetDerivative`, `GetSecondDerivative` e `GetTangent` sono esatti per segmento. Una tabella di lunghezze d'arco (32 campioni per segmento, integrata con Gauss-Legendre) dà `Length`, `DistanceToParameter` e `ParameterToDistance`, e quindi il campionamento a velocità costante. `GetFrame`/`GetFrameAtDistance` restituiscono un `SplineFrame` (posizione, tangente, su, destra, scala) su frame a torsione minima, con il rollio dei punti applicato; su una curva piana il su resta +Y, e su una curva chiusa la torsione residua è distribuita lungo il giro. `Project` trova il punto più vicino. Aggiungere, inserire, togliere o spostare un punto (`AddPoint`, `InsertPoint`, `RemovePoint`, `MovePoint`, o cambiare `Type` e `Closed`) invalida le tabelle, che si ricostruiscono alla prima richiesta; `Version` cambia a ogni modifica. `AutoSmoothHandles()` calcola maniglie morbide per le Bézier.
- `SplineFollower` muove un `Node` a velocità costante (m/s) con `Update(Time)`: `Once`, `Loop` o `PingPong`, orientamento secondo la tangente, scostamento nel frame (destra, su, avanti) e `ApplyTo(Camera)` per le camere. Il nodo bersaglio si assume figlio della radice.
- `SplineExtruder.Extrude` fa scorrere un `ExtrusionProfile` (sezione 2D: punti con posizione, normale e U; `Flat`, `Road` con cordoli, `Circle`, `FromPolyline`) lungo la spline e restituisce un `MeshData`: passo fisso o adattivo (angolo massimo tra sezioni), V continua in metri di curva (`MetersPerV`), tangenti con la stessa convenzione di `MeshData.ComputeTangents`, tappi opzionali (ear clipping), intervallo parziale e scala per punto. I profili aperti vanno elencati da sinistra a destra (la faccia guarda in su), quelli chiusi in senso orario. Per la collisione, `PhysicsWorld.CreateStaticMesh(mesh)` (o `ColliderShape.TriangleMesh` con `CreateStatic`) cuoce una mesh di triangoli statica; i raggi colpiscono solo il lato frontale dei triangoli, e un corpo dinamico non può usarla. Una strada più larga del raggio di curvatura si ripiega sul lato interno: tenere le curve più larghe di metà sezione.
- `SplineDeformer.Deform` ripete un modulo (per esempio un tratto di guardrail) lungo la spline e piega ogni vertice sul frame della curva: posizione = curva(s) + destra * v + su * w. `Fit = Stretch` usa un numero intero di moduli stirati per riempire la lunghezza, `Repeat` lascia il resto vuoto. Normali e tangenti si ricalcolano (oppure si ruotano quelle del modulo). Il modulo deve avere vertici a sufficienza lungo l'asse, perché i triangoli restano dritti.
- `Easing` ha 31 curve (`EaseType`: lineare e quad, cubic, quart, quint, sine, expo, circ, back, elastic, bounce, ciascuna In, Out e InOut), `Easing.CubicBezier(x1, y1, x2, y2)` e `Easing.Steps(n, posizione)` come in CSS. `Tween<T>` (`Tween.Float`, `Vector2`, `Vector3`, `Vector4`, `Quaternion` con slerp, `Color` come `Vector4` RGBA lineare) ha durata, ritardo, easing, ripetizioni (-1 per sempre), yoyo e callback `OnStart`/`OnUpdate`/`OnComplete`. `TweenSequence` (`Then`, `Wait`, `Call`) e `TweenGroup` (in parallelo) si annidano; `Advance` restituisce il tempo avanzato, quindi un frame lungo non perde tempo. `TweenManager.Update(Time)` li fa avanzare (`TimeScale`, `Kill`); `node.TweenPosition`, `TweenScale` e `TweenRotation` partono dal valore che il nodo ha all'inizio.
- `AnimationCurve` ha chiavi con valore, tangenti e interpolazione per chiave (`Constant`, `Linear`, `CubicHermite`), tangenti `Auto`, `Clamped` (non scavalcano), `Flat` o `Free`, `PreWrap`/`PostWrap` (`Clamp`, `Loop`, `PingPong`), `Evaluate` ed `EvaluateDerivative`. `AsEasing()` la rende un easing per i tween, e `TrailEmitter.WidthCurve` la usa per la larghezza.

### Scie a nastro

Aggiungi un `TrailEmitter` a `Scene.Trails` e chiama `Update(deltaSeconds, posizioneMondo)` ogni frame dopo aver mosso la sorgente. Chiama `Clear()` prima di teletrasportarla. `MinDistance` distanzia i campioni conservati. La punta segue l'ultima posizione anche tra due campioni. `MaxAge` limita la durata in secondi, `MaxPoints` il numero di campioni conservati e `MaxLength` la lunghezza della cronologia campionata.

- `Width` è la larghezza in metri. `WidthCurve` la moltiplica in base all'età normalizzata. `Color` usa un `ColorGradient` in RGBA lineare. L'età normalizzata va da 0 alla punta a 1 allo scadere di `MaxAge`.
- `Orientation = CameraFacing` orienta il nastro verso la camera della vista. Con `FixedUp`, `Up` imposta la normale in coordinate mondo. `CornerAngle` è la soglia del cambio di direzione in radianti. `CornerSubdivisions` inserisce fino a otto sezioni Catmull-Rom in ciascun segmento adiacente.
- `Texture` moltiplica il colore del nastro. Se vale `null`, il renderer usa il bianco. Conserva la texture finché la scia la usa. Le UV attraversano il nastro lungo U e crescono dalla punta alla coda lungo V. Con `MetersPerV > 0` la texture si ripete ogni `MetersPerV` metri. Con 0 copre l'intero nastro una volta.
- `Blend` accetta `Alpha` e `Additive`. I nastri alpha sono ordinati dal più lontano al più vicino usando la profondità di una sezione centrale. I nastri additivi seguono quelli alpha. Il renderer testa la profondità senza scriverla. `SoftnessDistance` sfuma il nastro presso le superfici opache, in metri. Imposta 0 per disattivare la sfumatura.

Il renderer carica una striscia di triangoli per scia in ciascuna vista sul layer predefinito. `Build(posizioneCamera)` espone `Vertices` e `Indices` per l'uso sulla CPU. In **Trails** trovi il numero di emettitori, vertici e draw. In **Timings (ms)** trovi la preparazione CPU e il draw GPU.

In Vultured Editor, aggiungi **Trail emitter** al nodo da seguire. **Width keys** imposta la curva della larghezza. **Start color** ed **End color** impostano gli estremi del gradiente. **Texture** accetta il percorso di un'immagine del progetto. La scena salva le impostazioni del componente e in Play raccoglie i campioni dalla posizione mondo del nodo.

## Licenze e crediti

- Il codice e la documentazione originali di Vultured sono distribuiti con [licenza MIT](LICENSE).
- [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md): pacchetti NuGet (anche transitivi), codice nativo incluso e asset, con licenze. Generato da `tools/update-notices.ps1`: va rilanciato dopo ogni modifica ai pacchetti, e `tools/update-notices.ps1 -Check` fallisce se il file non è aggiornato. Codice nativo e asset si dichiarano a mano in `tools/native-notices.md`.
- [CREDITS.md](CREDITS.md): autori, tecniche e articoli da cui sono tratti gli algoritmi.
