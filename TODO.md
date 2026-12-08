# Cosa manca al motore

Lista di lavoro, in ordine di esecuzione dentro ogni sezione. Le voci spuntate sono fatte e verificate: quelle di rendering a schermo con i validation layer attivi, le altre con i test.

## Fondamenta
- [x] Finestra, device Vulkan 1.3, swapchain, dynamic rendering
- [x] Validation layer e debug messenger nelle build Debug
- [x] Ridimensionamento, minimizzazione e ripristino della finestra
- [x] Buffer GPU con upload tramite staging
- [x] Mesh indicizzate, depth buffer, camera prospettica
- [x] Input da tastiera e mouse, camera libera
- [x] Classe `Application` con ciclo di gioco e tempo (delta limitato, tempo totale, FPS)
- [x] Log al posto di `Console.WriteLine`
- [x] Nomi di debug sugli oggetti Vulkan (`VK_EXT_debug_utils`) per leggere i messaggi e RenderDoc (Renderer, PostProcess e DebugUi non ancora nominati)
- [x] Coda di distruzione differita delle risorse (liberare quando la GPU ha finito di usarle)
- [x] Allocatore di memoria GPU (sotto-allocazione invece di una allocazione per risorsa)
- [x] Buffer uniformi mappati in modo permanente invece che a ogni frame

## Rendering
- [x] Vertici con normali e coordinate UV
- [x] Texture: caricamento da file, upload, sampler
- [x] Descriptor set: dati per frame e per materiale
- [x] Materiali
- [x] Luce direzionale e ambiente
- [x] Mipmap e filtro anisotropico
- [x] Antialiasing MSAA
- [x] Luci puntiformi, fino a 8 per scena
- [x] Materiali PBR (metallic-roughness), solo con fattori numerici
- [x] Texture metallic-roughness, occlusione ed emissione
- [x] Normal map e tangenti
- [x] Matrice delle normali corretta per scale non uniformi
- [x] Luci spot e più di 8 luci (clustered forward, fino a 1024)
- [x] Ombre della luce direzionale con shadow map e filtro PCF
- [x] Ombre a cascate (4), con aggancio ai texel
- [x] Sfumatura tra cascate e misura dello sfarfallio (`tools/shadow-shimmer-test.ps1`)
- [x] Ombre delle luci puntiformi
- [x] Light cookie (texture proiettata da spot e luci puntiformi)
- [x] Luci ad area (rettangolari, LTC)
- [x] Luci ad area con texture
- [x] Materiali avanzati: sheen (tessuti), clear coat (vernice, lacca), subsurface scattering per la pelle (separable SSS), anisotropia, trasmissione e spessore, iridescenza
- [x] Riproduzione video su texture (materiali 3D, schermi) e nella GUI con FFmpeg (build LGPL a linking dinamico, senza componenti GPL; multipiattaforma), upload a ogni frame senza stallo, audio sincronizzato tramite OpenAL, play/pausa/loop/seek
- [x] Rendering HDR su target intermedio, tone mapping ACES con esposizione
- [x] Cielo procedurale che illumina la scena da ogni direzione
- [x] Skybox da immagine HDR e illuminazione ambientale prefiltrata (IBL), anche dal cielo procedurale con nuvole
- [x] Trasparenze ordinate e alpha test
- [x] Ombre corrette per i materiali con alpha test
- [x] Frustum culling con sfere di contenimento, per la camera e per il sole
- [x] Instancing automatico (205 → 107 draw call nella Sandbox)
- [x] Bloom
- [x] FXAA e altri effetti di post-processing (FXAA, gradazione del colore, vignettatura, grana)
- [x] Pipeline cache su disco
- [x] `#include` tra shader e costruttore unico delle pipeline
- [x] Compilazione degli shader in build con cache degli SPIR-V (ShaderBake)
- [x] God rays (raggi di luce del sole in screen space)
- [x] Lens flare
- [x] Nuvole volumetriche
- [x] Nuvole: costo GPU misurato (1,1 ms nella scena di default, 3,2 ms nel terreno: `docs/PERFORMANCE.md`)
- [x] Texture dinamiche: disegnare su una texture a runtime (pennello sulla superficie tramite raycast e UV, render target, aggiornamento parziale)
- [x] Nuvole: costo alto (1,1 ms su 2,25 nella scena base, 3,2 su 5 nel terreno): un quarto dei pixel con ricostruzione temporale
- [x] Ambient occlusion in screen space (GTAO)
- [x] Riflessi in screen space (SSR) con ripiego su IBL
- [x] Ray tracing hardware (VK_KHR_ray_tracing_pipeline / ray query): ombre e riflessi
- [x] Illuminazione globale dinamica (probe DDGI aggiornati col ray tracing)
- [x] Più camere e più viste: split screen, viewport multipli, render di una seconda camera su texture (anteprima 3D dentro un menu, specchi, monitor)
- [x] Fiamme volumetriche con luce che tremola
- [x] Sistema di particelle (CPU, billboard istanziati, additive e alpha)
- [x] Particelle: soft particles, conteggio nella finestra ImGui

- [x] Tassellazione hardware con displacement map: fattori adattivi in base a distanza e dimensione a schermo, crack-free sui bordi, ombre e prepass coerenti, per materiale
- [x] Parallax mapping: parallax occlusion mapping con self-shadowing e profondità corretta, fallback a parallax semplice a distanza
- [x] Specchi piani (planar reflection): vista riflessa con clip plane obliquo, risoluzione e frequenza regolabili, rugosità e distorsione da normal map, budget di specchi per frame

- [x] Bug: le luci ad area (rect light) non sembrano funzionare a schermo; rifare la scena `area-lights` al buio, con le sole luci ad area come illuminazione. Lo shading LTC era corretto (stessa irradianza di una luce puntiforme equivalente); la scena di giorno le copriva col sole. Ora è notturna, con quattro luci ad area commutabili e pavimento a rugosità variabile
- [x] Bug: il motion blur sui singoli oggetti in movimento non sembra funzionare (solo quello di camera?). La scia scalava con la durata del fotogramma: a 165 Hz era lunga 60/165 di quella a 60 Hz. Ora `ShutterAngle` è riferito a 1/60 s e la scia non dipende dalla frequenza; riferimento `post-static` con camera ferma

- [x] Decal: proiezione di texture (albedo, normali, rugosità) su superfici esistenti tramite volumi box, per fori di proiettile, sporco, scritte e impronte. Decal deferred o clustered con ordinamento e maschera per layer, dissolvenza ad angoli radenti, pool con durata per i decal dinamici. Componente su nodo, gestibile da `Behaviour` e dall'editor, con scena demo.
- [x] Proiettori: luce che proietta un'immagine o un video (stile videoproiettore o gobo da palcoscenico) con ombre, cono e attenuazione, distinta dai light cookie già presenti. Componente su nodo, gestibile da `Behaviour` e dall'editor, con scena demo.

## Scena e contenuti
- [x] Grafo di scena con trasformazioni gerarchiche
- [x] Ordinamento delle draw call per materiale e mesh
- [x] Caricamento di modelli glTF 2.0 (geometria, colore di base, fattori PBR)
- [x] Primitive pronte: cubo, piano, sfera
- [x] Cilindro, cono, capsula
- [x] Cache delle matrici mondo
- [x] Gestore di asset con cache e conteggio dei riferimenti
- [x] Animazione scheletrica lato CPU (campionamento clip, matrici dei giunti)
- [x] Skinning su GPU
- [x] Salvataggio e caricamento di scene (JSON, mesh e materiali per chiave)

## Cielo, atmosfera e acqua
- [x] Cielo fisico: scattering atmosferico (Rayleigh, Mie, ozono), sole, alba e tramonto
- [x] Ciclo giorno-notte con stelle e luna, illuminazione e IBL che seguono l'ora
- [x] Prospettiva aerea (foschia degli aerosol in lontananza)
- [x] Nebbia in altezza e nebbia volumetrica (froxel), luci volumetriche da sole, spot e luci puntiformi
- [x] Oceano con onde (FFT o somma di Gerstner), riflessi, rifrazione, schiuma
- [x] Fiume con flow map
- [x] Increspature interattive: un oggetto che cade nell'acqua genera onde (simulazione su griglia) e schizzi

## Meteo ed effetti
- [x] Sistema meteo con preset pronti all'uso (sereno, pioggia, neve, temporale) e transizioni graduali tra preset
- [x] Pioggia: gocce in streak attorno alla camera, schizzi a terra, superfici bagnate (riflessi e pozzanghere), occlusione sotto i tetti
- [x] Neve: fiocchi con vento, accumulo sulle superfici rivolte verso l'alto
- [x] Temporale: fulmini procedurali (ramificati), lampo che illumina scena e nuvole, tuono con ritardo in base alla distanza
- [x] Effetti elettrici: archi tra due punti, scariche animate, bagliore e luce che tremola
- [x] Arco elettrico come componente su nodo, serializzato e modificabile nell'editor, invece della lista `Scene.ElectricArcs`. Il percorso può seguire una spline (componente Spline dello stesso nodo o di un nodo collegato) oltre al segmento tra due punti, con le scariche che si diramano lungo la curva. Gestibile da `Behaviour` e mostrato nella scena demo.

## Spline e animazione
- [x] Spline Catmull-Rom, Bézier e lineari con parametrizzazione a velocità costante e frame senza torsione
- [x] Oggetti e camere che seguono una spline
- [x] Mesh generate a runtime lungo una spline (strade) con collisione PhysX
- [x] Mesh deformate lungo una spline (guardrail)
- [x] Scie a nastro con larghezza e colore nel tempo, texture, dissolvenza sulla profondità e componente nell'editor
- [x] Tween di valori (float, vettori, rotazioni, colori), sequenze, ripetizioni, yoyo
- [x] Preset di easing (ease in/out/in-out, back, elastic, bounce, cubic-bezier, steps)
- [x] Curve di animazione con keyframe e tangenti modificabili

## Terreno
- [x] Heightmap con LOD (geomipmapping a chunk con gonne); dati di collisione pronti (`Heightfield`, `PhysicsWorld.CreateHeightfield`)
- [x] Pittura del terreno a strati (splat map) con blending per altezza
- [x] Erba istanziata su GPU con vento
- [x] Più tecniche per l'erba. Il prato denso usa generazione e culling Hi-Z su GPU, fili Bézier, fili semplificati e card distanti. Le mappe modulano densità, altezza, colore e specie. Le sorgenti su nodi piegano l'erba, che recupera nel tempo. Vedi la demo `grass-field` e il [confronto delle tecniche](docs/GRASS.md).
- [x] Vegetazione (alberi e cespugli) sparsa con regole e LOD
- [x] Terreno: transizione morbida tra livelli di LOD (geomorphing), pittura senza stallo della GPU
- [x] Terreno: luci puntiformi sul terreno provate nella scena `point-shadows`

## Gioco
- [x] Entità e componenti (ECS)
- [x] Fisica e collisioni con NVIDIA PhysX (MagicPhysX, DLL compilata da sorgente con `tools/build-physx.ps1`)
- [x] Fisica: collisione col terreno nella scena `--terrain` (heightfield PhysX dal `Heightfield`), controller del personaggio
- [x] Giunti e vincoli PhysX: fisso, cerniera, prismatico, sferico, distanza, D6, con limiti, motori e rottura
- [x] Ragdoll (corpi PhysX e giunti mappati sullo scheletro, passaggio animazione → ragdoll)
- [x] Controller del personaggio: piattaforme mobili, spinta sui corpi dinamici, accovacciarsi, camera in terza persona
- [x] Utilità di query: ScreenPointToRay e conversioni camera/viewport/mondo, raycast multipli con layer, sweep, overlap, raycast su mesh con UV, debug draw
- [x] Scene demo per giunti, GUI, spline, animazione, query, texture dinamiche e skinning
- [x] Scena demo per stoffe
- [x] Soft body e stoffe (XPBD su CPU, collisioni con i corpi PhysX)
- [x] Modifica dei collider a runtime (selezione, gizmo, finestra ImGui) nelle scene `joints` e `colliders`. Gizmo e undo in Vultured Editor.
- [x] Supporto gamepad (joypad): camera, mappatura azioni, navigazione ImGui
- [x] Audio (OpenAL Soft, sorgenti 3D)
- [x] Interfaccia di debug immediata (ImGui) con statistiche del frame
- [x] ImGui: clic sull'interfaccia ignorati dalla camera, mappa tasti completa, scala DPI (scala diversa da 1 non provata)
- [x] Testo e interfaccia 2D (Canvas2D, font di sistema)
- [x] Testo: kerning GPOS, scala DPI (scala diversa da 1 non provata)
- [x] Sistema di GUI a componenti: pulsante, checkbox, select, campo di testo, slider, pannelli 9-slice, layout, focus da tastiera e gamepad, temi (scena `gui`, adattatore gamepad da aggiungere)
- [x] Testo 3D nel mondo (billboard e testo piatto orientato)

- [x] Veicoli: telaio PhysX con sospensioni (molla, smorzatore, corsa, barra antirollio), pneumatici con modello di attrito (slip longitudinale e laterale, curve tipo Pacejka, superfici diverse), trasmissione (curva di coppia, cambio, frizione, differenziale), sterzo, freni e freno a mano, controller da tastiera e gamepad, camera di inseguimento, audio del motore, pilotabile da script

## Qualità del progetto
- [x] API di scripting completa per i Behaviour: le impostazioni di rendering per scena (nebbia volumetrica, SSR/GTAO, contorni toon, post-processing con DOF, motion blur e bloom, pass personalizzati) sono in `Scene.Rendering`, serializzate ed editabili nell'editor; `AppServices` crea materiali, pass personalizzati e suoni. La scena `scripting` del Sandbox ha uno script per camere, cielo e nuvole, ora del giorno, meteo, oceano, luci, fisica e GUI. Ray tracing e DDGI non sono ancora nel motore: quando arrivano, le loro impostazioni vanno in `Scene.Rendering`
- [x] Sandbox divisa in scene di prova, una per funzionalità (--scene <nome> e menu ImGui)
- [x] Crash raro del Sandbox con violazione di accesso (0xC0000005): 1 volta su 5 nella scena fence di render-test, forse la stessa causa del crash del test di input. Prova `showcase` da 30 frame con mutex GUI: 0 crash su 50 uscite senza modifica, 0 crash su 150 uscite con la modifica. Un tentativo con la modifica è scaduto dopo il caricamento della scena e ha richiesto una ripetizione. La distruzione della finestra libera le callback GLFW.
- [x] Test di input instabile: 2 fallimenti su 6 esecuzioni e un crash per corruzione dell'heap (0xC0000374), causa non trovata nel test precedente. Il test attuale usa `ScriptedInput` per tastiera, mouse e gamepad.
- [x] Test di ridimensionamento automatico (`tools/resize-test.ps1`)
- [x] Test di input automatico di tastiera e mouse (`tools/input-test.ps1`)
- [x] Test unitari per camera, grafo di scena, generatori di mesh, tangenti e frustum
- [x] README con istruzioni di build e struttura del progetto
- [x] Test di rendering con confronto di immagini (`tools/render-test.ps1`, modalità `--deterministic`, readback della swapchain)
- [x] Test del caricatore glTF senza GPU
- [x] Build Release e misure di prestazioni (`tools/perf.ps1`, timestamp GPU per passata, `docs/PERFORMANCE.md`)

## Stile e post-processing avanzato
- [x] Oceano realistico (FFT di Tessendorf a più cascate, schiuma da Jacobiano, subsurface sulle creste) e oceano stilizzato (colori piatti, linee di schiuma alle intersezioni, onde cartoon), scelti con un preset
- [x] Cel shading: illuminazione a gradini (rampa), rim light, speculare a scatti, contorni (inverted hull e rilevamento dei bordi in screen space)
- [x] Blur riutilizzabile (gaussiano/Kawase, anche per sfondi della GUI) e profondità di campo (bokeh)
- [x] Motion blur di camera e per oggetto (buffer di velocità)
- [x] Shader personalizzati: materiali con funzione di superficie GLSL scritta dall'utente, parametri e texture propri, ricarica a caldo; passate di post-processing personalizzate

## Editor (cosa manca)

Stato attuale: shell ImGui con docking (gerarchia, inspector Object/Scene/Project, toolbar, barra di stato), gizmo Move/Rotate/Scale con assi locali o mondo e snap, selezione multipla e modifica di gruppo, camera ortografica con segnalibri, undo/redo a snapshot JSON dell'intera scena, Play su copia della scena con pausa e avanzamento, script C# compilati con Roslyn al salvataggio, export del player, browser degli asset, prefab, materiali condivisi e scene additive, componenti editabili da inspector, CLI e MCP, strumenti per terreno, spline, pittura su texture e query fisiche.

### Layout e flusso di lavoro
- [x] Docking ImGui con pannelli ridimensionabili e flottanti nella finestra dell’editor. Layout per progetto in `.editor-layout.ini`.
- [x] Console con filtri per livello e ricerca. La console esistente affianca stderr e ora si può agganciare al dock.
- [x] Finestra Profiler con tempi di `GpuProfiler`, tempi CPU e contatori delle allocazioni.
- [x] Preferenze per progetto con tema, scorciatoie e compilazione automatica.
- [x] Cronologia undo visibile; undo a comandi o a differenze invece che a snapshot completi della scena (memoria su scene grandi)

### Viewport e gizmo
- [x] Gizmo di rotazione e scala, toggle locale/mondo, snapping su griglia e angoli
- [x] Selezione multipla (Shift/Ctrl, rettangolo) con modifica di gruppo nell'inspector
- [x] Icone e wireframe per luci, camere, sorgenti audio, collider e joint
- [x] Gizmo degli assi di vista, vista ortografica, segnalibri della camera di scena
- [x] Vista scena e vista gioco affiancate durante Play, con divisore ridimensionabile.

### Gerarchia e asset
- [x] Formato interno comune per gli asset: mesh, texture, materiali e animazioni importati in un formato unico del motore, così da poter aggiungere importatori per più formati (glTF, FBX, OBJ, PNG, JPG, TGA, HDR, EXR…) senza toccare il runtime.
- [x] Gestione per progetto invece che per singola scena: apertura, creazione e progetti recenti, impostazioni di progetto. Generazione di una soluzione per Visual Studio e VS Code (.slnx e .csproj con riferimenti al motore) per IntelliSense, compilazione e debug degli script.
- [x] Duplica, copia/incolla e rinomina nella gerarchia con scorciatoie configurabili.
- [x] Ricerca e filtro nella gerarchia, negli asset e negli script.
- [x] Browser asset con cartelle, miniature, anteprime, import tramite trascinamento, impostazioni di import e reimport.
- [x] Prefab, prefab annidati e varianti. Le istanze conservano i riferimenti e supportano Apply, Revert e Unpack.
- [x] Più scene aperte e caricamento additivo in editor, Play ed export. La scena attiva fornisce la configurazione globale.
- [x] Materiali come asset condivisi con anteprima e accesso da `Behaviour` tramite `App.Materials`.

### Play mode e script
- [x] Pausa e avanzamento di un frame di simulazione.
- [x] Ricompilazione automatica al salvataggio con `FileSystemWatcher`. Il codice aggiornato entra in uso al prossimo Play.
- [x] Finestra impostazioni di build con scene incluse, icona della finestra, configurazione e RID salvati nel progetto.

### Feature del motore senza strumenti nell'editor
- [x] Collider in **Physics body**. Box, sfera, capsula e mesh con contorno nel viewport e maniglie per le forme primitive.
- [x] **Animator** con scelta clip e anteprima sulla posa. Timeline e dope sheet dei canali glTF per lo scrubbing. Grafico e dope sheet modificabili per le curve di tween e trail.
- [x] **Camera** su nodo con viewport, ordine, maschera e uscita su texture. Un nodo mesh può mostrare l'uscita come monitor.
- [x] Nebbia volumetrica già esposta in **Scene → Image and post-processing** e serializzata. Aggiunta la modifica dei volumi locali box e sfera.
- [x] `TimeOfDay` già esposto in **Scene → Sun, sky and clouds** e serializzato.
- [x] **River water** e **Ripple emitter** serializzati. Il fiume usa la mesh del nodo o un piano. L'emettitore invia impulsi periodici.
- [x] **Cloth** e **Soft body** serializzati. In Play creano la simulazione e aggiornano le mesh dinamiche.
- [x] **3D text** con anteprima nella vista scena. **Trail emitter** già serializzato e attivo in Play.
- [x] **GUI layout** con anteprima dei rettangoli calcolati dal layout di gioco, selezione sul canvas e modifica di dimensioni, margini e ancore.
- [x] Anteprima WAV nel browser Assets e in **Audio source**, con arresto della riproduzione.
- [x] Audit. SSR, GTAO, profondità di campo e motion blur sono già in **Scene → Image and post-processing**. Le luci rettangolari con texture sono in **Scene → Local lights**.

### Overhaul in stile Unity
- [x] Scorciatoie come Unity: Q/W/E/R/T/Y per gli strumenti, F per inquadrare la selezione (Shift+F per seguirla), Z pivot/centro, X locale/mondo, Ctrl+D duplica, Ctrl+Shift+N nodo vuoto, Alt+Shift+A attiva/disattiva, Ctrl+P/Ctrl+Shift+P/Ctrl+Alt+P per Play/Pausa/Step, Ctrl+Shift+F allinea alla vista, Ctrl+Alt+F sposta alla vista. Navigazione come Unity, anche senza tenere premuto il tasto destro: frecce per spostarsi sul piano, centrale (o Q mano + sinistro) per spostare la vista, Alt + sinistro per orbitare attorno al pivot, Alt + destro e rotella per lo zoom, doppio clic nella gerarchia per inquadrare. Tasto destro + WASD/QE resta il volo, con Shift per correre e rotella per la velocità.
- [x] Snapping: Ctrl tenuto per gli incrementi di spostamento, rotazione e scala configurabili, V per il vertex snap (vertice sotto il cursore su vertice di un'altra mesh), Ctrl+Shift per lo snap sulla superficie con allineamento alla normale, comando per allineare la selezione alla griglia, griglia visibile nella vista.
- [x] Trascinamento dal browser degli asset: modello nella vista scena (posato sulla superficie sotto il cursore, con anteprima mentre trascini) o nella gerarchia (come figlio), materiale su un oggetto, prefab, script su un nodo, audio e texture con il componente o il materiale adatti.
- [x] Strumento Rect (T) e strumento combinato (Y); maniglie a piano sul gizmo di spostamento.

### Più avanti
- [x] Nomi layer e tag in **Project**. I nodi salvano tag e maschera di rendering. I corpi salvano il layer PhysX. La matrice simmetrica filtra le coppie di shape tramite i dati di simulazione PhysX.
- [x] Bake: lightmap, occlusion, navmesh
- [x] Integrazione con il controllo versione

## Build e distribuzione
- [x] Lista di scene in build e API `App.Scenes` con sostituzione, caricamento additivo, scaricamento e schermata di caricamento.
- [x] Pacchetto degli asset `game.pack`, letto per voce tramite l'indice dell'archivio.
- [x] Esclusione degli asset non raggiungibili dalle scene incluse. `extraAssets` dichiara gli asset richiesti a runtime per nome.
- [x] Cooking con texture KTX2, mesh e scene binarie, cache incrementale SHA-256.
- [x] Encoder BC7 e upload GPU diretto delle texture a blocchi.
- [x] Eseguibile `Vultured.Player` separato. Usa script compilati. L'export esclude ImGui, l'editor e il compilatore.
- [x] Export per RID Linux e macOS, layout e script di build PhysX e FFmpeg. Avvio verificato su Windows x64.
- [ ] Eseguire il collaudo del player e delle librerie native su Linux e macOS.
- [x] Build più complete: icona incorporata nell'eseguibile, nome dell'exe, informazioni di versione e azienda nelle risorse Windows, splash screen, nome e icona per Linux (.desktop) e macOS (bundle .app con Info.plist).
- [x] Prima esportazione per il web con .NET WASM, WebGPU, input, Web Audio e caricamento di `game.pack`. [Guida e architettura](docs/WEB.md).
- [x] Estendere il player web a scene additive, materiali e pass avanzati, riproduzione video e query geometriche. [Piano](docs/WEB.md#piano-per-le-prossime-fasi).
- [x] Alleggerire il player web. Compilare il runtime CPU in `Vultured.Browser`, applicare il trimming IL e pubblicare i file precompressi Brotli e gzip. Trasferimento iniziale di `samples/Web` con Brotli da 11,84 MB a 2,05 MB.
- [x] Finestra impostazioni di build con scene, icona della finestra, nome, versione e configurazione Debug/Release.

## Ultimo passo (dopo l'integrazione dei lavori in corso)
- [x] Nome del motore: Vultured.
- [x] Revisione UI/UX dell'editor. I pannelli e il launcher condividono tema, tipografia e widget. Il dock mantiene il trascinamento nativo e adotta le schede di SqlCraft. Vedi [sistema visivo](docs/EDITOR_DESIGN.md).
- [x] API di scripting per giochi e applicazioni con `AppServices`, `Behaviour.App`, `EditorApp`, `PlayerApp`, il namespace `Scripts` e le etichette **Main camera** e **UI widget**.

## Showcase (repo D:\Projects\VulturedShowcase)
- [x] Spostare After the Storm, Cistern at Dawn e Night Workshop in progetti editor nel repo showcase.
- [x] Qualità tripla A in tutte le demo (primo passo: ombre RT, DDGI, riflessi RT dove reggono, post-processing): ray tracing attivo (riflessioni, ombre, GI dove disponibile) e illuminazione avanzata (volumetrica, area light, esposizione e tonemapping curati).
- [x] Cistern at Dawn: eliminare lo sfarfallio della luce nella nebbia. Gli spot nella nebbia usano due campioni fissi per froxel invece del punto con jitter: varianza temporale nel fascio da 30,2 a 2,4.
- [x] After the Storm: pozzanghere vere nel bosco. Dieci pozze scavate nel terreno, bordi bagnati e increspature, livello che segue la pioggia, riflessi SSR.
- [x] Night Workshop: scena ray tracing dinamica, con oggetti e luci in movimento. Lampada a sospensione che oscilla, piatto rotante con sfera cromata, neon che sfarfalla; RT ON attiva riflessi, ombre e GI.
- [ ] Riflessi RT sulle pozze di After the Storm: macchie nere e rumore ai bordi. Causa da trovare; non è l'alpha test, perché tutti i materiali del bosco sono opachi. Per ora la demo usa SSR.
- [ ] Sostituire le primitive con asset Quixel Megascans (scaricati dall'utente in D:\Projects\Megascans).

## Componenti e revisione editor
- [x] Mesh Renderer come componente: `NodeComponents.MeshRenderer` (chiavi e `RayMask`) più `MeshRenderer` runtime da `App.GetMeshRenderer`; cloth, soft body e river guidano la sua mesh senza figli nascosti; scene in formato 2 migrate con `tools/migrate-mesh-renderer.cs`.
- [x] Revisione completa dell'editor: Add component immediato con ricerca, gruppi e motivi di indisponibilità, rotazioni in gradi, maschere e colori coerenti, menu Edit e tasto Canc, gizmo delle luci solo sulla selezione, stati vuoti; esiti e residui in [docs/EDITOR_REVIEW.md](docs/EDITOR_REVIEW.md).
- [x] Modifica dei componenti dal vivo: ogni campo scrive nel nodo con un passo di undo per trascinamento, i valori non validi restano in rosso sul campo e la scheda riflette undo, CLI e script; chiusi anche i residui della revisione in [docs/EDITOR_REVIEW.md](docs/EDITOR_REVIEW.md).
- [x] Entità come in Unity: luci (Point, Spot, Area, Directional) e camera (Main) sono componenti su nodi in gerarchia, con posa dalla transform; via `Scene.PointLights/SpotLights/RectLights`, `Scene.Camera` e il sole in `Lighting`; decal, proiettore e arco elettrico runtime passano dai componenti (`App.GetLight`, `GetCamera`, `GetDecal`, `GetProjector`); formato scena v3 con `tools/migrate-entities.cs`.
- [x] Mesh create e modificate a runtime da script: `App.CreateMesh` con `MeshUsage` statico o dinamico, `SetGeometry`/`SetVertices`/`SetIndices`/`Edit` con qualunque numero di vertici e triangoli, normali e tangenti su richiesta, bounds, BLAS (refit o ricostruzione) e picking aggiornati, `App.RebuildMeshCollider` e `App.SaveMeshAsset` (.glb in `Assets/`); scena `runtime-meshes`.
- [x] Acqua unificata come componente: `Water` su un nodo con forma Infinite/Rectangle/Circle/Mesh, onde Ocean/Flow/Still e livello dalla Y del nodo (`App.GetWater(node).Level`); increspature dal componente Ripple, da `App.SplashWater`, dalla pioggia (con riparo) e dai corpi dinamici che attraversano la superficie; `Scene.Ocean` e River rimossi, formato scena v4 con `tools/migrate-water.cs`; scena `water-shapes`.
- [x] Pozzanghere con `Water`: `ShoreBlend` dalla profondità opaca, `WetShore` come decal bagnato, `ScreenReflections`, `Roughness`, anelli di pioggia procedurali e riflesso del sole in ombra.
- [x] Riflessi dell'acqua con la qualità dell'SSR dei materiali: l'acqua con `ScreenReflections` entra nel prepass e il pass SSR la traccia (Hi-Z, mip dell'HDR precedente, storico temporale); le increspature piegano la lettura. Le pozzanghere di AfterTheStorm sono componenti `Water`, senza `puddle.glsl`, `soaked-ground.glsl` e `basin-map.png`.
- [x] Volumi di nebbia che diradano: `FogVolume.ClearBox`/`ClearSphere` tolgono una frazione di tutta la nebbia al loro interno (`FogVolumeBlend.Clear`), con lettura pubblica dei volumi, modifica nell'editor, salvataggio e scena `fog-clearing`. Usati negli interni di Vesper Lane.
