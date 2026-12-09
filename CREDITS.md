# Crediti

## Progetto
- Ideazione e direzione: l'autore del repository.
- Codice scritto con l'assistenza di Claude (Anthropic), indicato nei commit con la riga `Co-Authored-By`.

## Librerie e componenti di terze parti
L'elenco completo, con versioni e licenze, è in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md), generato da `tools/update-notices.ps1`.
La fisica usa NVIDIA PhysX 5 (BSD-3-Clause) tramite MagicPhysX di Cysharp e physx-sys di Embark Studios (MIT); le licenze sono in `licenses/`.
Il lettore video usa FFmpeg 8.1 (LGPL-3.0-or-later) come libreria condivisa e FFmpeg.AutoGen 8.1.0, binding C# di Ruslan Balanukhin.
L'audio usa OpenAL Soft 1.23.1 (LGPL-2.0-or-later) di Chris Robinson e contributori, dal pacchetto NuGet Silk.NET.OpenAL.Soft.Native 1.23.1. Lo ZIP e il Setup per Windows lo includono come `soft_oal.dll` separata e sostituibile, con il testo LGPL e l'offerta del sorgente in `licenses/portable-dependencies/`. [Sorgenti OpenAL Soft 1.23.1](https://github.com/kcat/openal-soft/tree/1.23.1).

Per Linux e macOS, `tools/build-native-unix.sh` compila le stesse sorgenti PhysX e le librerie condivise di FFmpeg 8.1 con licenza LGPL-2.1-or-later. [Sorgenti FFmpeg n8.1](https://github.com/FFmpeg/FFmpeg/tree/n8.1).

Il player web distribuisce il runtime .NET Mono `browser-wasm`, compilato con Emscripten. La pubblicazione include la licenza e gli avvisi del runtime in `licenses/dotnet/`. L'SDK .NET usa ILLink per il trimming e gli strumenti Static Web Assets per generare i file Brotli e gzip durante la pubblicazione.

La migrazione dei sorgenti C# dell'editor usa Roslyn (MIT) dall'SDK .NET. L'editor include i testi dell'SDK in `licenses/dotnet-sdk/`.

L'editor distribuisce Inter Regular e SemiBold (SIL OFL 1.1, rsms/inter via SqlCraft), JetBrains Mono Regular (SIL OFL 1.1) e Lucide (ISC, lucide-static 1.88.0). I testi delle licenze accompagnano i font. Il player web serve Inter Regular con `OFL-Inter.txt` per Canvas2D. [Inter](https://github.com/rsms/inter), [JetBrains Mono](https://github.com/JetBrains/JetBrainsMono), [Lucide](https://lucide.dev).

Il logo Vultured è un asset originale del progetto. L'icona Windows riproduce lo stesso SVG nelle risoluzioni da 16 a 256 pixel. Lo ZIP dell'editor include i testi di licenza del runtime .NET e delle dipendenze. Il [manifest del pacchetto portabile](licenses/portable/manifest.json) registra la provenienza dei testi integrativi e delle librerie native verificate.

L'installer Windows usa NSIS 3.13. I termini di licenza di NSIS e dei suoi compressori sono inclusi nella cartella `licenses/` dell'installazione. [NSIS 3.13](https://sourceforge.net/projects/nsis/files/NSIS%203/3.13/)

## Tecniche e riferimenti

- Le palette e i modelli dei widget dell'editor riprendono VectorCraft, PhotoCraft e craft-ui (MIT, ArtCraft Team e contributori) tramite SqlCraft. I testi MIT sono nella cartella `licenses/`.

- KTX2 e formati a blocchi per la distribuzione delle texture. [Specifica Khronos KTX2](https://registry.khronos.org/KTX/specs/2.0/ktxspec.v2.html) e [Khronos Data Format, sezioni S3TC, RGTC e BPTC](https://registry.khronos.org/DataFormat/specs/1.3/dataformat.1.3.html).
- Encoder BC7 in C# con stima degli estremi, raffinamento ai minimi quadrati e scelta del modo in base all'errore. Riferimenti per la ricerca sui modi e la disposizione dei bit. [Rich Geldreich, bc7enc](https://github.com/richgel999/bc7enc_rdo) e [specifica Microsoft BC7](https://learn.microsoft.com/en-us/windows/win32/direct3d11/bc7-format).
Algoritmi implementati a partire da descrizioni pubbliche, senza copiare codice:
- Il bake della navigazione riprende la rasterizzazione in un campo di altezze multistrato, il filtro per l’agente e la costruzione di regioni e contorni. [Recast Navigation di Mikko Mononen](https://github.com/recastnavigation/recastnavigation/blob/main/Docs/_1_Introduction.md).
- Il bake delle lightmap stima il trasporto diffuso con campionamento Monte Carlo. James T. Kajiya, [The Rendering Equation](https://doi.org/10.1145/15886.15902), SIGGRAPH 1986.
- Parallax occlusion mapping con passi dipendenti dall'angolo, raffinamento lineare e auto-ombreggiatura (Natalya Tatarchuk, [Dynamic Parallax Occlusion Mapping with Approximate Soft Shadows](https://doi.org/10.1145/1111411.1111423), I3D 2006)
- Tassellazione adattiva con fattori condivisi per bordo e scarto delle patch ([Tessellation](https://learn.microsoft.com/en-us/windows/win32/direct3d9/tessellation) e [Tessellation Stages](https://learn.microsoft.com/en-us/windows/desktop/direct3d11/direct3d-11-advanced-stages-tessellation), Microsoft)
- Conversione YCbCr in RGB secondo le matrici ITU-R BT.601 e BT.709, applicate da libswscale.
- Campiture, ombre nette e contorni per il cel shading (Decaudin, [“Cartoon-Looking Rendering of 3D-Scenes”](https://phildec.users.sourceforge.net/Research/Publis/RR-2919-en.pdf), rapporto INRIA 2919, 1996)
- Piano di clip obliquo per gli specchi piani, adattato alla profondità Vulkan 0…1. Eric Lengyel, [«Oblique View Frustum Depth Projection and Clipping»](https://terathon.com/lengyel/Lengyel-Oblique.pdf), 2005.
- BRDF Cook-Torrance con GGX, Smith e Fresnel di Schlick (Karis, "Real Shading in Unreal Engine 4", 2013)
- Il pass WebGPU riprende la BRDF GGX di `surface_lighting.glsl`. La shadow map usa percentage-closer filtering a 9 campioni. Reeves, Salesin e Cook, [Rendering Antialiased Shadows with Depth Maps](https://doi.org/10.1145/37402.37435), SIGGRAPH 1987.
- I pass del player web usano [WebGPU](https://www.w3.org/TR/webgpu/) e [WGSL](https://www.w3.org/TR/WGSL/). Il filmato VP8 di `samples/Web` deriva da `samples/Sandbox/Assets/video-signal.avi`.
- Clear coat dielettrico con visibilità di Kelemen e GGX anisotropico per metalli spazzolati. [Physically Based Rendering in Filament](https://google.github.io/filament/Filament.html)
- Sheen con distribuzione Charlie e compensazione dell'energia (Conty Estevez e Kulla, 2017). [Production Friendly Microfacet Sheen BRDF](https://fpsunflower.github.io/ckulla/data/s2017_pbs_imageworks_sheen.pdf)
- Iridescenza di un film sottile con serie di Airy e risposta spettrale XYZ (Belcour e Barla, 2017). [A Practical Extension to Microfacet Theory for the Modeling of Varying Iridescence](https://belcour.github.io/blog/research/publication/2017/05/01/brdf-thin-film.html)
- Diffusione sottosuperficiale con filtro separabile sul contributo diffuso e profilo RGB per la pelle (Jimenez et al., 2015). [Separable Subsurface Scattering](https://www.iryoku.com/separable-sss/)
- Tone mapping ACES nel renderer desktop e nel player web. [Approssimazione di Krzysztof Narkowicz](https://knarkowicz.wordpress.com/2016/01/06/aces-filmic-tone-mapping-curve/).
- Bloom a catena di downsample e upsample nel renderer desktop e nel player web (Jimenez, "Next Generation Post Processing in Call of Duty: Advanced Warfare", 2014)
- FXAA nel renderer desktop e nel player web, basato sulla descrizione di Lottes ("FXAA", NVIDIA, 2009): contrasto di luma, direzione del bordo, ricerca della fine del bordo e spostamento del campione
- Gradazione del colore (bilanciamento del bianco, saturazione, contrasto a potenza attorno al grigio medio 0,18), vignettatura e grana di pellicola con rumore da hash scritto da zero
- Cascaded shadow maps con suddivisione pratica e aggancio ai texel (Microsoft, "Cascaded Shadow Maps"; Zhang et al., Parallel-Split Shadow Maps)
- Sfumatura tra una cascata d'ombra e la successiva nell'ultimo tratto di ciascuna (esempio CSM di Microsoft, "Cascaded Shadow Maps"; Zhang et al., "Parallel-Split Shadow Maps on Programmable GPUs", GPU Gems 3, cap. 10)
- Mappe d'ombra puntiformi a sei viste (Philipp S. Gerasimov, GPU Gems, cap. 12). [Omnidirectional Shadow Mapping](https://developer.nvidia.com/gpugems/gpugems/part-ii-lighting-and-shadows/chapter-12-omnidirectional-shadow-mapping)
- Filtro delle mappe d'ombra a confronto percentuale (Reeves, Salesin e Cook, SIGGRAPH 1987). [Rendering Antialiased Shadows with Depth Maps](https://graphics.pixar.com/library/ShadowMaps/paper.pdf)
- Query di raggi per ombre e riflessi e compattazione dei BLAS. [Vulkan Guide, Ray Tracing](https://docs.vulkan.org/guide/latest/extensions/ray_tracing.html)
- Ombre campionate a un raggio per pixel con accumulo temporale e filtro spaziale guidato dalla geometria, ispirati a Schied et al. (2017). [Spatiotemporal Variance-Guided Filtering](https://research.nvidia.com/labs/rtr/publication/schied2017spatiotemporal/)
- DDGI con campi di irradianza e momenti di distanza tracciati da probe (Majercik, Guertin, Nowrouzezahrai e McGuire, 2019). [Dynamic Diffuse Global Illumination with Ray-Traced Irradiance Fields](https://jcgt.org/published/0008/02/01/)
- Riposizionamento e classificazione delle probe (Majercik, Marrs, Spjut e McGuire, 2021). [Scaling Probe-Based Real-Time Dynamic Global Illumination for Production](https://jcgt.org/published/0010/02/01/)
- Mappatura ottaedrica per gli atlanti delle probe (Cigolle et al., 2014). [Survey of Efficient Representations for Independent Unit Vectors](https://jcgt.org/published/0003/02/01/)
- Nuvole volumetriche con funzione di fase Henyey-Greenstein (Schneider, "The Real-Time Volumetric Cloudscapes of Horizon Zero Dawn", 2015)
- Rumore Perlin-Worley in texture 3D, marcia a passo adattivo e campionamento della luce in un cono (Schneider, "The Real-Time Volumetric Cloudscapes of Horizon Zero Dawn", 2015), con riproiezione temporale del volume (Hillaire, "Towards Unified and Physically-Based Volumetric Lighting in Frostbite", 2015)
- Cielo fisico e prospettiva aerea con LUT di trasmittanza, scattering multiplo, vista del cielo e volume di froxel (Hillaire, ["A Scalable and Production Ready Sky and Atmosphere Rendering Technique"](https://diglib.eg.org/items/8a3e5350-18b3-46bd-9274-3add5af88c75), 2020; Bruneton e Neyret, ["Precomputed Atmospheric Scattering"](https://diglib.eg.org/items/0af15b7c-795a-4cca-97d3-4cc9b99126e4), 2008)
- Nebbia volumetrica su griglia di froxel, con riproiezione temporale e integrazione della luce diffusa lungo il raggio (Wronski, "Volumetric Fog", SIGGRAPH 2014; Hillaire, "Physically Based and Unified Volumetric Rendering in Frostbite", SIGGRAPH 2015)
- Pioggia con scie, mappa di riparo, schizzi e pozzanghere increspate, ispirata a [Artist-Directable Real-Time Rain Rendering in City Environments](https://doi.org/10.1145/1185657.1185828) di Natalya Tatarchuk, SIGGRAPH 2006
- La mappa di riparo di pioggia e neve si legge con un filtro a confronto percentuale su 4x4 texel (Reeves, Salesin e Cook, SIGGRAPH 1987), con una tolleranza che segue il piano della superficie ricevente come il receiver plane depth bias (Isidoro, "Shadow Mapping: GPU-based Tips and Techniques", GDC 2006). Il rumore di neve e pozzanghere usa l'hash intero lowbias32 di Chris Wellons ([Prospecting for Hash Functions](https://nullprogram.com/blog/2018/07/31/), 2018)
- Suddivisione stocastica mediante spostamento del punto medio, adattata per fulmini e archi elettrici. Sulle spline, gli scostamenti sono riportati sul piano perpendicolare alla tangente del campione. Fournier, Fussell e Carpenter, [Computer Rendering of Stochastic Models](https://doi.org/10.1145/358523.358553), 1982
- God rays in screen space (Mitchell, GPU Gems 3, cap. 13)
- Clustered shading (Olsson, Billeter, Assarsson, "Clustered Deferred and Forward Shading", 2012; Persson, "Practical Clustered Shading", 2013), con fette di profondità esponenziali (Sousa e Geffroy, "The Devil is in the Details: idTech 666", 2016)
- Decal proiettati durante lo shading delle superfici, con liste per tile dello schermo e texture array. Il riferimento per l'applicazione prima delle luci è il sistema di decal di DOOM (2016). Tiago Sousa e Jean Geffroy, [«The Devil is in the Details: idTech 666»](https://www.advances.realtimerendering.com/s2016/Siggraph2016_idTech6.pdf#page=11), SIGGRAPH 2016.
- Attenuazione angolare delle luci spot (Filament, "Physically Based Rendering in Filament")
- Image-based lighting split-sum (Karis, "Real Shading in Unreal Engine 4", 2013), con importance sampling GGX e filtered importance sampling (Křivánek e Colbert, "Real-time Shading with Filtered Importance Sampling", 2008)
- Irradianza dell'ambiente (Ramamoorthi e Hanrahan, "An Efficient Representation for Irradiance Environment Maps", 2001)
- Fresnel che tiene conto della rugosità (Lagarde e de Rousiers, "Moving Frostbite to Physically Based Rendering", 2014)
- Bordo emissivo dell'ologramma con potenza dell'angolo radente, ispirato al termine Fresnel di Schlick discusso in Karis, "Real Shading in Unreal Engine 4", 2013
- Geomorphing del terreno tra livelli di dettaglio (de Boer, "Fast Terrain Rendering Using Geometrical MipMapping", 2000)
- Animazione e skinning lineare su GPU secondo la specifica glTF 2.0 (Khronos Group)
- Risposta agli urti con un modello articolato passivo o attuato e transizione verso una posa animata (Zordan, Majkowska, Chiu e Fast, [«Dynamic Response for Motion Capture Animation»](https://doi.org/10.1145/1186822.1073249), SIGGRAPH 2005)
- Pneumatici con la "magic formula" di Pacejka e slittamento combinato con il metodo di similitudine, cioè un'ellisse di attrito sullo slittamento normalizzato (Pacejka, "Tyre and Vehicle Dynamics", 2ª ed., 2006; Pacejka e Bakker, "The Magic Formula Tyre Model", 1992)
- Veicolo a raggi con sospensioni molla-smorzatore, barre antirollio e frizione, cambio e differenziale autobloccante come vincoli d'impulso sulla rotazione delle ruote (Marco Monster, "Car Physics for Games", 2003; schema del raycast vehicle di Bullet Physics, Coumans)
- Sterzo con geometria di Ackermann (Milliken e Milliken, "Race Car Vehicle Dynamics", 1995)
- Colore del corpo nero da temperatura in kelvin, approssimazione di Tanner Helland (2012)
- Kerning del testo dalla tabella GPOS dei font OpenType, con lookup di tipo 2 (formati 1 e 2) ed extension (specifica OpenType, "GPOS - Glyph Positioning Table", Microsoft)
- Campi di distanza con segno (SDF) per testo nel mondo, contorni e ombre (Chris Green, "Improved Alpha-Tested Magnification for Vector Textures and Special Effects", Valve, SIGGRAPH 2007)
- Intersezione raggio/AABB col metodo degli slab di Kay e Kajiya
- Fiamme come volume emissivo in ray marching con assorbimento di Beer-Lambert
- Terreno a chunk con geomipmapping (de Boer, "Fast Terrain Rendering Using Geometrical MipMapping", 2000) e gonne contro le crepe tra livelli di dettaglio (Ulrich, "Rendering Massive Terrains using Chunked Level of Detail Control", SIGGRAPH 2002)
- Rumore a gradiente di Perlin e fBm per generare le heightmap
- Fusione dei layer della splat map guidata dall'altezza delle texture, come nell'height lerp di Unreal e Uncharted
- Bump mapping dalle altezze con le derivate in screen space (Mikkelsen, "Bump Mapping Unparametrized Surfaces on the GPU", 2010)
- Campionamento Poisson disk (Bridson, "Fast Poisson Disk Sampling in Arbitrary Dimensions", 2007)
- Generazione GPU per tile, fili Bézier e raffiche per il prato denso. [Eric Wohllaib, "Procedural Grass in 'Ghost of Tsushima'", GDC 2021](https://gdcvault.com/play/1027033/)
- Regole e mappe del terreno per il piazzamento procedurale di specie vegetali. [Jaap van Muijden, "GPU-Based Run-Time Procedural Placement in 'Horizon: Zero Dawn'", GDC 2017](https://www.gdcvault.com/play/1024700/)
- Card ritagliate per i ciuffi distanti. [Kurt Pelzer, "Rendering Countless Blades of Waving Grass", GPU Gems, 2004](https://developer.nvidia.com/gpugems/gpugems/part-i-natural-effects/chapter-7-rendering-countless-blades-waving-grass)
- Hash PCG per generare variazioni stabili di piazzamento e colore. [Mark Jarzynski e Marc Olano, "Hash Functions for GPU Rendering", JCGT 2020](https://jcgt.org/published/0009/03/02/)
- Decodifica PNG secondo la specifica PNG (W3C, "Portable Network Graphics (PNG) Specification")
- Luci ad area rettangolari con linearly transformed cosines (Heitz, Dupuy, Hill, Neubelt, "Real-Time Polygonal-Light Shading with Linearly Transformed Cosines", SIGGRAPH 2016): solo il metodo; le tabelle sono ricavate da src/LtcBake per la BRDF del motore, e le luci con texture usano il "texture-filtered polygon" dello stesso articolo
- Distribuzione GGX (Walter, Marschner, Li, Torrance, "Microfacet Models for Refraction through Rough Surfaces", 2007) e termine di masking-shadowing di Smith (Heitz, "Understanding the Masking-Shadowing Function in Microfacet-Based BRDFs", JCGT 2014), usati per adattare le tabelle LTC
- Ottimizzazione del simplesso di Nelder e Mead ("A Simplex Method for Function Minimization", 1965) per l'adattamento delle tabelle LTC
- Light cookie: texture proiettate dalle luci spot come da un proiettore di diapositive e cube map per le luci puntiformi (projective texture mapping, Segal et al., "Fast Shadows and Lighting Effects Using Texture Mapping", SIGGRAPH 1992)
- Spline Catmull-Rom centripete (Yuksel, Schaefer, Keyser, "Parameterization and Applications of Catmull-Rom Curves", 2011), convertite in segmenti di Bézier cubici; lunghezza d'arco per quadratura di Gauss-Legendre
- Suddivisione delle curve strette dei nastri con Catmull-Rom centripeta (Yuksel, Schaefer, Keyser, [«Parameterization and Applications of Catmull-Rom Curves»](https://www.cemyuksel.com/research/catmullrom_param/), 2011)
- Dissolvenza dei nastri all'intersezione con la scena opaca, dalla differenza di profondità lineare (Cantlay, [«High-Speed, Off-Screen Particles»](https://developer.nvidia.com/gpugems/gpugems3/part-iv-image-effects/chapter-23-high-speed-screen-particles), GPU Gems 3, cap. 23)
- Frame a torsione minima lungo le curve con il metodo della doppia riflessione (Wang, Jüttler, Zheng, Liu, "Computation of Rotation Minimizing Frames", ACM Transactions on Graphics, 2008), con la torsione residua distribuita sulle curve chiuse
- Equazioni di easing di Robert Penner (da "Programming Macromedia Flash MX", 2002; si cita solo come riferimento per le forme delle curve, il codice è scritto da zero) e funzioni di temporizzazione CSS `cubic-bezier()` e `steps()` (W3C, "CSS Easing Functions Level 1")
- Curve di animazione con tangenti automatiche e limitate in modo da restare monotone (Fritsch e Carlson, "Monotone Piecewise Cubic Interpolation", 1980) e interpolazione di Hermite cubica
- Triangolazione dei tappi delle estrusioni con l'ear clipping (Eberly, "Triangulation by Ear Clipping", 2002)

- Intersezione raggio/triangolo di Möller e Trumbore ("Fast, Minimum Storage Ray-Triangle Intersection", Journal of Graphics Tools, 1997), usata dai raycast sulle mesh di `Scene.Raycast` e `MeshBvh`
- Gerarchia di volumi (BVH) per i raycast sui triangoli, costruita con la surface area heuristic a bin (16 bin per asse, come nel capitolo sui BVH di Pharr, Jakob e Humphreys, "Physically Based Rendering"; Wald, "On fast Construction of SAH-based Bounding Volume Hierarchies", 2007)
- Punto più vicino su triangolo e tra due segmenti (Ericson, "Real-Time Collision Detection", 2004, cap. 5) e AABB di una trasformazione affine (Arvo, "Transforming Axis-Aligned Bounding Boxes", Graphics Gems, 1990)
- Proiezione punto-segmento per selezionare le maniglie del collider in pixel e intersezione raggio-piano per il trascinamento (Ericson, "Real-Time Collision Detection", 2004, cap. 5).
- GUI: pannelli a nove sezioni (nine-slice) con angoli fissi e bordi che si allungano, come `border-image` (W3C, "CSS Backgrounds and Borders Module Level 3"); layout in due passaggi misura/disposizione con allineamento e margini, come in WPF (Microsoft, "Layout" nella documentazione di WPF); focus direzionale verso il widget più vicino nella direzione, sull'idea di "CSS Spatial Navigation" (W3C)

- Occlusione ambientale GTAO con integrale analitico all'orizzonte e approssimazione dei rimbalzi multipli (Jimenez et al., [“Practical Real-Time Strategies for Accurate Indirect Occlusion”](https://research.activision.com/publications/archives/atvi-tr-16-01practical-realtime-strategies-for-accurate-indirect-occlusion), 2016)
- Riflessi in screen space con attraversamento del raggio proiettato (McGuire e Mara, [“Efficient GPU Screen-Space Ray Tracing”](https://jcgt.org/published/0003/04/04/), 2014) e piramide di profondità Hi-Z con filtraggio del cono (Uludag, [“Hi-Z Screen-Space Cone-Traced Reflections”](https://www.oreilly.com/library/view/gpu-pro-5/9781482208641/chapter-39.html), GPU Pro 5, 2014)
- I riflessi a specchio dell'acqua ferma e corrente attraversano il raggio proiettato nella profondità opaca con lo stesso metodo di McGuire e Mara, a passi uniformi in pixel e con raffinamento binario. Gli anelli di pioggia procedurali sono anelli d'onda smorzati su una griglia con posizione casuale per cella, come lo shader delle pozzanghere della vetrina AfterTheStorm.
- Sfocatura separabile gaussiana e filtro dual Kawase a piramide (Kawase, [«Frame Buffer Postprocessing Effects in DOUBLE-S.T.E.A.L»](https://www.gdcvault.com/play/1022665/Frame-Buffer-Postprocessing-Effects-in), GDC 2003. Bjørge, [«Bandwidth-Efficient Rendering»](https://community.arm.com/cfs-file/__key/communityserver-blogs-components-weblogfiles/00-00-00-20-66/siggraph2015_2D00_mmg_2D00_marius_2D00_slides.pdf#page=24), SIGGRAPH 2015)
- Profondità di campo con cerchio di confusione firmato, raccolta del bokeh e composizione dei campi vicino e lontano (Jimenez, [«Next Generation Post Processing in Call of Duty: Advanced Warfare»](https://www.iryoku.com/next-generation-post-processing-in-call-of-duty-advanced-warfare/), SIGGRAPH 2014)
- Motion blur con vettori per pixel, riduzioni TileMax e NeighborMax, e ricostruzione pesata per profondità (McGuire, Hennessy, Bukowski e Osman, [«A Reconstruction Filter for Plausible Motion Blur»](https://casual-effects.com/research/McGuire2012Blur/index.html), I3D 2012)
- Oceano con onde di Gerstner pesate dallo spettro di Phillips, dispersione in acque profonde e schiuma dal determinante jacobiano (Tessendorf, "Simulating Ocean Water", SIGGRAPH 2001)
- Oceano spettrale a cascate con evoluzione di Tessendorf (SIGGRAPH 2001). Diffusione direzionale di Donelan, Hamilton e Hui (1985) e Banner (1990), ripresa da [Horvath, "Empirical Directional Wave Spectra for Computer Graphics", DigiPro 2015](https://doi.org/10.1145/2791261.2791267)
- Spettro per onde generate dal vento con fetch finito ([Hasselmann et al., rapporto JONSWAP, 1973](https://repository.tudelft.nl/record/uuid:f204e188-13b9-49d8-a6dc-4fb7c20562fc))
- Trasformata inversa in due assi con riordinamento Stockham ([Stockham, "High-Speed Convolution and Correlation", AFIPS 1966](https://doi.org/10.1145/1464182.1464209))
- Normali dell'acqua trasportate da una flow map con due fasi interpolate (Vlachos, Valve, "Water Flow in Portal 2", SIGGRAPH 2010)
- Vincoli elastici XPBD (Macklin, Müller e Chentanez, [«XPBD: Position-Based Simulation of Compliant Constrained Dynamics»](https://mmacklin.com/xpbd.pdf), 2016)
- Integrazione XPBD con un'iterazione per sottopasso (Macklin et al., [«Small Steps in Physics Simulation»](https://mmacklin.com/smallsteps.pdf), 2019)
- Corpi deformabili con vincoli tetraedrici di distanza e volume e superficie vincolata con coordinate baricentriche (Matthias Müller, [«Ten Minute Physics»](https://matthias-research.github.io/pages/tenMinutePhysics/index.html), episodi 10 e 12)
- Piegatura della stoffa con angoli diedri (Bridson, Marino e Fedkiw, [«Simulation of Clothing with Folds and Wrinkles»](https://www-graphics.stanford.edu/papers/cloth2003/), 2003)
- Vincoli di distanza dai punti di fissaggio (Kim, Chentanez e Müller, [«Long Range Attachments - A Method to Simulate Inextensible Clothing in Computer Games»](https://doi.org/10.2312/SCA/SCA12/305-310), 2012)

- Coordinate proiettive omogenee per campionare un'immagine e confrontare la profondità di una mappa d'ombra dal frustum del proiettore (Segal, Korobkin, van Widenfelt, Foran e Haeberli, [«Fast Shadows and Lighting Effects Using Texture Mapping»](https://doi.org/10.1145/142920.134071), SIGGRAPH 1992)

Aggiornare questa sezione quando si implementa una tecnica tratta da un articolo o da un talk.

## Asset
Tutti gli asset dei campioni sono generati da questo progetto; dettagli in THIRD_PARTY_NOTICES.md.
