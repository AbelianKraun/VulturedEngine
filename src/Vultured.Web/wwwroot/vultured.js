import { createRuntime, fetchFile, fetchPack, startPlayer } from "./vultured-runtime.js";
import { createRenderer } from "./webgpu.js";
import { createMedia } from "./media.js";
import { createCaptures } from "./captures.js";
import { createStorage } from "./storage.js";
import { createWindow } from "./window.js";
import { bindInput, createGamepads } from "./input.js";
import { describeDevice, offerInstall, usesMobilePreset } from "./page.js";

const canvas = document.querySelector("canvas");
const status = document.querySelector("[role=status]");
const audioButton = document.querySelector("footer button");
const loading = document.querySelector("#loading");
const loadingText = loading.querySelector("p");
const progressBar = loading.querySelector("progress");
const retryButton = loading.querySelector("button");
let running = true;
let player;
let animation;
let retrying;

function setStatus(text, state) {
    status.textContent = loadingText.textContent = text;
    status.dataset.state = state;
}

// A page in fullscreen shows only the canvas, so its messages would stay hidden behind it.
function showPage() {
    if (document.fullscreenElement) document.exitFullscreen().catch(() => { });
}

// One Retry button answers every request that is waiting for it.
function offerRetry() {
    return retrying ??= new Promise(resolve => {
        retryButton.hidden = false;
        retryButton.addEventListener("click", () => {
            retryButton.hidden = true;
            retrying = undefined;
            resolve();
        }, { once: true });
    });
}

function fail(error) {
    running = false;
    cancelAnimationFrame(animation);
    setStatus(error instanceof Error ? error.message : String(error), "error");
    console.error(error);
    showPage();
    loading.hidden = false;
    progressBar.hidden = true;
    offerRetry().then(() => location.reload());
}

// A download that keeps failing waits here; Retry resumes it with the bytes it already has.
async function retryDownload(error) {
    setStatus(`${error.message}. Check the connection, then retry.`, "error");
    await offerRetry();
    setStatus("Resuming the download…", "loading");
}

function showProgress(loaded, total) {
    const megabytes = bytes => (bytes / 1e6).toFixed(total < 1e7 ? 1 : 0);
    if (status.dataset.state !== "error") setStatus(`Downloading ${megabytes(loaded)} / ${megabytes(total)} MB`, "loading");
    progressBar.max = total;
    progressBar.value = loaded;
}

async function start() {
    const options = new URLSearchParams(location.search);
    const debug = options.has("debug");
    const profile = options.has("profile");
    const device = describeDevice();
    // The style sheet hides the bar under the canvas on a phone, where the first tap turns the sound on.
    document.documentElement.classList.toggle("handheld", device.handheld);
    let renderer;
    let previous;
    let input;
    let timings;
    let restoring = false;
    // Milliseconds spent in player.Frame (scripts, simulation and the frame's WebGPU calls) since stats() last read them.
    let cpu = { frames: 0, total: 0, max: 0 };
    const media = createMedia(audioButton, canvas, id => renderer?.removeVideo(id));
    const captures = createCaptures(media, (...result) => player?.Captured(...result), () => renderer.maxSize);
    const gameWindow = createWindow(canvas, {
        titled(title) {
            document.title = title;
            if (status.dataset.state === "running") setStatus(title, "running");
        },
        changed: active => player?.FullscreenChanged(active),
    });
    const downloads = { retry: retryDownload };
    const code = fetchFile("./mesh.wgsl", downloads).then(response => response.text());
    const makeRenderer = async () => {
        const instance = await createRenderer(canvas, await code, media.videos,
            error => { if (running) fail(error); }, profile ? data => { timings = data; } : null, captures.taps);
        instance.lost.then(info => restore(instance, info));
        return instance;
    };
    const gamepads = createGamepads();
    const [initial, runtime, pack, manifest, font] = await Promise.all([
        makeRenderer(),
        createRuntime(downloads),
        fetchPack({ ...downloads, progress: showProgress }),
        fetchFile("./player.json", downloads).then(response => response.text()),
        fetchFile("./Inter-Regular.ttf", downloads).then(response => response.arrayBuffer()),
    ]);
    setStatus("Starting…", "loading");
    progressBar.removeAttribute("value");
    renderer = initial;
    // Keep managed imports stable while the device and its resource handles are replaced.
    const imports = Object.fromEntries(Object.keys(renderer.imports).map(name => [
        name, (...args) => renderer.imports[name](...args),
    ]));
    player = await startPlayer(runtime, {
        ...imports,
        ...media.imports,
        ...captures.imports,
        captureSize(width, height) {
            captures.imports.captureSize(width, height);
            if (width) renderer.resize(width, height);
        },
        ...createStorage(),
        ...gameWindow.imports,
        rumble: gamepads.rumble,
        downloadFile(name, bytes) {
            const link = document.createElement("a");
            link.href = URL.createObjectURL(new Blob([bytes], { type: "application/octet-stream" }));
            link.download = name;
            link.click();
            // The browser reads the blob after the click returns.
            setTimeout(() => URL.revokeObjectURL(link.href), 60_000);
        },
        loadingStatus(name) {
            setStatus(name ? `Loading ${name}…` : document.title, name ? "loading" : "running");
        },
    });
    const { web } = JSON.parse(manifest);
    player.Device(device.touch, device.handheld, usesMobilePreset(web?.mobile, device.handheld, location.search));
    document.title = player.Load(pack, manifest, new Uint8Array(font), renderer.blockCompression);
    if (web?.installable) offerInstall();
    input = bindInput(canvas, player, device);
    audioButton.disabled = false;
    if (debug || profile) window.vulturedWeb = {
        stats: () => {
            const frameCpu = { frames: cpu.frames, mean: cpu.frames ? cpu.total / cpu.frames : 0, max: cpu.max };
            cpu = { frames: 0, total: 0, max: 0 };
            return { ...renderer.stats(), timings, cpu: frameCpu };
        },
        readPixel: () => renderer.capturePixel(),
        loseDevice: () => renderer.lose(),
    };

    const schedule = () => {
        cancelAnimationFrame(animation);
        if (running && !restoring && !document.hidden) animation = requestAnimationFrame(frame);
    };

    function frame(now) {
        if (!running || restoring) return;
        if (!gameWindow.due(now, previous)) {
            animation = requestAnimationFrame(frame);
            return;
        }
        try {
            const { width, height, ratio } = gameWindow.measure(renderer.maxSize);
            // A photo of another size keeps its own while it is drawn; the page shows it at the window's.
            if (captures.size) renderer.resize(captures.size.width, captures.size.height);
            else renderer.resize(width, height);
            canvas.style.objectFit = captures.size ? "contain" : "";
            const insets = gameWindow.takeInsets();
            if (insets) player.SafeArea(...insets);
            gamepads.poll(player);
            const begin = performance.now();
            player.Frame(previous === undefined ? 0 : (now - previous) / 1000, width, height, ratio);
            const spent = performance.now() - begin;
            cpu = { frames: cpu.frames + 1, total: cpu.total + spent, max: Math.max(cpu.max, spent) };
            // A script captures the mouse by setting a raw cursor; a recent click still counts as the gesture.
            if (player.WantsPointerLock()) { if (navigator.userActivation?.isActive) input.capture(); }
            else if (input.locked()) document.exitPointerLock();
            gameWindow.sync();
            if (previous === undefined) {
                setStatus(document.title, "running");
                loading.hidden = true;
            }
            previous = now;
            animation = requestAnimationFrame(frame);
        } catch (error) { fail(error); }
    }

    async function restore(old, info) {
        if (!running || old !== renderer) return;
        restoring = true;
        cancelAnimationFrame(animation);
        setStatus("Restoring graphics device…", "recovering");
        showPage();
        try {
            old.dispose();
            console.info("Vultured Web device lost", info.reason);
            const next = await makeRenderer();
            if (!running) {
                next.dispose();
                return;
            }
            renderer = next;
            player?.ResetGpu();
            previous = undefined;
            restoring = false;
            if (input) schedule();
        } catch (error) { if (running) fail(error); }
    }

    // A phone may end a page in the background without another word, so what the player chose is written now. The game
    // stands still until the page is back, and then goes on where it was: the time away is no frame.
    document.addEventListener("visibilitychange", () => {
        if (!running) return;
        if (document.hidden) {
            cancelAnimationFrame(animation);
            gamepads.stop();
            media.suspend();
            player.Suspend();
        } else {
            previous = undefined;
            media.resume();
            schedule();
        }
    });
    window.addEventListener("pagehide", event => {
        if (event.persisted) return;
        running = false;
        cancelAnimationFrame(animation);
        gamepads.stop();
        player.Unload();
        captures.dispose();
        renderer.dispose();
        media.dispose();
    });
    schedule();
}

start().catch(fail);
