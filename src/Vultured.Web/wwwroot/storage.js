/**
 * The save slots and settings of the game, in localStorage. setItem replaces a whole entry or, past the browser's quota
 * (about 5 MB per site), throws and keeps the old one. A browser that blocks storage, as some do for a game embedded in
 * another site, gets a store that lasts until the page closes.
 */
export function createStorage() {
    let store;
    try {
        store = window.localStorage;
        store.getItem("");
    } catch (error) {
        console.warn("The browser blocks storage for this page: saves and settings last until it closes.", error);
        const entries = new Map();
        store = {
            get length() { return entries.size; },
            key: index => [...entries.keys()][index],
            getItem: key => entries.get(key) ?? null,
            setItem: (key, text) => { entries.set(key, text); },
            removeItem: key => { entries.delete(key); },
        };
    }
    return {
        storageKeys: prefix => Array.from({ length: store.length }, (_, index) => store.key(index))
            .filter(key => key.startsWith(prefix)).map(key => key.slice(prefix.length)),
        storageRead: key => store.getItem(key),
        storageWrite: (key, text) => store.setItem(key, text),
        storageDelete(key) {
            const found = store.getItem(key) !== null;
            store.removeItem(key);
            return found;
        },
    };
}
