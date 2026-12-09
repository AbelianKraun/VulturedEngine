# Esportazione web con WebAssembly e WebGPU

## Esporta e avvia il campione

Dall'editor apri `samples/Web`. In **Build settings** seleziona **Web**, **Release** e le scene **Main** e **Accent**, con **Main** come scena di avvio. Esporta in una directory nuova. Puoi usare gli stessi parametri da CLI o MCP con il runtime `browser-wasm`.

```powershell
dotnet build src/Vultured.Editor
dotnet src/Vultured.Editor/bin/Debug/net11.0/Vultured.Editor.dll call samples/Web build_export '{"output":"../../artifacts/web-ext","runtime":"browser-wasm","configuration":"Release"}'
pwsh tools/serve-web.ps1 artifacts/web-ext -Port 8080
```

Apri `http://localhost:8080/` in un browser con WebGPU. Dovresti vedere il cubo a scacchi, la sfera, il robot che saluta e il pannello video. I controlli richiedono il focus sul canvas.

| Controllo | Effetto |
| --- | --- |
| Clic su cubo o sfera | Esegue un raycast CPU e cambia l'emissione del materiale colpito |
| Tasto sinistro premuto | Accelera la rotazione del cubo |
| **L** | Alterna la luce puntiforme. Sole e spot continuano a illuminare |
| **F** | Attiva o spegne la nebbia volumetrica della scena |
| **G** | Alterna una gradazione fredda e desaturata con vignettatura e l'immagine neutra |
| **T** | Porta la pioggia in tre secondi e poi la toglie. Le superfici esposte si bagnano |
| **P** | Posa una pozzanghera davanti alla camera, con riflessi, bordo bagnato e un anello al secondo. Premuto di nuovo la schizza |
| **O** | Attiva o spegne l'occlusione ambientale in screen space della scena, con raggio di 0,8 m |
| **N** | Riscrive l'insegna `World Text` sopra il cubo e accende la nebbia del testo |
| **C** | Toglie le nuvole dal cielo tramite `Scene.Lighting` e poi le rimette |
| **A** | Carica o scarica `Accent`, con un pannello trasparente, una luce e una sorgente audio 3D |
| **R** | Ricarica `Main` e scarica le scene additive |
| **Enable audio**, poi **Spazio** | Abilita l'audio del gioco e riproduce un tono |

Una barra Canvas2D in basso riassume i controlli.

### Mouse catturato

Uno script cattura il mouse impostando `mouse.Cursor.CursorMode = CursorMode.Raw`, come su desktop. Il browser concede il pointer lock solo durante un gesto: la pagina lo chiede al clic sul canvas, e nel frame in cui lo script lo vuole se un clic recente è ancora attivo. Una pagina incorporata che nega il pointer lock lascia il mouse libero e `mouse.Position` segue il cursore. Con il pointer lock `mouse.Position` avanza dei movimenti grezzi. **Esc** rilascia il mouse e lo script vede di nuovo `CursorMode.Normal`.

### Configura l'hosting statico

Su un server remoto usa HTTPS. Distribuisci i file statici, inclusi `vultured.js` e `vultured-runtime.js`, insieme a `_framework/`, `player.json`, `game.pack.json` e le parti `game.pack.000`, `game.pack.001` e seguenti. Includi i file precompressi `.br` e `.gz`. La cartella `_framework/` contiene `Vultured.Web.dll`, `Vultured.Browser.dll` e `vultured.wasm`, il runtime Mono WebAssembly dell'SDK .NET.

Per una richiesta al percorso originale, scegli il file precompresso in base a `Accept-Encoding`. A parità di preferenza usa Brotli. Servi il file originale se il client richiede `identity` o se manca una variante accettabile e il client consente `identity`. `tools/serve-web.ps1` applica la stessa negoziazione per `GET` e `HEAD`.

- Imposta `Content-Encoding: br` per `.br` o `Content-Encoding: gzip` per `.gz`. Evita la ricompressione da parte del server o della CDN.
- Imposta `Vary: Accept-Encoding` anche per le risposte senza compressione. Se invii `Content-Length`, usa la dimensione del file servito.
- Usa il MIME del percorso originale. Servi `.wasm` come `application/wasm`, i moduli `.js` come `text/javascript` e `.dll` e le parti del pacchetto come `application/octet-stream`. Le parti sono già compresse con gzip e non hanno file precompressi: servile così come sono, senza `Content-Encoding`.

### Pacchetto in parti

L'export web non pubblica `game.pack` intero. `WebPack` lo divide in parti da 16 MiB di pacchetto, `game.pack.000`, `game.pack.001` e seguenti, ciascuna compressa con gzip. Accanto scrive `game.pack.json` con la dimensione del pacchetto e, per ogni parte, il nome, i byte da scaricare, i byte di pacchetto che contiene e lo SHA-256 del file. La pagina scarica quattro parti alla volta (`fetchPack` in `vultured-runtime.js`), le decomprime con `DecompressionStream` e le ricompone in un solo buffer per `BrowserPlayer.Load`.

- Se una connessione cade a metà, la parte riprende con una richiesta `Range` dal primo byte mancante. Se il server ignora il range o codifica il corpo, la parte riparte da zero. Le richieste fallite riprovano dopo 1, 2, 4 e 8 secondi, e ogni byte nuovo azzera il conteggio.
- Dopo cinque tentativi di fila senza byte nuovi la pagina mostra l'errore e il pulsante **Retry**. Il clic riprende i download dal punto raggiunto. Un errore fuori dai download mostra lo stesso pulsante, che ricarica la pagina.
- Una parte con uno SHA-256 diverso, per esempio una copia in cache di un export precedente, si riscarica senza cache. Se non corrisponde ancora, la pagina chiede di caricare di nuovo l'export completo.
- `player.json`, `mesh.wgsl`, il font, `assemblies.txt`, gli assembly .NET e `vultured.wasm` seguono la stessa politica di retry. Gli assembly e `vultured.wasm` passano per `withResourceLoader` del runtime .NET. Il runtime scarica in parallelo al pacchetto.
- Durante il download la pagina mostra al centro una barra e il testo `Downloading 37 / 71 MB`, poi `Starting…` fino al primo frame.

La compressione gzip delle parti non dipende dal server: il pacchetto viaggia compresso anche su un host che non negozia `Content-Encoding`. Alcuni host mandano le parti con `Content-Encoding: gzip`. La CDN di itch.io riconosce i byte gzip e li manda così come sono: il browser consegna la parte già decompressa. GitHub Pages invece la comprime di nuovo: il browser toglie solo la seconda compressione e consegna la parte come è salvata. Il loader accetta entrambe le forme. Riconosce quale è arrivata dai primi due byte e controlla la lunghezza corrispondente del manifest. Una parte già decompressa non passa per il controllo SHA-256, che riguarda i byte compressi. Per itch.io carica uno zip con `index.html` nella radice e senza i file `.br` e `.gz`.

## API e limiti del player

`Vultured.Browser` compila le sorgenti CPU di scena e scripting condivise con il desktop. L'export genera un registro per i `Behaviour` agganciati alle scene incluse. Mono interpreta l'IL e la pubblicazione Release applica il trimming. Usa la cultura invariante anche negli script destinati al web. Il simbolo `VULTURED_BROWSER` distingue le API specifiche del browser negli script compilati dall'export.

### Scene, rendering e asset

- Usa `App.Scenes.Load(name)` per sostituire la scena attiva. Usa `App.Scenes.LoadAsync(name, SceneLoadMode.Additive)` per aggiungere una scena. Scaricala con `App.Scenes.Unload(name)`. Le richieste vengono applicate tra i frame. `LoadAsync` mostra il nome in `App.Scenes.Loading` e cede un frame prima di leggere la scena sul thread del browser.
- La scena attiva fornisce la camera principale (`Scene.MainCamera`), il sole (`Scene.SunNode`), `Scene.Lighting` e `Scene.Rendering`. Il player disegna le mesh di tutte le scene caricate e illumina con le luci di tutte. `Lighting.ShadowDistance` controlla la copertura della shadow map solare da 1024 px con PCF 3×3. Imposta la distanza a zero per saltare il pass.
- Usa `Node.Components.Surface` o un materiale condiviso. `App.Materials.Get("Materials/x.material.json")` restituisce il `Material` condiviso dell'asset: le modifiche a colore base, emissione, roughness, metallic e alpha valgono dal frame successivo per tutti i nodi che lo usano. `Register`, `Remove` e `Assign` funzionano come su desktop. Il browser non ha oggetti texture a runtime, quindi `Material` non espone le mappe. Il player supporta albedo, normal map, G/B per roughness/metallic, R per occlusione ed emissive. Le mappe di colore si campionano in sRGB. Durante l'upload il player genera i mip, con media in spazio lineare per le mappe di colore. Il pass HDR usa BRDF GGX e ordina i materiali `AlphaMode.Blend` per profondità del centro della mesh. Esposizione, bloom e gradazione seguono la sezione Post-processing.
- Un modello glTF in scena è la gerarchia di nodi con Mesh Renderer `glb:` che crea l'editor. `Node.Components.Animator` sul nodo radice nomina il file in `Asset` e sceglie clip, tempo iniziale, velocità, loop e pausa. `App.GetAnimator(node)` espone clip e posizione corrente. Il player campiona le pose in C# e applica le matrici delle ossa ai vertici sulla GPU nei pass di geometria e ombre.
- Il player scarica `game.pack` una volta, nelle parti descritte in [Pacchetto in parti](#pacchetto-in-parti). L'indice ZIP consente di aprire le entry di scene e asset al primo uso. `App.OpenAsset` apre una entry raw e `App.Assets.LoadImported` legge gli asset importati per chiave o GUID. Sostituzione e scaricamento liberano buffer, texture video e texture di superficie della scena.
- La proiezione conserva il mondo destrorso, Y verso l'alto, facce frontali antiorarie e profondità 0..1. WGSL legge come colonne le righe delle matrici `System.Numerics`. Il player annulla l'inversione Y della proiezione Vulkan.

- L'export web usa le texture KTX2 già cotte per il desktop, BC7 per il colore e BC5 per le normal map, e scarta i livelli mip oltre 1024 px (`WebAssetSize`). Se l'adapter espone `texture-compression-bc`, il player carica i blocchi così come sono. Altrimenti li decodifica in RGBA8 sulla CPU. Lo shader ricostruisce la Z delle normal map da X e Y.

Le funzioni web corrispondono agli inspector esistenti per Lighting, Exposure, Surface, Mesh Renderer, Animator, Body, Character, Audio source e Video player. Il rendering usa una camera. Terreno, morph target e viste multipass restano fuori dal backend web.

### Luci locali e nebbia volumetrica

- Ogni frame il player sceglie fino a 16 luci locali tra puntiformi, spot e luci ad area di tutte le scene caricate (`WebSceneRendering.SelectLights`). Scarta le luci spente e quelle la cui portata non tocca il frustum. Ordina le altre per quanto la camera è fuori dalla loro portata, poi per distanza dalla sorgente. Una torcia portata dalla camera resta quindi sempre accesa. Il colore vale `Color * Intensity` come su desktop (`LightGather`).
- Le luci usano il layout `GpuLight` del desktop (`LightPacking`) e la stessa attenuazione, lo stesso cono e la stessa BRDF di `surface_lighting.glsl`. Il web non ha cluster: ogni frammento e ogni froxel provano tutte le luci del frame.
- Le luci ad area usano le linearly transformed cosines con la tabella `ltc_ggx.bin` del desktop, caricata una volta come texture. Ogni luce ad area si disegna anche come rettangolo emissivo e trasparente. `AreaLightSettings.Image` colora rettangolo e luce.
- `SpotLightSettings.Cookie` proietta l'immagine nel cono come su desktop, anche nella nebbia. Cookie e immagini delle luci ad area occupano 8 layer da 256 px con mip. Quando i layer finiscono, l'immagine inutilizzata da più tempo cede il suo.
- `Scene.Rendering.Fog` (`VolumetricFogSettings`) guida la nebbia volumetrica con gli stessi passi compute del desktop: una griglia di 160 × 90 × 48 froxel `rgba16float`, l'iniezione con nebbia in altezza, volumi `Add` e `Clear`, rumore trasportato dal vento, sole con la sua shadow map e luci locali con fase Henyey-Greenstein, la riproiezione temporale e l'integrazione. La nebbia copre superfici opache, trasparenti e cielo. La densità è il massimo tra quella della scena e `WeatherState.FogDensity`, e il vento del meteo muove il rumore (`FogHistory`, condiviso con `VolumetricFogPass`). Uno script può cambiare ogni impostazione o i volumi con `Scene.Rendering.Fog.SetVolumes` a runtime.
- La nebbia usa la shadow map del sole a cascata singola del web, come il desktop senza ray tracing. `Rendering.RayTracing.Shadows` non ha effetto sul web: WebGPU non espone ray query né acceleration structure.
- Non ancora portati, non usati da Vesper Lane: i cookie cubici delle luci puntiformi (`PointLightSettings.Cookie`) e le ombre delle luci puntiformi (`PointShadowBudget`). WebGPU li consente entrambi.

### Meteo

- `Scene.Weather` (`WeatherSystem`) avanza a ogni frame con l'orologio della simulazione, dopo gli script, come in `Application`. Uno script cambia preset con `Scene.Weather.SetPreset` o assegna un nuovo `WeatherSystem`. La transizione dura `TransitionSeconds`.
- Il meteo attenua sole e cielo, infittisce e scurisce le nuvole e porta il suo vento (`WeatherRendering.Apply`, condiviso con il desktop). Anche l'illuminazione ambiente cotta dal cielo legge il cielo attenuato. Nei temporali il lampo aggiunge la sua luce puntiforme e il tuono suona con il ritardo della distanza, come su desktop.
- Pioggia, neve, bagnato e neve al suolo usano la mappa di occlusione del desktop: 512 × 512 texel di profondità vista dall'alto, su 64 m attorno alla camera. Le superfici opache dentro la sua vista la scrivono, quindi sotto un tetto il suolo resta asciutto.
- Le superfici esposte si scuriscono, diventano lucide, formano pozzanghere con gli anelli della pioggia e si coprono di neve con la matematica di `weatherSurface` in `surface_lighting.glsl`.
- Gocce di pioggia, fiocchi di neve, anelli degli schizzi e le loro quattro goccioline sono quad istanziati attorno alla camera, nelle quantità del desktop (`WeatherRendering.PrecipitationCounts`). Si disegnano dopo le superfici trasparenti, con la profondità della scena in sola lettura: spariscono sotto i tetti, sfumano dove toccano la geometria e prendono la luminosità del cielo e la nebbia, come in `precipitation.frag`. Come sul desktop non le illuminano le luci locali.
- Non ancora portato, non usato da Vesper Lane (che usa la pioggia): la scia visibile del fulmine nei temporali e gli archi del componente `ElectricArc`, che il desktop disegna come nastri con `electric.frag`. Sul web il lampo illumina la scena e il cielo, ma la scia non si vede. WebGPU lo consente.

### Cielo e nuvole

- Il cielo è quello a gradiente del desktop (`skyRadiance` e `sky.frag`): zenit, orizzonte e suolo di `Scene.Lighting`, il disco del sole e il suo alone, le nuvole, il bagliore del lampo nei temporali e la nebbia volumetrica. Si disegna dopo le superfici opache, dove la profondità è rimasta sul piano lontano.
- Le nuvole seguono `clouds.glsl`: uno strato di rumore Perlin-Worley tra `CloudAltitude` e `CloudAltitude + CloudThickness`, con `CloudCoverage`, `CloudDensity` e `WindVelocity`, marciato verso il sole con due campioni di luce. Il meteo le infittisce, le scurisce e le sposta con il suo vento. Uno script le cambia con `Scene.Lighting = Scene.Lighting with { ... }`, e il frame successivo le usa.
- Come su desktop, la marcia (24 passi) gira a metà risoluzione dove la scena lascia vedere il cielo. Un filtro temporale la fonde con il frame precedente riproiettato, spostato del vento trascorso (`CloudHistory`, condiviso con `Renderer.Clouds.cs`). Il cielo poi la ricampiona a piena risoluzione, ignorando i campioni coperti dalla geometria.
- I due volumi di rumore (128³ per la forma, 32³ per l'erosione) si calcolano una volta per dispositivo con un compute che usa lo stesso hash di `CloudNoise`. Ogni voxel coincide con quello del desktop entro un passo a 8 bit.
- L'acqua riflette il cielo con le nuvole dalla cubemap prefiltrata, come su desktop.

### Illuminazione ambiente

- Il player cuoce le mappe di `IblMaps` con gli stessi shader del desktop: il cielo con le nuvole in una cubemap da 256 px con mip (`env_sky.frag`, senza il disco del sole), la copia prefiltrata GGX da 128 px con una roughness per mip, l'irradianza da 32 px e la tabella BRDF split-sum da 128 px.
- Superfici, acqua e nebbia le leggono come su desktop: irradianza per la parte diffusa, cubemap prefiltrata e tabella BRDF per la speculare, irradianza verso l'alto e verso il basso per la luce ambiente della nebbia. L'occlusione del materiale attenua solo questa luce.
- Il cielo si ricuoce quando cambiano `Scene.Lighting` o il meteo, al massimo ogni 0,1 s, e ogni 10 s mentre le nuvole si muovono (`IblSchedule`, condiviso con il desktop). Un nuovo dispositivo ricuoce tutto.
- Non ancora portato, non usato da Vesper Lane: lo skybox HDR equirettangolare (`SceneRendering.Skybox`), che sul desktop sostituisce il cielo nella cubemap (`env_equirect.frag`). WebGPU lo consente.
- Non ancora portato, non usato da Vesper Lane: il cielo fisico dell'ora del giorno (`TimeOfDay`), con le sue LUT di atmosfera calcolate in compute, la luna e le stelle. WebGPU lo consente.

### Occlusione e riflessi in screen space

- `Scene.Rendering.ScreenSpace` guida gli stessi pass di `ScreenSpacePasses` del desktop. Un prepass scrive profondità, roughness bagnata e normali delle superfici opache. GTAO (`screen_gtao.frag`) e la traccia Hi-Z dei riflessi (`screen_reflections.frag`) girano a metà risoluzione. Un filtro 3 × 3 li fonde con la storia riproiettata e un upsample bilaterale li riporta a piena risoluzione.
- `AmbientOcclusion`, `OcclusionRadius` e `OcclusionStrength` scuriscono la luce ambiente delle superfici opache con il rimbalzo multiplo e l'occlusione speculare del desktop. `Reflections`, `ReflectionDistance` e `ReflectionThickness` sostituiscono la cubemap con la scena del frame precedente dove il raggio la trova, sfocata per mip secondo la roughness.
- Costanti e storia vengono da `ScreenSpaceHistory`, condiviso con il desktop. Uno script cambia le impostazioni a runtime: il frame dopo la storia riparte.
- Lo shader delle superfici legge 17 texture per stage, una più del minimo WebGPU. Il player chiede `maxSampledTexturesPerShaderStage` 17 e su un adattatore che non lo concede si ferma con un errore.
- La copia HDR che i riflessi leggono nel frame dopo resta nell'intervallo finito del half float, su web e desktop (`screen_reduce.frag`). Un pixel saturo non si propaga così di frame in frame attraverso le superfici che lo riflettono.
- `Rendering.RayTracing.Reflections` non ha effetto sul web: WebGPU non espone ray query né acceleration structure. I riflessi restano quelli in screen space.

### Testo nel mondo

- Il componente World Text (`WorldTextSettings`) crea lo stesso `WorldText` del desktop quando la scena si carica. Gli script lo trovano in `Scene.WorldTexts` e ne cambiano testo, colori, dimensione e orientamento a runtime. Il frame dopo li disegna.
- `WorldTextBatcher`, condiviso con `WorldTextRenderer`, prepara i glifi: per font, prima le etichette con test di profondità e poi quelle in primo piano, ciascun gruppo dal fondo verso la camera. Lo shader è `world_text.frag`: campo di distanza con contorno e ombra, poi nebbia esponenziale verso l'orizzonte con `Rendering.WorldTextFogDensity`. Come su desktop il testo si disegna dopo pioggia e neve e salta la nebbia volumetrica.
- Il font è l'Inter Regular della pagina, dove il desktop usa il primo font di sistema. L'atlante del campo di distanza si cuoce una volta per sessione, alla prima scena con testo, in circa un secondo di WASM.

### Acqua

- Il componente Water (`WaterSettings`) funziona come su desktop: rettangoli, cerchi, mesh del Mesh Renderer del nodo e oceano infinito, con acqua ferma, corrente con flow map e onde analitiche (`Gerstner` e `Stylized`). `App.GetWater(node)`, `App.WaterAt` e `App.SplashWater` restituiscono lo stesso `WaterBody` del desktop. Uno script cambia livello, impostazioni o forma a runtime e il frame successivo li disegna.
- I valori di ogni superficie arrivano allo shader da `WaterSurfaceUniforms`, condiviso con `WaterRenderer`. L'acqua si disegna dopo le superfici opache su una copia di colore HDR e profondità, con la rifrazione e l'assorbimento di Beer-Lambert, il fresnel, il riflesso del cielo, il sole, i riflessi delle luci puntiformi, la sponda sottile (`ShoreBlend`) e gli anelli della pioggia di `water_fragment.glsl`. Come su desktop salta la nebbia volumetrica.
- Con `ScreenReflections` e `Scene.Rendering.ScreenSpace.Reflections` attivi, l'acqua ferma e corrente entra nel prepass come superficie piatta e il pass SSR dei materiali la traccia. Lo shader dell'acqua piega poi la lettura con le increspature, come `water_fragment.glsl`.
- Le griglie delle increspature (128 × 128) avanzano a 120 passi al secondo con lo stesso compute di `water_ripple.comp`. La pioggia della scena attiva cade sull'acqua dove nulla la ripara, con lo stesso raycast verso l'alto del desktop sulle mesh dei Mesh Renderer e dei modelli. Il web non simula la copia CPU delle griglie (`RippleGrid.Step`): il WASM interpretato non regge 16.384 celle per passo. `WaterBody.GetHeight` quindi non include le increspature sul web.
- `WetShore` bagna il terreno attorno a rettangoli, cerchi e mesh con la maschera di `decal_surface.glsl` (fino a 32 maschere visibili per frame), come il decal che il desktop aggiunge per ogni specchio d'acqua.
- Non ancora portato, non usato da Vesper Lane: l'oceano `Realistic`, che sul desktop calcola lo spettro con FFT in compute. Sul web non si disegna e il player lo segnala una volta nel log. WebGPU lo consente.
- Il componente Ripple (`RippleSettings`) lascia un anello a ogni intervallo sull'acqua indicata o su quella sotto il nodo, come su desktop (`WebRipples`).
- Gli schizzi dei corpi che cadono in acqua (`BodySplashes`) seguono i corpi dinamici PhysX, che il browser non esegue.

### Post-processing

- Il player esegue la catena di `PostProcess.cs` con lo stesso ordine e la stessa matematica del desktop. Il bloom dimezza l'immagine HDR in cinque livelli e risale sommando ogni livello sfocato al precedente, poi all'immagine HDR con `Scene.Rendering.BloomStrength`. Il tone mapping applica `Exposure`, bilanciamento del bianco, saturazione, contrasto, la curva ACES di Narkowicz, vignettatura e grana di `tonemap.frag`. FXAA (`fxaa.frag`) lavora sull'immagine già mappata.
- I valori arrivano ogni frame da `Scene.Rendering` e `Scene.Rendering.PostProcessing` (`Contrast`, `Saturation`, `Temperature`, `Vignette`, `FilmGrain`, `Fxaa`), impacchettati da `PostUniforms` come sul desktop. Uno script li cambia a runtime e il frame successivo li usa.
- Tone mapping e FXAA scrivono attraverso viste sRGB, come la swapchain sRGB del desktop. Canvas2D resta sopra la catena.
- Prima del bloom, raggi del sole (`GodRayStrength`) e lens flare (`LensFlareStrength`) leggono una maschera a metà risoluzione del disco del sole e si sommano all'immagine HDR, come in `sun_mask.frag`, `god_rays.frag` e `lens_flare.frag`. La posizione del sole sullo schermo e la sfumatura quando esce dalla vista vengono da `SunScreen.Project`, condiviso con il desktop.
- Il desktop moltiplica l'esposizione per il fattore dell'ora del giorno (`TimeOfDay`). Il web non ha il cielo fisico, quindi usa `Exposure` così com'è.
- Non ancora portati, non usati da Vesper Lane: la profondità di campo richiede tre pass bokeh sulla profondità della scena. Il motion blur richiede il buffer di velocità, che il web non scrive. WebGPU li consente entrambi.
- `CustomPostProcessing` resta solo desktop: i pass sono shader GLSL compilati a runtime, e WebGPU accetta solo WGSL.

### Canvas2D

`App.Canvas` ha la stessa forma del desktop: `Size`, `Scale`, `Font`, `MeasureText`, `DrawText` con allineamento e a capo, `DrawRect`, `PushClip` e `PopClip`. L'impaginazione usa lo stesso codice del desktop (`CanvasGeometry`, `BakedFont`, `TextLayout`). Il player disegna i triangoli in un pass WebGPU dopo la catena di post-processing, su una vista sRGB della swapchain, così la fusione avviene in luce lineare come su desktop. Il font è Inter Regular, servito con la pagina insieme alla licenza OFL. Sul desktop il canvas usa il primo font di sistema, quindi la larghezza del testo può differire di poco. `DrawImage` e `DrawBlurredBackground` mancano: il browser non ha oggetti `Texture` né la cattura dello sfondo.

### Query CPU e controller cinematico

Assegna un `BodySettings` ai nodi da interrogare. `App.Physics.Raycast` restituisce il nodo più vicino con distanza in metri, punto, normale e UV per i triangoli. `OverlapSphere` restituisce i nodi che intersecano una sfera. Entrambe le API accettano una maschera di layer, un nodo da ignorare e l'opzione di includere i trigger.

Il backend usa box, sfere, capsule e triangoli della mesh indicata dalla chiave `Mesh` del Mesh Renderer del nodo. Per `ConvexMesh` usa i triangoli sorgente. L'overlap con una mesh testa la superficie triangolata. L'overlap con primitive scalate in modo non uniforme usa un raggio conservativo. Lo skinning deforma la mesh visibile, mentre le query usano la geometria di riposo.

`App.GetCharacter(node)` restituisce un `Vultured.Physics.CharacterController` con la forma del desktop: `Move(velocity, seconds)` restituisce lo spostamento fatto, `Jump()` accoda un salto, `IsGrounded`, `VerticalSpeed`, `Height` e `FootPosition` leggono lo stato, e assegnare `FootPosition` teletrasporta il personaggio. Con `Keyboard` attivo il player usa WASD e Spazio. Il controller usa l'origine del nodo come posizione dei piedi e combina passi discreti, overlap per gli ostacoli e raycast verso il suolo (`WebCharacter`). Supporta gravità, salto, scorrimento sugli assi e gradini fino a `StepOffset`, misurati dall'ultimo pavimento. `App.GetBody(node)` restituisce un `PhysicsBody` che legge e scrive `IsTrigger` e `Layer` del componente Body. La simulazione PhysX, i giunti, i contatti dinamici, gli sweep e le forze restano fuori dal backend: il browser non esegue PhysX. La scena Sandbox `web-queries` dimostra le stesse query CPU con rendering desktop.

### Audio e video

- `App.Audio`, `SoundBuffer` e `AudioSource` hanno la forma del desktop. `App.CreateSound(pcm)` e `App.PlaySound(sound, position, gain, loop)` creano voci Web Audio con `Gain`, `Pitch`, `Loop`, `Position`, `ReferenceDistance`, `MaxDistance`, `RolloffFactor`, `Play`, `Pause`, `Stop` e `IsPlaying`. Una voce con `Position` passa per un `PannerNode` HRTF. Il player calcola l'attenuazione con la legge inversa limitata di OpenAL (`AudioAttenuation`), perché il modello inverso di Web Audio non si ferma a `MaxDistance`.
- `App.PlaySoundEffect` riproduce WAV PCM 16 bit inclusi negli asset. `Node.Components.Audio` avvia una clip quando il componente entra in scena, con le stesse voci. Usa un WAV mono per una sorgente spaziale.
- Il browser tiene la pagina muta fino a un gesto: il primo clic o tasto nel canvas, o **Enable audio**, avvia l'audio. I loop avviati prima ripartono in quel momento. I suoni singoli chiesti prima del gesto vanno persi.
- Imposta `Node.Components.Video` su una mesh con UV. Il browser decodifica l'asset tramite `HTMLVideoElement` e carica il frame con `copyExternalImageToTexture`. Scegli un formato supportato dal browser, come WebM VP8. Usa `Autoplay`, `Loop` e `Volume` per controllare la riproduzione dal componente. Prima di **Enable audio** il video parte in modalità muta. Il WebM del campione deriva dal filmato della scena desktop `video`.

## Verifica il sito

L'export usa .NET 11 con i workload locali `wasm-tools` e `wasm-experimental`. Per pubblicare il runtime senza i contenuti di un progetto, esegui `dotnet publish src/Vultured.Web -c Release -warnaserror`. Il risultato si trova in `src/Vultured.Web/bin/Release/net11.0/browser-wasm/publish/site`. Per includere manifest, scene e pacchetto, usa `build_export`.

Con il server in esecuzione, ripeti lo smoke test Node.

```powershell
node tools/test-web.mjs artifacts/web-ext http://localhost:8080/ --precompressed
```

Il test esegue Mono WASM e i `Behaviour` per 800 frame. Verifica gli upload, la nebbia, la gradazione, l'occlusione ambientale, la pioggia, la pozzanghera con i riflessi e le nuvole attivate da script, la cottura dell'illuminazione ambiente, il testo nel mondo riscritto da script, il picking, la palette animata, le transizioni di scena, i componenti multimediali, la ricreazione delle risorse e l'avvio additivo. Con `--precompressed` verifica le rappresentazioni HTTP e somma i byte Brotli delle risorse di avvio.

Per provare il download su una rete lenta e instabile, servi l'export con `tools/serve-web-flaky.mjs` e ripeti il test senza `--precompressed`. Con `--gzip-encoding` il server manda le parti come la CDN di itch.io, con `Content-Encoding: gzip` e senza richieste parziali. Con `--gzip-twice` comprime di nuovo ogni file, come GitHub Pages.

```powershell
node tools/serve-web-flaky.mjs artifacts/web-ext --port 8090 --rate 500000 --drop 0.5 --lifetime 60
node tools/test-web.mjs artifacts/web-ext http://localhost:8090/
```

Il server divide 500.000 byte al secondo tra tutte le connessioni. Taglia a un byte casuale metà delle risposte oltre 1 MB e ogni risposta che dura più di 60 secondi, e accetta i range. Nel log registra ogni taglio e ogni ripresa. Il test Node scarica pacchetto e runtime con i retry della pagina. Per la pagina vera apri lo stesso indirizzo in Chrome.

### Checklist WebGPU

1. Apri `http://localhost:8080/?debug&profile`. Verifica che il canvas si aggiorni e che la console sia priva di errori WGSL e WebGPU.
2. Controlla l'ombra del cubo e del robot, il braccio animato, il rilievo della texture del cubo e il video nel pannello.
3. Fai clic su cubo e sfera, poi usa **L**. Verifica il cambio di emissione al clic e la variazione della luce puntiforme.
4. Abilita l'audio. Usa **A** per caricare e scaricare `Accent` e osserva la trasparenza e il ritorno dei contatori di risorse. Usa **R** con `Accent` carica e verifica che la scena riparta dalla configurazione iniziale.
5. In console, esegui `await vulturedWeb.readPixel()` per leggere un pixel del canvas. Esegui `vulturedWeb.loseDevice()` e verifica che la scena riprenda senza ricaricare la pagina. Ripeti il readback per verificare il nuovo dispositivo.
6. Leggi `vulturedWeb.stats()`. Con `timestamp-query` disponibile, `timings` riporta l'ultimo campione in millisecondi per shadow map, pass HDR, nebbia e post-processing.

## Dimensioni di samples/Web

Il trasferimento include i corpi Brotli delle risorse di avvio e le parti gzip di `game.pack`. Il confronto usa export Release dello stesso progetto prima e dopo l'estensione. Il pack nuovo include `Accent`, il robot e il filmato.

| Misura | Prima | Con l'estensione |
| --- | ---: | ---: |
| Trasferimento Brotli all'avvio | 2.051.493 byte | 2.136.690 byte |
| Risorse di avvio | 27 | 29 |

## Piano per le prossime fasi

- Automatizzare il readback su una macchina con WebGPU headless. Verificare i pass su più adapter.
- Valutare texture a blocchi per adapter compatibili e il download differito di asset di grandi dimensioni.
- Estendere la copertura di materiali e terreno. Valutare WebGL2 in base ai dispositivi da supportare.
