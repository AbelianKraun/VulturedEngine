# Prestazioni

Dove va il tempo di un frame, misurato con `tools/perf.ps1`. Lo script compila il Sandbox, lo avvia senza vsync e stampa mediana e 95° percentile di ogni passaggio GPU e di ogni fase CPU. I primi 60 frame non contano. Di default esegue `showcase`, `lighting`, `terrain`, `animation` e `weather`. Usa `-Scene animation` per misurare solo la scena con i contorni toon. Le misure storiche più sotto usano i nomi delle scene di allora, prima che fossero accorpate.

```powershell
tools/perf.ps1                          # Release, 3000 frame per scena
tools/perf.ps1 -Configuration Debug     # con i validation layer
tools/perf.ps1 -Markdown                # tabelle per questo file
```

Gli stessi numeri, come media mobile, sono nella finestra "Vultured" sotto "Timings (ms)", e la Sandbox li scrive in uscita (righe `timing:`).

## Come si misura

- **GPU**: timestamp query (`GpuProfiler`) attorno a ogni passata, letti quando lo slot del frame torna in uso, dopo l'attesa sulla sua fence: la lettura non blocca mai. `Frame` va dal primo all'ultimo comando del command buffer; `Sum of passes` è la somma delle passate. La differenza è il costo delle barriere tra una passata e l'altra.
- **CPU**: `Stopwatch` attorno alle fasi di `Application.Run` e `Renderer.DrawFrame`. `Frame (wall)` è il tempo tra l'inizio di due frame, cioè l'inverso degli FPS. `Wait for GPU` è l'attesa sulla fence del frame di due frame prima: se è grande, il limite è la GPU.
- I timestamp usano lo stage `ALL_COMMANDS`: ognuno aspetta la fine dei comandi precedenti, ma non impedisce a quelli successivi di partire. Al confine tra due passate un po' di tempo può finire su quella precedente (vedi le nuvole sotto). Il costo affidabile di una passata è la differenza del `Frame` GPU con la passata accesa e spenta.

## Misura dopo l'integrazione

La misura dopo i sette merge, il 6 dicembre 2026, usa `pwsh tools/perf.ps1 -Markdown` in Release su NVIDIA GeForce RTX 3060 e Intel Core i5-13600KF, con .NET SDK 11.0.100. Il present mode era `PresentModeImmediateKhr`, con vsync disattivato. Tutte e cinque le scene hanno completato 3000 frame con codice di uscita 0. La tabella riporta mediana e p95 in millisecondi per una prova per scena. Lo script scarta i primi 60 frame e raccoglie 2938 campioni GPU per i passaggi eseguiti ogni frame.

| Voce | `showcase` | `lights` | `terrain` | `toon` | `weather` |
|---|---:|---:|---:|---:|---:|
| CPU Frame (wall) | 0,873 / 2,140 | 1,147 / 2,850 | 3,515 / 5,074 | 1,801 / 3,295 | 1,662 / 3,891 |
| CPU Wait for GPU | 0,231 / 0,997 | 0,233 / 1,173 | 1,605 / 3,016 | 0,627 / 1,761 | 0,552 / 1,597 |
| CPU Uniforms, light clusters | 0,093 / 0,264 | 0,142 / 0,646 | 0,060 / 0,132 | 0,106 / 0,306 | 0,060 / 0,197 |
| CPU Terrain prepare | 0,001 / 0,002 | 0,001 / 0,002 | 0,290 / 0,451 | 0,003 / 0,015 | 0,003 / 0,016 |
| GPU Frame | 0,726 / 1,740 | 0,850 / 1,727 | 3,494 / 4,618 | 1,789 / 2,688 | 1,418 / 2,566 |
| GPU Opaque | 0,290 / 0,951 | 0,413 / 1,094 | 0,005 / 0,005 | 0,260 / 0,904 | 0,157 / 0,402 |
| GPU Terrain |  |  | 0,735 / 1,551 | 0,402 / 1,092 | 0,396 / 1,029 |
| GPU Grass |  |  | 0,371 / 1,044 | 0,000 / 0,000 | 0,000 / 0,000 |
| GPU Vegetation |  |  | 0,253 / 0,882 | 0,000 / 0,000 | 0,000 / 0,000 |
| GPU Cloud march | 0,102 / 0,138 | 0,098 / 0,104 | 0,148 / 0,161 |  | 0,171 / 0,183 |
| GPU Cloud temporal | 0,013 / 0,018 | 0,012 / 0,215 | 0,016 / 0,602 |  | 0,014 / 0,642 |
| GPU Sky composite | 0,011 / 0,015 | 0,011 / 0,015 | 0,017 / 0,025 | 0,008 / 0,010 | 0,026 / 0,036 |
| GPU Fog scattering |  |  |  | 0,179 / 0,691 | 0,129 / 0,144 |
| GPU Fog integration |  |  |  | 0,028 / 0,044 | 0,028 / 0,043 |
| GPU Screen surface prepass |  |  |  | 0,074 / 0,083 |  |
| GPU Inverted hull outlines |  |  |  | 0,004 / 0,361 |  |
| GPU Screen outlines |  |  |  | 0,050 / 0,056 |  |
| GPU Weather occlusion |  |  |  |  | 0,023 / 0,027 |
| GPU Precipitation and electric arcs |  |  |  |  | 0,019 / 0,022 |
| GPU Bloom | 0,095 / 0,322 | 0,097 / 0,100 | 0,097 / 0,112 | 0,095 / 0,324 | 0,095 / 0,096 |

La mediana di `Frame (wall)` supera quella di `GPU Frame` in tutte le scene. La mediana di `Wait for GPU` va da 0,231 ms in `showcase` a 1,605 ms in `terrain`. In `toon` erano attivi sia inverted hull sia Sobel. In `weather` erano attivi nebbia, precipitazioni e archi.

## Sandbox dopo i merge dell'editor

`pwsh tools/perf.ps1 -Markdown` ha completato 3000 frame per scena in Release su RTX 3060 con .NET SDK 11.0.100. Le cinque esecuzioni usano `PresentModeImmediateKhr` e la risoluzione di 1280×720. I valori sono in millisecondi, come mediana e p95.

| Scena | Frame CPU, mediana / p95 | Frame GPU, mediana / p95 |
|---|---:|---:|
| `showcase` | 0,721 / 0,985 | 0,699 / 0,955 |
| `lights` | 0,830 / 1,405 | 0,804 / 1,058 |
| `terrain` | 2,493 / 3,413 | 2,446 / 2,992 |
| `toon` | 1,365 / 1,790 | 1,347 / 1,726 |
| `weather` | 1,364 / 2,020 | 1,346 / 1,702 |

## Scene e App affiancate

Usa il progetto di esempio creato da `init` e avvia l'editor con `--play-on-start --frames 300 --validation`. Le prove alternano le tre build. Usano la stessa scena, 1440×880, MSAA 4× e `PresentModeFifoKhr`. Ogni prova completa 300 frame di Play con zero errori Vulkan e conserva 238 campioni GPU dopo il riscaldamento.

| Build dell'editor | Prove | Mediana di `Views` (ms) | Minimo e massimo delle mediane (ms) |
|---|---:|---:|---:|
| Solo `edlayout`, Debug | 5 | 0,534 | 0,531–0,592 |
| Integrazione finale, Debug | 5 | 0,543 | 0,538–0,659 |
| Integrazione finale, Release | 5 | 0,620 | 0,514–0,638 |

Il valore storico di 64,6 ms in Debug non si è riprodotto sul commit di `edlayout`. I 1,06 ms riportati da `edcomponents` provengono da una misura distinta. La fase GPU `Views` è delimitata da timestamp nello stesso command buffer e la composizione ImGui ha una voce propria. `Wait for GPU` misura un'attesa sul thread CPU. Nelle prove Debug tipiche il frame completo dura circa 6 ms con presentazione FIFO.

`ViewTexture.Resize` riusa il target quando le dimensioni restano uguali. Il renderer riusa profondità e post-processing della vista quando l'estensione resta uguale. La prova Debug a due viste ha contato 152–153 allocazioni GPU totali in 300 frame su `edlayout`, incluse quelle di avvio. Il valore storico rimane senza una causa dimostrata.

## Ray tracing e DDGI

```powershell
pwsh tools/perf.ps1 -Scene raytracing -Frames 3000 -Markdown
```

Due misure Release del 6 dicembre 2026 su NVIDIA GeForce RTX 3060, a 1280×720 con MSAA 4× e `PresentModeImmediateKhr` (vsync spento). La camera era ferma e i due oggetti erano animati. Erano attivi ombre RT del sole e della luce puntiforme, riflessi RT con fallback SSR e 196 probe DDGI con 64 raggi per probe. Ogni prova ha completato 3000 frame con uscita 0.

| Passaggio GPU | Prova 1, mediana / p95 (ms) | Prova 2, mediana / p95 (ms) |
|---|---:|---:|
| Costruzione BLAS (avvio) | 0,018 / 0,292 | 0,017 / 0,297 |
| Compattazione BLAS (avvio) | 0,029 / 0,029 | 0,029 / 0,029 |
| Refit BLAS | 0,018 / 0,021 | 0,012 / 0,022 |
| Costruzione TLAS | 0,050 / 0,056 | 0,051 / 0,057 |
| Prepass di profondità e normali | 0,045 / 0,051 | 0,045 / 0,050 |
| Raggi delle ombre RT | 0,250 / 1,514 | 0,246 / 1,514 |
| Filtro delle ombre RT | 0,185 / 1,453 | 0,181 / 1,442 |
| Tracciamento e shading dei riflessi RT | 0,168 / 1,427 | 0,168 / 1,431 |
| Tracciamento e aggiornamento probe DDGI | 0,037 / 0,046 | 0,030 / 0,043 |
| Illuminazione delle superfici opache | 0,507 / 1,824 | 0,525 / 1,839 |
| Frame GPU | 3,189 / 4,534 | 3,217 / 4,573 |

Le righe BLAS di avvio hanno rispettivamente due campioni di costruzione e uno di compattazione per prova. Le fasi a regime escludono i primi 60 campioni e il frame GPU ha 2938 campioni per prova. La lettura delle probe e la composizione di ombre e riflessi rientrano nella riga delle superfici opache. Le mediane del frame CPU nelle due prove sono 3,375 e 3,473 ms, con 2,703 e 2,671 ms in attesa della GPU. I p95 delle ombre e dei riflessi si sono ripetuti in entrambe le prove.

La scena Debug ha anche completato 300 frame con i validation layer e zero errori. Le scene `skinning` e `cloth`, avviate con `--rt-geometry`, hanno esercitato il refit dei BLAS con lo stesso esito.

## Frame rate di water

Il confronto Release alterna cinque prove da 600 frame per scena e present mode. Lo script scarta i primi 60 frame. Tutte le prove hanno completato i frame richiesti con codice di uscita 0. La tabella riporta la mediana delle mediane e il minimo e massimo tra prove, in millisecondi. Gli FPS stimati sono il reciproco del tempo di frame.

| Scena | Present mode | Frame CPU (ms) | Frame GPU (ms) | Water, opaque inputs (ms) | FPS stimati |
|---|---|---:|---:|---:|---:|
| `water` | FIFO | 6,064 (3,835–9,768) | 1,086 (0,775–1,159) | 0,329 (0,234–0,353) | 165 |
| `water` | Immediate | 0,685 (0,651–0,823) | 0,673 (0,640–0,692) | 0,199 (0,197–0,210) | 1460 |
| `showcase` | FIFO | 6,053 (3,986–8,389) | 0,892 (0,786–1,609) |  | 165 |
| `showcase` | Immediate | 0,754 (0,691–0,779) | 0,687 (0,679–0,714) |  | 1326 |

Con FIFO la mediana di `water` è vicina a 165 FPS, come `showcase`. Con Immediate entrambe le scene superano 1000 FPS e la mediana del tempo GPU di `water` rimane sotto 1 ms. Il tempo in più con FIFO è dovuto all'attesa della presentazione. Il precedente valore di 60 FPS non si è riprodotto.

## Macchina e condizioni delle misure storiche

- 5 dicembre 2026, Windows 11 Pro 10.0.26300
- NVIDIA GeForce RTX 3060, driver 32.0.16.2140; Intel Core i5-13600KF; 40 GB di RAM
- .NET SDK 11.0.100
- Finestra 1280x720 (DPI di sistema 96, quindi framebuffer 1280x720), MSAA 4x, camera e animazioni di default della Sandbox
- Release: validation layer spenti (la Sandbox li accende solo con `#if DEBUG`). Debug: validation layer accesi, codice .NET non ottimizzato
- 3000 frame per scena (2940 contati). Release ripetuto 3 volte: il `Frame` GPU varia di meno di 0,04 ms tra le esecuzioni.

## Risultati storici (mediana, ms)

| Voce | Default Release | Default Debug | Terreno Release | Terreno Debug |
|---|---:|---:|---:|---:|
| **CPU Frame (wall)** | **2,41** | **3,72** | **5,05** | **5,05** |
| CPU Wait for GPU | 1,73 | 0,04 | 4,52 | 3,16 |
| CPU Update, UI | 0,04 | 0,08 | 0,04 | 0,04 |
| CPU Uniforms, light clusters | 0,29 | 2,32 | 0,01 | 0,04 |
| CPU Cull, batch, particles | 0,03 | 0,08 | 0,00 | 0,00 |
| CPU Terrain prepare | 0,00 | 0,00 | 0,10 | 0,72 |
| CPU Record commands | 0,10 | 0,89 | 0,14 | 0,80 |
| CPU Submit + Present | 0,12 | 0,20 | 0,19 | 0,20 |
| **GPU Frame** | **2,25** | **2,23** | **4,99** | **5,01** |
| GPU Shadow 0 / 1 / 2 / 3 | 0,04 / 0,02 / 0,01 / 0,01 | uguale | 0,14 / 0,21 / 0,23 / 0,18 | uguale |
| GPU Opaque | 0,44 | 0,43 | 0,01 | 0,01 |
| GPU Terrain | | | 0,52 | 0,54 |
| GPU Grass | | | 0,24 | 0,24 |
| GPU Vegetation | | | 0,41 | 0,41 |
| GPU Sky, clouds | 1,12 | 1,11 | 2,53 | 2,50 |
| GPU Transparent | 0,38 | 0,38 | 0 | 0 |
| GPU Flames | 0,04 | 0,04 | 0 | 0 |
| GPU Particles, MSAA resolve | 0,06 | 0,06 | 0,04 | 0,04 |
| GPU Bloom | 0,10 | 0,10 | 0,10 | 0,10 |
| GPU Tone map | 0,02 | 0,02 | 0,02 | 0,02 |
| GPU Canvas 2D + ImGui | 0,00 | 0,00 | 0,00 | 0,00 |
| GPU Sum of passes | 2,25 | 2,22 | 4,99 | 5,00 |

IBL è 0 in mediana: si rigenera solo ogni tanto. God rays e lens flare non compaiono perché con la camera di default il sole è fuori dallo schermo e le passate vengono saltate. I valori di p95 sono nell'output dello script.

## Cosa limita ogni scena

- **Default, Release: GPU** (~415 FPS). Il frame dura 2,41 ms, la GPU 2,25 ms, e la CPU passa 1,73 ms ad aspettarla. Il lavoro CPU vero è circa 0,7 ms.
- **Default, Debug: CPU** (~270 FPS). La GPU lavora come in Release (2,23 ms) ma la CPU non aspetta quasi mai (0,04 ms). Il costo sta nell'assegnazione delle 104 luci ai cluster (2,32 ms contro 0,29 in Release: codice non ottimizzato) e nella registrazione dei comandi (0,89 ms contro 0,10: i validation layer controllano ogni chiamata).
- **Terreno, Release e Debug: GPU** (~200 FPS). Il frame dura quanto il `Frame` GPU (5,05 contro 4,99 ms); in Debug la CPU sale (preparazione del terreno 0,72 ms, registrazione 0,80 ms) ma resta sotto la GPU.

## Nuvole prima dell'ottimizzazione

Nelle misure storiche le nuvole erano la passata più costosa in entrambe le scene. La prova con `CloudCoverage = 0` ha usato 1500 frame in Release. La colonna "con nuvole" riporta la mediana delle tre esecuzioni sopra.

| | GPU Frame con nuvole | senza | differenza | Sky senza nuvole |
|---|---:|---:|---:|---:|
| Default | 2,25 | 1,11 | 1,14 | 0,01 |
| Terreno | 4,99 | 1,84 | 3,15 | 0,01 |

Nel terreno le nuvole costano quindi circa il 63% del frame GPU. La differenza supera il calo di `Sky, clouds` (2,51 ms) perché anche `Vegetation` scende da 0,41 a 0,12 ms, pur senza leggere le nuvole: è il cielo che parte mentre la vegetazione finisce e ne allunga la coda (vedi "Come si misura"; ipotesi, non provata con una barriera).

Il vecchio `clouds.glsl` faceva 24 passi per pixel di cielo a piena risoluzione, ciascuno con fino a cinque ottave di value noise e quattro campioni verso il sole da tre ottave.

## Nuvole a un quarto dei pixel

La marcia gira a 640×360 con framebuffer di 1280×720. Scrive radianza e trasmittanza in RGBA16F e una distanza rappresentativa in R32F. La passata temporale riproietta usando la matrice del fotogramma precedente e lo spostamento del vento, scarta i campioni incompatibili e limita i colori all'intorno corrente. Il compositing usa la profondità degli opachi per ricostruire il cielo lungo le silhouette, anche con MSAA.

Le texture 3D Perlin-Worley (128³) e Worley (32³) sono generate sulla CPU all'avvio e riutilizzate per tutta la durata del processo. La marcia raddoppia il passo nello spazio vuoto, termina quando la trasmittanza scende sotto 0,02 e usa due campioni in un cono verso il sole. La cubemap IBL usa le stesse texture e 16 passi, con un offset spaziale fisso per le sue sei facce.

A 1280×720 i target delle nuvole occupano 7,03 MiB di dati, più 2,03 MiB per i due volumi R8 sulla GPU, al netto dell'allineamento Vulkan.

Il confronto usa `pwsh tools/perf.ps1 -Markdown` in Release, su RTX 3060, a 1280×720 con MSAA 4× e senza vsync. Entrambe le versioni usano la stessa DLL PhysX e le stesse scene. Lo script esclude i primi 60 dei 3000 frame per scena. Il costo del cielo aggiornato è la somma delle mediane di `Cloud march`, `Cloud temporal` e `Sky composite`. La generazione delle texture all'avvio è fuori dalla misura.

Tre coppie di esecuzioni alternate. Ogni cella riporta la mediana delle tre mediane e, dove disponibile, la mediana dei tre p95, in millisecondi.

| Passata GPU | Default prima | Default dopo | Terreno prima | Terreno dopo |
|---|---:|---:|---:|---:|
| Frame | 3,547 / 4,188 | 2,849 / 3,353 | 4,915 / 5,654 | 2,296 / 2,709 |
| Opaque | 1,754 / 2,143 | 1,755 / 2,087 | 0,005 / 0,005 | 0,004 / 0,005 |
| Vegetation | | | 0,389 / 0,462 | 0,215 / 0,223 |
| Sky, clouds | 0,892 / 1,155 | | 2,585 / 3,077 | |
| Cloud march | | 0,102 / 0,109 | | 0,134 / 0,151 |
| Cloud temporal | | 0,012 / 0,013 | | 0,016 / 0,017 |
| Sky composite | | 0,012 / 0,025 | | 0,017 / 0,018 |
| **Totale cielo e nuvole** | **0,892** | **0,126** | **2,585** | **0,167** |
| IBL | 0,000 / 0,000 | 0,000 / 0,000 | 0,000 / 0,000 | 0,000 / 0,000 |

Il tempo del cielo con le nuvole si riduce di **7,1×** nella scena di default e di **15,5×** sul terreno. Tra le tre esecuzioni il totale varia da 0,890 a 0,893 ms prima e da 0,126 a 0,127 ms dopo in default, e da 2,558 a 2,591 ms prima e da 0,163 a 0,168 ms dopo sul terreno. La sovrapposizione tra passate descritta sopra può spiegare parte del calo di `Vegetation`. Il tempo `Frame` include anche le transizioni introdotte per leggere la profondità. Gli aggiornamenti della cubemap IBL sono sporadici e il loro costo è fuori da mediana e p95.

## Altre osservazioni

- `Transparent` costa 0,38 ms per due lastre di vetro, quasi quanto tutti gli opachi (0,44 ms). Ipotesi: coprono molti pixel vicino alla camera e ogni pixel fa lo shading completo (100+ luci in cluster, IBL) con blending su MSAA 4x. Non verificato.
- `Particles, MSAA resolve` ha un p95 di circa 0,43 ms anche nel terreno, dove le particelle sono zero: il picco viene dalla fine del rendering (resolve MSAA) circa un frame su 20. Causa non indagata.
- `Uniforms, light clusters` in Release ha un p95 di 1,4 ms in due esecuzioni su tre (0,35 nella terza). Ipotesi: codice JIT non ancora ottimizzato (tiered compilation) nei primi secondi. Non verificato.

## Cosa non è misurato

- Solo una risoluzione (1280x720) e una camera per scena; nel terreno la camera si muove, quindi le ombre e il terreno variano tra un frame e l'altro (p95 fino a 0,6 e 0,9 ms).
- Frequenze di clock della GPU non fissate: senza vsync la scheda resta in boost, con vsync i tempi per passata possono essere più lunghi.
- Nessun confronto con un profiler esterno (Nsight, RenderDoc).
