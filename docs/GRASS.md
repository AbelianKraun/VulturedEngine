# Erba su terreno

| Tecnica | Costo e resa |
| --- | --- |
| Ghost of Tsushima | Genera i fili per tile in compute e costruisce la sagoma dei fili con curve di Bézier. La geometria conserva parallasse e silhouette, con un costo che cresce con il numero di vertici. [Eric Wohllaib, GDC 2021](https://gdcvault.com/play/1027033/) |
| Horizon Zero Dawn | Genera il piazzamento intorno al giocatore con regole e dati del terreno. Le mappe permettono di distribuire e colorare le specie senza salvare ogni istanza. [Jaap van Muijden, GDC 2017](https://www.gdcvault.com/play/1024700/) |
| Shell e fin | Le shell campionano strati paralleli al terreno. Le fin danno volume alla silhouette radente. Più shell aumentano l'overdraw e richiedono attenzione sui pendii. [Lengyel et al., I3D 2001](https://doi.org/10.1145/364338.364407) |
| Card e billboard | Una card ritagliata può rappresentare più fili con due triangoli. In primo piano il piano della card diventa visibile durante il movimento della camera. [Kurt Pelzer, GPU Gems](https://developer.nvidia.com/gpugems/gpugems/part-i-natural-effects/chapter-7-rendering-countless-blades-waving-grass) |
| Campi di impostori | Una funzione di texture bidirezionale e una mappa di profondità campionano un ciuffo da più viste e direzioni di luce. Conservano parte della silhouette e della risposta alla luce a distanza, al costo della memoria per i campioni. [Real-time Rendering of Realistic-looking Grass, Eurographics 2005](https://static.aminer.org/pdf/PDF/000/236/343/real_time_rendering_of_realistic_looking_grass.pdf) |

Il renderer denso usa regole di piazzamento per tile e tre rappresentazioni. I fili vicini sono curve di Bézier campionate in quattro sezioni. A media distanza due segmenti approssimano la curva. In lontananza una card orientata verso la vista ritaglia più fili. Una soglia casuale stabile per candidato distribuisce il cambio di LOD lungo una fascia di transizione. Le card condividono colore e illuminazione con i fili geometrici.

Il compute shader scarta le tile fuori dal frustum, oltre la distanza impostata o dietro la profondità opaca del frame corrente. La piramide Hi-Z conserva la profondità massima e verifica l'intera proiezione della tile. Nei riflessi planari il renderer usa distanza e frustum. La GPU compatta le istanze per LOD e scrive i tre comandi indiretti. Ogni card distante rappresenta tre fili. Il contatore nella UI riporta le istanze per LOD lette dai comandi indiretti quando termina il frame.

La griglia del calpestio è condivisa dalle viste. Ogni cella accumula la piega più forte lungo il tratto percorso da una sorgente e recupera con decadimento esponenziale. La densità e i colori dipendono da mappe e hash deterministici. Quando si raggiunge il budget di istanze, l'ordine di esecuzione dei gruppi GPU determina quali candidati entrano nel budget.

## Misura su RTX 3060

`pwsh tools/perf.ps1 -Scene grass-field -Width 1920 -Height 1080 -Frames 600` (la scena `grass-field` è ora la postazione del prato nella scena `terrain`) ha registrato 538 campioni GPU utili in Release, con VSync disattivato. La scena ha inviato 22.187 fili vicini, 84.508 fili medi e 141.893 card ai draw indiretti, per 248.588 istanze dopo il culling in compute.

| Pass GPU | Mediana (ms) | p95 (ms) |
| --- | ---: | ---: |
| Calpestio | 0,025 | 0,046 |
| Profondità degli occlusori | 0,226 | 0,465 |
| Riduzione Hi-Z | 0,052 | 0,058 |
| Generazione e culling | 0,245 | 0,460 |
| Draw dell'erba | 0,947 | 1,394 |

La somma delle mediane è 1,495 ms. La mediana dell'intero frame GPU è 3,891 ms. A 1920×1080 l'ultimo campione Hi-Z ha scartato zero tile. Il test a 1280×720 ha scartato due tile dalla stessa inquadratura. Il budget supporta fino a 1,8 milioni di istanze per vista. La misura riguarda la configurazione della demo.
