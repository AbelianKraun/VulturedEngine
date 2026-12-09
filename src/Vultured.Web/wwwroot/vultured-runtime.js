import { dotnet } from "./_framework/dotnet.js";

const parallelParts = 4;
const attemptsWithoutProgress = 5;
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));

class HttpError extends Error {
    constructor(url, status) {
        super(`${url.pathname}: HTTP ${status}`);
        this.status = status;
    }
}

// Timeouts, throttling and server errors can pass; any other status means the file is missing or forbidden.
const transient = error => !(error instanceof HttpError) || error.status === 408 || error.status === 429 || error.status >= 500;

function concat(chunks, length) {
    const bytes = new Uint8Array(length);
    let offset = 0;
    for (const chunk of chunks) {
        bytes.set(chunk, offset);
        offset += chunk.length;
    }
    return bytes;
}

/**
 * Reads a whole file over a connection that may drop. A body cut short resumes with a Range request, or starts over when
 * the server ignores the range or encoded the body; failed requests back off. After five failures in a row without new
 * bytes it awaits `retry(error)`, which resolves when the user asks to try again; without `retry` it throws.
 * `received(bytes)` counts the bytes as they arrive, negative when they are thrown away.
 */
async function download(path, { retry, received, cache, size } = {}) {
    const url = new URL(path, import.meta.url);
    const chunks = [];
    let length = 0;
    let resumable = false;
    let failures = 0;
    for (;;) {
        let gained = 0;
        try {
            if (length && !resumable) {
                received?.(-length);
                chunks.length = length = 0;
            }
            const response = await fetch(url, { cache, headers: length ? { Range: `bytes=${length}-` } : {} });
            if (!response.ok) throw new HttpError(url, response.status);
            if (length && !(response.status === 206 && response.headers.get("content-range")?.startsWith(`bytes ${length}-`))) {
                received?.(-length);
                chunks.length = length = 0;
            }
            resumable = !response.headers.get("content-encoding");
            const reader = response.body.getReader();
            for (let read; !(read = await reader.read()).done;) {
                chunks.push(read.value);
                length += read.value.length;
                gained += read.value.length;
                received?.(read.value.length);
            }
            if (size === undefined || length === size) return concat(chunks, length);
            if (length > size) {
                resumable = false;
                throw new Error(`received ${length} bytes instead of ${size}`);
            }
            throw new Error(`the connection closed after ${length} of ${size} bytes`);
        } catch (error) {
            if (!transient(error)) throw error;
            failures = gained ? 1 : failures + 1;
            if (failures < attemptsWithoutProgress) {
                console.info(`${url.pathname}: ${error.message}. Retrying from byte ${resumable ? length : 0}.`);
                await sleep(500 * 2 ** failures);
                continue;
            }
            const failure = new Error(`Could not download ${url.pathname.split("/").pop()}: ${error.message}`, { cause: error });
            if (!retry) throw failure;
            await retry(failure);
            failures = 0;
        }
    }
}

/** Downloads a file with the retry policy of `download` and returns it as a response. */
export async function fetchFile(path, options) {
    return new Response(await download(path, options));
}

async function sha256(bytes) {
    return Array.from(new Uint8Array(await crypto.subtle.digest("SHA-256", bytes)), byte => byte.toString(16).padStart(2, "0")).join("");
}

async function fetchPart(part, options) {
    // A cached copy from another export fails the hash; the second request skips the cache.
    for (const cache of ["default", "reload"]) {
        const bytes = await download(`./${part.file}`, { ...options, cache, size: part.size });
        if (await sha256(bytes) !== part.sha256) {
            options.received(-bytes.length);
            continue;
        }
        const inflated = new Response(new Blob([bytes]).stream().pipeThrough(new DecompressionStream("gzip")));
        const data = new Uint8Array(await inflated.arrayBuffer());
        if (data.length !== part.length) throw new Error(`${part.file} inflates to ${data.length} bytes instead of ${part.length}`);
        return data;
    }
    throw new Error(`${part.file} does not match game.pack.json. Upload the whole export again.`);
}

/**
 * Downloads game.pack as the parts game.pack.json lists, a few at a time, and returns the assembled pack.
 * `progress(loaded, total)` reports the downloaded part bytes; `retry(error)` is the user's way past a part that keeps failing.
 */
export async function fetchPack({ progress, retry } = {}) {
    const index = await (await fetchFile("./game.pack.json", { retry, cache: "no-cache" })).json();
    const total = index.parts.reduce((sum, part) => sum + part.size, 0);
    let loaded = 0;
    const received = bytes => progress?.(loaded += bytes, total);
    received(0);
    const pack = new Uint8Array(index.size);
    const offsets = index.parts.map((_, i) => index.parts.slice(0, i).reduce((sum, part) => sum + part.length, 0));
    let next = 0;
    async function worker() {
        for (let i; (i = next++) < index.parts.length;)
            pack.set(await fetchPart(index.parts[i], { retry, received }), offsets[i]);
    }
    await Promise.all(Array.from({ length: Math.min(parallelParts, index.parts.length) }, worker));
    return pack;
}

/** Starts the .NET runtime. Its assemblies and WebAssembly binary download with the retry policy of `download`. */
export async function createRuntime({ retry } = {}) {
    const framework = new URL("./_framework/", import.meta.url);
    const resource = (name, file = name) => ({ name, resolvedUrl: new URL(file, framework).href });
    const files = await (await fetchFile("./_framework/assemblies.txt", { retry })).text();
    const assembly = files.trim().split(/\r?\n/).map(name => ({ ...resource(name), virtualPath: name }));
    const types = { assembly: "application/octet-stream", dotnetwasm: "application/wasm" };
    return dotnet.withConfig({
        mainAssemblyName: "Vultured.Web.dll",
        globalizationMode: "invariant",
        resources: {
            assembly,
            jsModuleNative: [resource("dotnet.native.js")],
            jsModuleRuntime: [resource("dotnet.runtime.js")],
            wasmNative: [resource("dotnet.native.wasm", "vultured.wasm")],
        },
    }).withResourceLoader((type, name, url) => type in types
        ? download(url, { retry }).then(bytes => new Response(bytes, { headers: { "Content-Type": types[type] } }))
        : undefined).create();
}

/** Binds the page's imports and returns the player's exports. */
export async function startPlayer(runtime, imports) {
    runtime.setModuleImports("vulturedWeb", imports);
    const exports = await runtime.getAssemblyExports("Vultured.Web.dll");
    return exports.Vultured.Web.BrowserPlayer;
}
