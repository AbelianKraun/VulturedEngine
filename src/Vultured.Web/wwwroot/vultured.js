import { createRuntime, fetchFile, fetchPack, startPlayer } from "./vultured-runtime.js";
import { createRenderer } from "./webgpu.js";
import { createMedia } from "./media.js";
import { createStorage } from "./storage.js";
import { createWindow } from "./window.js";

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
    Minus: "Minus", Equal: "Equal", BracketLeft: "LeftBracket", BracketRight: "RightBracket", Backslash: "BackSlash",
    Semicolon: "Semicolon", Quote: "Apostrophe", Comma: "Comma", Period: "Period", Slash: "Slash", Backquote: "GraveAccent",
    NumpadEnter: "KeypadEnter", NumpadAdd: "KeypadAdd", NumpadSubtract: "KeypadSubtract", NumpadMultiply: "KeypadMultiply",
    NumpadDivide: "KeypadDivide", NumpadDecimal: "KeypadDecimal",
};

function bindInput() {
    function keyboard(event, down) {
        const code = event.code;
        // A printed character goes to GUI text fields as well as the key itself, as Silk.NET's KeyChar does on desktop.
        if (down && event.key.length === 1 && !event.ctrlKey && !event.metaKey && !event.altKey) {
            event.preventDefault();
            player.TypeText(event.key);
        }
        const name = keyNames[code] ??
            (/^Key[A-Z]$/.test(code) ? code.slice(3) : /^Digit[0-9]$/.test(code) ? `Number${code.slice(5)}` :
                /^Numpad[0-9]$/.test(code) ? `Keypad${code.slice(6)}` : undefined);
        if (!name || event.altKey || event.metaKey || (event.ctrlKey && !code.startsWith("Control"))) return;
        if (code !== "Tab") event.preventDefault();
        player.Keyboard(name, down);
    }
    // Under a pointer lock the cursor stays put; the position scripts read keeps moving by the raw motion, as on desktop.
    let mouse = [0, 0];
    const point = event => {
        const rect = canvas.getBoundingClientRect();
        return [(event.clientX - rect.left) * canvas.width / rect.width, (event.clientY - rect.top) * canvas.height / rect.height];
    };
    const position = event => {
        const rect = canvas.getBoundingClientRect();
        mouse = locked()
            ? [mouse[0] + event.movementX * canvas.width / rect.width, mouse[1] + event.movementY * canvas.height / rect.height]
            : point(event);
        player.MousePosition(...mouse);
    };
    // Every finger goes to the input actions. The first one also moves the mouse, so menus and scripts that read it work.
    const touch = (event, phase) => {
        if (event.pointerType === "touch") player.Touch(event.pointerId, phase, ...point(event));
        return event.pointerType !== "touch" || event.isPrimary;
    };
    document.addEventListener("pointerlockchange", () => player.PointerLocked(locked()));
    document.addEventListener("pointerlockerror", () => player.PointerLocked(false));
    canvas.addEventListener("keydown", event => keyboard(event, true));
    canvas.addEventListener("keyup", event => keyboard(event, false));
    canvas.addEventListener("pointermove", event => { if (touch(event, 1)) position(event); });
    // One notch is about 100 pixels or 3 lines; positive scrolls away from the user, as on desktop.
    canvas.addEventListener("wheel", event => {
        event.preventDefault();
        player.MouseWheel(-event.deltaY / (event.deltaMode === 1 ? 3 : event.deltaMode === 2 ? 1 : 100));
    }, { passive: false });
    canvas.addEventListener("pointerdown", event => {
        canvas.focus();
        if (!touch(event, 0)) return;
        position(event);
        player.MouseButton(event.button, true);
        if (event.pointerType !== "touch") capture();
    });
    window.addEventListener("pointerup", event => { if (touch(event, 2)) player.MouseButton(event.button, false); });
    canvas.addEventListener("pointercancel", event => { if (touch(event, 2)) player.ResetInput(); });
    canvas.addEventListener("contextmenu", event => event.preventDefault());
    canvas.addEventListener("blur", () => player.ResetInput());
    window.addEventListener("blur", () => player.ResetInput());
}

// The Gamepad API has no input events: the pads are read once per frame. A pad shows up after its first button press.
const pads = new Map();
function readGamepads() {
    const present = new Set();
    // Without a secure context, or in a frame without the permission, there are none.
    let list = [];
    try { list = navigator.getGamepads?.() ?? []; } catch { }
    for (const pad of list) {
        if (!pad?.connected || pad.mapping !== "standard") continue;
        present.add(pad.index);
        if (pads.get(pad.index) !== pad.id) {
            pads.set(pad.index, pad.id);
            player.GamepadConnected(pad.index, pad.id, typeof pad.vibrationActuator?.playEffect === "function");
        }
        const held = pad.buttons.reduce((bits, button, index) => button.pressed && index < 17 ? bits | 1 << index : bits, 0);
        player.GamepadState(pad.index, held, pad.axes[0] ?? 0, pad.axes[1] ?? 0, pad.axes[2] ?? 0, pad.axes[3] ?? 0,
            pad.buttons[6]?.value ?? 0, pad.buttons[7]?.value ?? 0);
    }
    for (const index of pads.keys())
        if (!present.has(index)) {
            pads.delete(index);
            rumbles.delete(index);
            player.GamepadDisconnected(index);
        }
    for (const [index, { low, high, until }] of rumbles)
        if (performance.now() > until) rumble(index, low, high);
}

// The player sets motor speeds that last until it changes them, while a browser effect has a length. Frames renew the
// effect, so a pad stops by itself when the tab goes to the background.
const rumbles = new Map();
function rumble(index, low, high) {
    const actuator = navigator.getGamepads()[index]?.vibrationActuator;
    const on = low > 0 || high > 0;
    if (on) rumbles.set(index, { low, high, until: performance.now() + 800 });
    else rumbles.delete(index);
    const effect = on ? actuator?.playEffect("dual-rumble", { duration: 1000, strongMagnitude: low, weakMagnitude: high }) : actuator?.reset?.();
    effect?.catch?.(() => { });
}

async function start() {
    const options = new URLSearchParams(location.search);
    const debug = options.has("debug");
    const profile = options.has("profile");
    let renderer;
    let previous;
    let timings;
    let restoring = false;
    // Milliseconds spent in player.Frame (scripts, simulation and the frame's WebGPU calls) since stats() last read them.
    let cpu = { frames: 0, total: 0, max: 0 };
    const media = createMedia(audioButton, canvas, id => renderer?.removeVideo(id));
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
            error => { if (running) fail(error); }, profile ? data => { timings = data; } : null);
        instance.lost.then(info => restore(instance, info));
        return instance;
    };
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
        ...createStorage(),
        ...gameWindow.imports,
        rumble,
        loadingStatus(name) {
            setStatus(name ? `Loading ${name}…` : document.title, name ? "loading" : "running");
        },
    });
    player.TouchScreen(navigator.maxTouchPoints > 0);
    document.title = player.Load(pack, manifest, new Uint8Array(font), renderer.blockCompression);
    bindInput();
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

    function frame(now) {
        if (!running || restoring) return;
        if (!gameWindow.due(now, previous)) {
            animation = requestAnimationFrame(frame);
            return;
        }
        try {
            renderer.resize();
            readGamepads();
            const begin = performance.now();
            player.Frame(previous === undefined ? 0 : (now - previous) / 1000, canvas.width, canvas.height, devicePixelRatio);
            const spent = performance.now() - begin;
            cpu = { frames: cpu.frames + 1, total: cpu.total + spent, max: Math.max(cpu.max, spent) };
            // A script captures the mouse by setting a raw cursor; a recent click still counts as the gesture.
            if (player.WantsPointerLock()) { if (navigator.userActivation?.isActive) capture(); }
            else if (locked()) document.exitPointerLock();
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
        for (const index of [...rumbles.keys()]) rumble(index, 0, 0);
        player.Unload();
        renderer.dispose();
        media.dispose();
    });
    if (!restoring) animation = requestAnimationFrame(frame);
}

start().catch(fail);
