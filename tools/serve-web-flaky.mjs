// Serves a web export the way a slow, unreliable host does: one shared bandwidth cap for all connections, and bodies cut
// off mid-transfer. Single byte ranges are honoured, so a client can resume. Every cut and range is logged.
//
// node tools/serve-web-flaky.mjs <site> [--port 8090] [--rate 500000] [--drop 0.5] [--drop-above 1000000] [--lifetime 60] [--seed 1] [--gzip-encoding | --gzip-twice]
//   --rate        bytes per second shared by every response (0: unlimited)
//   --drop        chance that a response larger than --drop-above is cut at a random byte
//   --lifetime    seconds after which any response still streaming is cut (0: never)
//   --gzip-encoding  send files that start with the gzip magic bytes with Content-Encoding: gzip and no range support,
//                 as itch.io's CDN does, so the browser hands the page the inflated body
//   --gzip-twice  compress every file again and send it with Content-Encoding: gzip, as GitHub Pages does, so the
//                 browser hands the page the file as stored
import { createServer } from "node:http";
import { open, readFile, stat } from "node:fs/promises";
import { gzipSync } from "node:zlib";
import { extname, resolve, sep } from "node:path";

const args = process.argv.slice(2);
const option = (name, fallback) => {
    const index = args.indexOf(`--${name}`);
    return index < 0 ? fallback : Number(args[index + 1]);
};
const root = resolve(args.find((arg, i) => !arg.startsWith("--") && !args[i - 1]?.startsWith("--")) ?? ".");
const port = option("port", 8090);
const rate = option("rate", 500_000);
const drop = option("drop", 0.5);
const dropAbove = option("drop-above", 1_000_000);
const lifetime = option("lifetime", 60);
let seed = option("seed", 1);
const gzipEncoding = args.includes("--gzip-encoding");
const gzipTwice = args.includes("--gzip-twice");
// A seeded generator, so a failing run can be repeated.
const random = () => ((seed = (seed * 1103515245 + 12345) % 2 ** 31) / 2 ** 31);

const types = {
    ".html": "text/html; charset=utf-8", ".js": "text/javascript; charset=utf-8", ".json": "application/json; charset=utf-8",
    ".wasm": "application/wasm", ".wgsl": "text/plain; charset=utf-8", ".txt": "text/plain; charset=utf-8",
    ".md": "text/plain; charset=utf-8", ".png": "image/png", ".svg": "image/svg+xml", ".css": "text/css; charset=utf-8",
    ".webp": "image/webp", ".ttf": "font/ttf",
};
const chunk = 16 * 1024;
let nextSend = performance.now();
const sleep = ms => new Promise(done => setTimeout(done, ms));
// Chunks from every response queue on one clock, like a single slow link.
async function throttle(bytes) {
    if (!rate) return;
    const now = performance.now();
    nextSend = Math.max(nextSend, now) + bytes / rate * 1000;
    await sleep(Math.max(0, nextSend - now - bytes / rate * 1000));
}

const log = message => console.log(`${new Date().toISOString().slice(11, 23)} ${message}`);

createServer(async (request, response) => {
    const path = decodeURIComponent(new URL(request.url, "http://host").pathname);
    const file = resolve(root, "." + (path.endsWith("/") ? path + "index.html" : path));
    if (!file.startsWith(root + sep) || !["GET", "HEAD"].includes(request.method)) return response.writeHead(404).end();
    let size;
    try {
        size = (await stat(file)).size;
    } catch {
        return response.writeHead(404).end();
    }
    let start = 0;
    let end = size - 1;
    const headers = { "Content-Type": types[extname(file)] ?? "application/octet-stream", "Accept-Ranges": "bytes", "Cache-Control": "no-store" };
    if (gzipTwice) {
        const body = gzipSync(await readFile(file));
        log(`gzip-twice ${path}`);
        response.writeHead(200, { "Content-Type": headers["Content-Type"], "Content-Encoding": "gzip", "Content-Length": body.length, "Cache-Control": "no-store" });
        return response.end(request.method === "HEAD" ? undefined : body);
    }
    let gzip = false;
    if (gzipEncoding && size >= 2) {
        const probe = await open(file);
        try {
            const { buffer } = await probe.read(Buffer.alloc(2), 0, 2, 0);
            gzip = buffer[0] === 0x1f && buffer[1] === 0x8b;
        } finally {
            await probe.close();
        }
    }
    if (gzip) {
        headers["Content-Encoding"] = "gzip";
        delete headers["Accept-Ranges"];
        log(`gzip-encoded ${path}`);
    }
    const range = gzip ? null : /^bytes=(\d+)-(\d*)$/.exec(request.headers.range ?? "");
    if (range) {
        start = Number(range[1]);
        end = range[2] ? Math.min(Number(range[2]), size - 1) : size - 1;
        if (start > end) return response.writeHead(416, { "Content-Range": `bytes */${size}` }).end();
        headers["Content-Range"] = `bytes ${start}-${end}/${size}`;
        log(`range ${path} from ${start}`);
    }
    response.writeHead(range ? 206 : 200, { ...headers, "Content-Length": end - start + 1 });
    if (request.method === "HEAD") return response.end();
    const length = end - start + 1;
    const cut = length > dropAbove && random() < drop ? Math.floor(random() * length) : Infinity;
    const began = performance.now();
    const handle = await open(file);
    try {
        for (let sent = 0; sent < length;) {
            if (sent >= cut || (lifetime && performance.now() - began > lifetime * 1000)) {
                log(`cut ${path} after ${start + sent} of ${size} bytes`);
                response.socket?.destroy();
                return;
            }
            const bytes = Math.min(chunk, length - sent, cut - sent);
            const { buffer } = await handle.read(Buffer.alloc(bytes), 0, bytes, start + sent);
            await throttle(bytes);
            if (response.destroyed) return;
            if (!response.write(buffer)) await new Promise(done => {
                const finish = () => {
                    response.off("drain", finish).off("close", finish);
                    done();
                };
                response.on("drain", finish).on("close", finish);
            });
            sent += bytes;
        }
        response.end();
    } finally {
        await handle.close();
    }
}).listen(port, () => log(`Serving ${root} at http://localhost:${port}/ (rate ${rate} B/s, drop ${drop} above ${dropAbove} B, lifetime ${lifetime} s)`));
