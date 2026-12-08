import { fetchFile, loadRuntime } from "./vultured-runtime.js";
import { createRenderer } from "./webgpu.js";
import { createMedia } from "./media.js";

const canvas = document.querySelector("canvas");
const status = document.querySelector("[role=status]");
const audioButton = document.querySelector("button");
let running = true;
let player;
let animation;

function fail(error) {
    running = false;
    cancelAnimationFrame(animation);
    status.textContent = error instanceof Error ? error.message : String(error);
    status.dataset.state = "error";
    console.error(error);
}

const locked = () => document.pointerLockElement === canvas;

// Browsers grant pointer lock only during a user gesture: a click captures the mouse when a script asked for it.
function capture() {
    if (player.WantsPointerLock() && !locked()) canvas.requestPointerLock()?.catch?.(() => player.PointerLocked(false));
}

const keyNames = {
    Escape: "Escape", Enter: "Enter", Tab: "Tab", Space: "Space", Backspace: "Backspace",
    ArrowLeft: "Left", ArrowRight: "Right", ArrowUp: "Up", ArrowDown: "Down",
    ShiftLeft: "ShiftLeft", ShiftRight: "ShiftRight", ControlLeft: "ControlLeft", ControlRight: "ControlRight",
    AltLeft: "AltLeft", AltRight: "AltRight", Home: "Home", End: "End",
    PageUp: "PageUp", PageDown: "PageDown", Insert: "Insert", Delete: "Delete",
};

function bindInput() {
    function keyboard(event, down) {
        const code = event.code;
        const name = keyNames[code] ??
            (/^Key[A-Z]$/.test(code) ? code.slice(3) : /^Digit[0-9]$/.test(code) ? `Number${code.slice(5)}` : undefined);
        if (!name || event.altKey || event.metaKey || (event.ctrlKey && !code.startsWith("Control"))) return;
        if (code !== "Tab") event.preventDefault();
        player.Keyboard(name, down);
    }
    // Under a pointer lock the cursor stays put; the position scripts read keeps moving by the raw motion, as on desktop.
    let mouse = [0, 0];
    const position = event => {
        const rect = canvas.getBoundingClientRect();
        mouse = locked()
            ? [mouse[0] + event.movementX * canvas.width / rect.width, mouse[1] + event.movementY * canvas.height / rect.height]
            : [(event.clientX - rect.left) * canvas.width / rect.width, (event.clientY - rect.top) * canvas.height / rect.height];
        player.MousePosition(...mouse);
    };
    document.addEventListener("pointerlockchange", () => player.PointerLocked(locked()));
    document.addEventListener("pointerlockerror", () => player.PointerLocked(false));
    canvas.addEventListener("keydown", event => keyboard(event, true));
    canvas.addEventListener("keyup", event => keyboard(event, false));
    canvas.addEventListener("pointermove", position);
    canvas.addEventListener("pointerdown", event => {
        canvas.focus();
        position(event);
        player.MouseButton(event.button, true);
        capture();
    });
    window.addEventListener("pointerup", event => player.MouseButton(event.button, false));
    canvas.addEventListener("pointercancel", () => player.ResetInput());
    canvas.addEventListener("contextmenu", event => event.preventDefault());
    canvas.addEventListener("blur", () => player.ResetInput());
    window.addEventListener("blur", () => player.ResetInput());
}

async function start() {
    const options = new URLSearchParams(location.search);
    const debug = options.has("debug");
    const profile = options.has("profile");
    let renderer;
    let previous;
    let timings;
    let restoring = false;
    const media = createMedia(audioButton, canvas, id => renderer?.removeVideo(id));
    const code = fetchFile("./mesh.wgsl").then(response => response.text());
    const makeRenderer = async () => {
        const instance = await createRenderer(canvas, await code, media.videos,
            error => { if (running) fail(error); }, profile ? data => { timings = data; } : null);
        instance.lost.then(info => restore(instance, info));
        return instance;
    };
    const [initial, pack, manifest, font] = await Promise.all([
        makeRenderer(),
        fetchFile("./game.pack").then(response => response.arrayBuffer()),
        fetchFile("./player.json").then(response => response.text()),
        fetchFile("./Inter-Regular.ttf").then(response => response.arrayBuffer()),
    ]);
    renderer = initial;
    // Keep managed imports stable while the device and its resource handles are replaced.
    const imports = Object.fromEntries(Object.keys(renderer.imports).map(name => [
        name, (...args) => renderer.imports[name](...args),
    ]));
    player = await loadRuntime({
        ...imports,
        ...media.imports,
        loadingStatus(name) {
            status.textContent = name ? `Loading ${name}…` : document.title;
            status.dataset.state = name ? "loading" : "running";
        },
    });
    document.title = player.Load(new Uint8Array(pack), manifest, new Uint8Array(font), renderer.blockCompression);
    bindInput();
    audioButton.disabled = false;
    if (debug || profile) window.vulturedWeb = {
        stats: () => ({ ...renderer.stats(), timings }),
        readPixel: () => renderer.capturePixel(),
        loseDevice: () => renderer.lose(),
    };

    function frame(now) {
        if (!running || restoring) return;
        try {
            renderer.resize();
            player.Frame(previous === undefined ? 0 : (now - previous) / 1000, canvas.width, canvas.height, devicePixelRatio);
            // A script captures the mouse by setting a raw cursor; a recent click still counts as the gesture.
            if (player.WantsPointerLock()) { if (navigator.userActivation?.isActive) capture(); }
            else if (locked()) document.exitPointerLock();
            if (previous === undefined) {
                status.textContent = document.title;
                status.dataset.state = "running";
            }
            previous = now;
            animation = requestAnimationFrame(frame);
        } catch (error) { fail(error); }
    }

    async function restore(old, info) {
        if (!running || old !== renderer) return;
        restoring = true;
        cancelAnimationFrame(animation);
        status.textContent = "Restoring graphics device…";
        status.dataset.state = "recovering";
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
            if (player) animation = requestAnimationFrame(frame);
        } catch (error) { if (running) fail(error); }
    }

    window.addEventListener("pagehide", event => {
        if (event.persisted) return;
        running = false;
        cancelAnimationFrame(animation);
        player.Unload();
        renderer.dispose();
        media.dispose();
    });
    if (!restoring) animation = requestAnimationFrame(frame);
}

start().catch(fail);
