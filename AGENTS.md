# Regole del progetto

Leggi README.md (in italiano) prima di lavorare: la sezione "Convenzioni" vale per ogni modifica.

- **Ogni feature si può pilotare da script.** Un `Behaviour` deve poterla creare, leggere, modificare e rimuovere a runtime tramite `Scene` o `App` (`AppServices`), senza passare da `Application` o `Renderer`. Le impostazioni per scena stanno in `Scene` (serializzate e modificabili nell'editor). Ogni feature nuova ha uno script `Behaviour` di esempio e un test che cambia lo stato da script e ne verifica l'effetto.
- Una scena demo per feature in `samples/Sandbox/Scenes`, registrata in `SceneRegistry` e inclusa in `tools/render-test.ps1` con la sua immagine di riferimento.
- Le impostazioni di ogni feature compaiono anche nell'editor (`src/Vultured.Editor`), seguendo gli inspector esistenti.
- Licenze e crediti: ogni dipendenza o binario nativo va in CREDITS.md e nelle note di `tools/update-notices.ps1`; le tecniche prese da articoli vanno in "Tecniche e riferimenti".
- Verifica prima di chiudere: `dotnet build Vultured.slnx` senza avvisi, `dotnet test Vultured.slnx` tutto verde, la scena per 300 frame con "validation errors: 0".
