# Regole del progetto

Leggi README.md (in italiano) prima di lavorare: la sezione "Convenzioni" vale per ogni modifica.

- **Ogni feature si può pilotare da script.** Un `Behaviour` deve poterla creare, leggere, modificare e rimuovere a runtime tramite `Scene` o `App` (`AppServices`), senza passare da `Application` o `Renderer`. Le impostazioni per scena stanno in `Scene` (serializzate e modificabili nell'editor). Ogni feature nuova ha uno script `Behaviour` di esempio e un test che cambia lo stato da script e ne verifica l'effetto.
- Ogni feature ha una postazione in una scena demo di `samples/Sandbox/Scenes`: aggiungila alla scena del suo gruppo (materials, surfaces, lighting, reflections, post, atmosphere, weather, water, terrain, physics, actors, vehicles, animation, ui, scripting) e crea una scena nuova solo se non ci sta. La scena è registrata in `SceneRegistry` e inclusa in `tools/render-test.ps1` con la sua immagine di riferimento. Testi, descrizioni e log delle scene sono in inglese.
- Le impostazioni di ogni feature compaiono anche nell'editor (`src/Vultured.Editor`), seguendo gli inspector esistenti.
- Changelog: ogni modifica visibile a chi usa il motore va in `CHANGELOG.md` sotto **Unreleased**. Prima di creare un tag, rinomina quella sezione con la versione e la data: il job `release` la pubblica come note della release (`tools/release-notes.sh`) e si ferma se manca.
- Licenze e crediti: ogni dipendenza o binario nativo va in CREDITS.md e nelle note di `tools/update-notices.ps1`; le tecniche prese da articoli vanno in "Tecniche e riferimenti".
- Verifica prima di chiudere: `dotnet build Vultured.slnx` senza avvisi, `dotnet test Vultured.slnx` tutto verde, la scena per 300 frame con "validation errors: 0".
