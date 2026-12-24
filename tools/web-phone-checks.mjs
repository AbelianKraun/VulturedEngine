import assert from "node:assert/strict";
import { resolve } from "node:path";
import { pathToFileURL } from "node:url";

// The page's own half of phones and gamepads: input mapping, canvas size, safe area and window requests, under simulated
// pointers, pads and browser objects. Run it on its own with `node tools/web-phone-checks.mjs [folder with the scripts]`.

/** An object that listens like an element, and calls its listeners through `send`. */
function target(extra = {}) {
    const listeners = new Map();
    return {
        addEventListener(name, listener) { listeners.set(name, [...(listeners.get(name) ?? []), listener]); },
        /** Whether a listener prevented the default action. */
        send(name, event = {}) {
            let prevented = false;
            for (const listener of listeners.get(name) ?? []) listener({ preventDefault() { prevented = true; }, ...event });
            return prevented;
        },
        ...extra,
    };
}

/** Sets browser globals for as long as `check` runs. */
async function withGlobals(values, check) {
    const saved = Object.keys(values).map(name => [name, Object.getOwnPropertyDescriptor(globalThis, name)]);
    for (const [name, value] of Object.entries(values)) Object.defineProperty(globalThis, name, { value, configurable: true, writable: true });
    try { await check(); }
    finally {
        for (const [name, descriptor] of saved)
            if (descriptor) Object.defineProperty(globalThis, name, descriptor); else delete globalThis[name];
    }
}

/** A player whose exports write down what they were called with. */
function recorder(answers = {}) {
    const calls = [];
    const player = new Proxy({}, { get: (_, name) => (...args) => { calls.push([name, ...args]); return answers[name]; } });
    return { player, take: () => calls.splice(0) };
}

export async function checkPhonePage(site) {
    const page = await import(new URL("page.js", site));
    const { bindInput, createGamepads } = await import(new URL("input.js", site));
    const { createWindow } = await import(new URL("window.js", site));

    checkDevice(page);
    checkCanvasSize(page.canvasSize);
    checkSafeArea(page.safeArea);
    checkProblems(page.webGpuProblem);
    checkGamepads(createGamepads);
    await checkPointers(bindInput);
    await checkWindow(createWindow);
}

function checkDevice({ isHandheld, usesMobilePreset }) {
    assert.equal(isHandheld({ mobile: true, touchPoints: 5, coarsePointer: true }), true, "Android Chrome says it is mobile.");
    assert.equal(isHandheld({ touchPoints: 5, coarsePointer: true }), true, "An iPad says nothing, but a finger is its main pointer.");
    assert.equal(isHandheld({ mobile: false, touchPoints: 10, coarsePointer: false }), false, "A laptop with a touch screen has a mouse.");
    assert.equal(isHandheld({ mobile: false, touchPoints: 0, coarsePointer: false }), false);

    const auto = { use: "Auto" };
    assert.equal(usesMobilePreset(auto, true), true);
    assert.equal(usesMobilePreset(auto, false), false);
    assert.equal(usesMobilePreset({ use: "Always" }, false), true);
    assert.equal(usesMobilePreset({ use: "Never" }, true), false);
    assert.equal(usesMobilePreset(auto, false, "?mobile"), true, "The address turns it on anywhere for a test.");
    assert.equal(usesMobilePreset(auto, true, "?mobile=off"), false);
    assert.equal(usesMobilePreset(undefined, true, "?mobile"), false, "An export without settings has no preset.");
}

function checkCanvasSize(canvasSize) {
    // A Pixel-class phone: 412 by 915 CSS pixels at 2.625.
    const phone = { width: 412, height: 915, pixelRatio: 2.625 };
    assert.deepEqual(canvasSize(phone), { width: 1082, height: 2402, ratio: 2.625 });
    assert.deepEqual(canvasSize({ ...phone, maxPixelRatio: 2 }), { width: 824, height: 1830, ratio: 2 });
    assert.deepEqual(canvasSize({ ...phone, width: 915, height: 412, maxPixelRatio: 2 }), { width: 1830, height: 824, ratio: 2 }, "Turned on its side.");
    assert.equal(canvasSize({ ...phone, pixelRatio: 1, maxPixelRatio: 2 }).ratio, 1, "The limit never draws more than the screen shows.");

    // The browser's own measurement in screen pixels wins at full sharpness, and never when stale or under a limit.
    assert.deepEqual(canvasSize({ ...phone, device: [1081, 2402] }), { width: 1081, height: 2402, ratio: 2.625 });
    assert.deepEqual(canvasSize({ ...phone, device: [2402, 1081] }), { width: 1082, height: 2402, ratio: 2.625 }, "A size from before the turn.");
    assert.equal(canvasSize({ ...phone, maxPixelRatio: 2, device: [1081, 2402] }).width, 824);

    // Past the device's texture limit the picture shrinks as a whole and keeps its shape.
    assert.deepEqual(canvasSize({ width: 4000, height: 1000, pixelRatio: 3, limit: 8000 }), { width: 8000, height: 2000, ratio: 2 });
    assert.deepEqual(canvasSize({ width: 0, height: 0, pixelRatio: 2 }), { width: 2, height: 2, ratio: 2 }, "A hidden canvas still has a size.");
}

function checkSafeArea(safeArea) {
    const viewport = { width: 915, height: 412 };
    const notch = [47.4, 0, 47.4, 21];
    assert.deepEqual(safeArea(notch, { left: 0, top: 0, right: 915, bottom: 412 }, viewport), [47, 0, 47, 21]);
    assert.deepEqual(safeArea(notch, { left: 100, top: 50, right: 895, bottom: 400 }, viewport), [0, 0, 27, 9], "Only what reaches into the canvas counts.");
}

function checkProblems(webGpuProblem) {
    const works = { secure: true, gpu: {}, adapter: {}, sampledTextures: 48, needed: 23 };
    assert.equal(webGpuProblem(works), undefined);
    assert.match(webGpuProblem({ ...works, gpu: undefined }), /no WebGPU.*Chrome on Android 12/);
    assert.match(webGpuProblem({ ...works, gpu: undefined, secure: false }), /https:/);
    assert.match(webGpuProblem({ ...works, adapter: null }), /no graphics hardware/);
    assert.match(webGpuProblem({ ...works, sampledTextures: 16 }), /reads 16 textures.*needs 23/);
}

function checkGamepads(createGamepads) {
    let time = 0;
    const effects = [];
    const actuator = {
        playEffect(kind, options) { effects.push([kind, options.strongMagnitude, options.weakMagnitude]); return Promise.resolve(); },
        reset() { effects.push(["reset"]); return Promise.resolve(); },
    };
    const pad = (index, id, extra = {}) => ({
        index, id, connected: true, mapping: "standard", axes: [0, 0, 0, 0],
        buttons: Array.from({ length: 17 }, () => ({ pressed: false, value: 0 })), ...extra,
    });
    // The browser keeps an empty place for a pad that left, as its list does.
    let pads = [null, pad(1, "Xbox", { vibrationActuator: actuator }), null, pad(3, "DualSense")];
    const gamepads = createGamepads(() => pads, () => time);
    const { player, take } = recorder();

    gamepads.poll(player);
    assert.deepEqual(take().filter(([name]) => name === "GamepadConnected"), [["GamepadConnected", 1, "Xbox", true], ["GamepadConnected", 3, "DualSense", false]]);

    Object.assign(pads[1].buttons[0], { pressed: true, value: 1 });
    Object.assign(pads[1].buttons[16], { pressed: true, value: 1 });
    pads[1].buttons[7].value = 0.6;
    pads[3].axes = [-1, 0.25, 0, 1];
    gamepads.poll(player);
    assert.deepEqual(take(), [["GamepadState", 1, 1 | 1 << 16, 0, 0, 0, 0, 0, 0.6], ["GamepadState", 3, 0, -1, 0.25, 0, 1, 0, 0]]);

    // Rumble holds until told otherwise, over effects that last a second each.
    gamepads.rumble(1, 0.3, 0.6);
    time = 500;
    gamepads.poll(player);
    assert.equal(effects.length, 1);
    time = 900;
    gamepads.poll(player);
    assert.deepEqual(effects, [["dual-rumble", 0.3, 0.6], ["dual-rumble", 0.3, 0.6]]);
    gamepads.stop();
    assert.deepEqual(effects.at(-1), ["reset"], "A page that goes to the background lets the pad rest.");
    time = 5000;
    gamepads.poll(player);
    assert.equal(effects.length, 3);
    gamepads.rumble(3, 1, 1);

    take();
    pads = [null, null, null, pads[3]];
    gamepads.poll(player);
    assert.deepEqual(take().map(call => call.slice(0, 2)), [["GamepadState", 3], ["GamepadDisconnected", 1]]);
    pads = [pad(0, "Old wheel", { mapping: "" }), null, null, pad(3, "Another pad")];
    gamepads.poll(player);
    assert.deepEqual(take().map(call => call.slice(0, 3)), [["GamepadConnected", 3, "Another pad"], ["GamepadState", 3, 0]],
        "Another pad in the same place is a new one, and one without the standard layout is left out.");

    createGamepads(() => { throw new Error("no permission"); }).poll(player);
    createGamepads(() => undefined).poll(player);
    assert.deepEqual(take(), []);
}

async function checkPointers(bindInput) {
    const make = () => target({
        width: 824, height: 1830, focus() { },
        getBoundingClientRect: () => ({ left: 0, top: 0, width: 412, height: 915 }),
    });
    const [document, window] = [target({ pointerLockElement: null }), target()];
    await withGlobals({ document, window, devicePixelRatio: 2 }, () => {
        const canvas = make();
        const { player, take } = recorder({ WantsPointerLock: true });
        bindInput(canvas, player, { handheld: true });
        const finger = (pointerId, clientX, clientY, isPrimary) => ({ pointerId, clientX, clientY, isPrimary, pointerType: "touch", button: 0 });

        canvas.send("pointerdown", finger(7, 100, 200, true));
        assert.deepEqual(take(), [["Touch", 7, 0, 200, 400], ["MousePosition", 200, 400], ["MouseButton", 0, true]],
            "The first finger is the mouse too, in pixels of the canvas, and never captures it.");
        canvas.send("pointerdown", finger(8, 300, 800, false));
        canvas.send("pointermove", finger(8, 310, 790, false));
        assert.deepEqual(take(), [["Touch", 8, 0, 600, 1600], ["Touch", 8, 1, 620, 1580]], "The second finger leaves the mouse alone.");
        window.send("pointerup", finger(8, 310, 790, false));
        window.send("pointerup", finger(7, 100, 200, true));
        assert.deepEqual(take(), [["Touch", 8, 2, 620, 1580], ["Touch", 7, 2, 200, 400], ["MouseButton", 0, false]]);
        for (const gesture of ["contextmenu", "selectstart", "gesturestart", "wheel"])
            assert.equal(canvas.send(gesture, { deltaY: 0 }), true, `${gesture} stays with the game.`);
        take();

        // A phone with a mouse plugged in, and browsers without pointer lock: the script gets its cursor back.
        canvas.send("pointerdown", { pointerType: "mouse", button: 0, clientX: 0, clientY: 0 });
        assert.deepEqual(take().slice(-2), [["WantsPointerLock"], ["PointerLocked", false]]);

        const desktop = make();
        let asked = 0;
        desktop.requestPointerLock = () => { asked++; };
        bindInput(desktop, player);
        desktop.send("pointerdown", { pointerType: "mouse", button: 0, clientX: 10, clientY: 10 });
        assert.equal(asked, 1);
        document.pointerLockElement = desktop;
        take();
        desktop.send("pointermove", { pointerType: "mouse", movementX: 3, movementY: -2 });
        assert.deepEqual(take(), [["MousePosition", 26, 16]], "Under the lock the raw motion moves on from the last position, in screen pixels.");
    });
}

async function checkWindow(createWindow) {
    const asked = [];
    const canvas = target({
        clientWidth: 412, clientHeight: 915, style: {},
        getBoundingClientRect: () => ({ left: 0, top: 0, right: canvas.clientWidth, bottom: canvas.clientHeight }),
        requestFullscreen: options => { asked.push(["fullscreen", options.navigationUI]); document.fullscreenElement = canvas; document.send("fullscreenchange"); return Promise.resolve(); },
    });
    const document = target({
        title: "Game", body: { append() { } }, fullscreenElement: null, createElement: () => ({ style: {} }),
        exitFullscreen: () => { document.fullscreenElement = null; document.send("fullscreenchange"); return Promise.resolve(); },
    });
    const window = target();
    const padding = { paddingLeft: "0px", paddingTop: "30px", paddingRight: "0px", paddingBottom: "0px" };
    await withGlobals({
        document, window, devicePixelRatio: 2.625, innerWidth: 412, innerHeight: 915, navigator: {},
        screen: { width: 412, height: 915, orientation: { lock: kind => { asked.push(["lock", kind]); return Promise.resolve(); }, unlock: () => asked.push(["unlock"]) } },
        matchMedia: () => ({ matches: false }), getComputedStyle: () => padding, ResizeObserver: class { observe() { } },
    }, async () => {
        const changes = [];
        const page = createWindow(canvas, { titled() { }, changed: active => changes.push(active) });
        page.imports.windowApply(true, 0, 0, 30, "Game", 2, "landscape");
        page.sync();
        assert.deepEqual(asked, [], "Nothing starts before the first tap.");
        assert.deepEqual(page.imports.windowMeasure(), [824, 1830, 1082, 2402, 0, 30, 0, 0]);
        assert.equal(page.due(20, 0), false);
        assert.equal(page.due(33, 0), true);

        canvas.send("pointerup");
        assert.deepEqual(asked, [["fullscreen", "hide"], ["lock", "landscape"]], "The tap starts fullscreen and then holds the screen.");
        assert.deepEqual(changes, [true]);
        await new Promise(resolve => setTimeout(resolve));

        // The turn arrives with a resize, and the insets move to the side.
        page.takeInsets();
        assert.equal(page.takeInsets(), undefined, "Unchanged insets are not sent again.");
        [canvas.clientWidth, canvas.clientHeight, globalThis.innerWidth, globalThis.innerHeight] = [915, 412, 915, 412];
        Object.assign(padding, { paddingLeft: "30px", paddingTop: "0px" });
        window.send("resize");
        assert.deepEqual(page.takeInsets(), [30, 0, 0, 0]);
        assert.deepEqual(page.measure(8192), { width: 1830, height: 824, ratio: 2 });

        document.fullscreenElement = null;
        document.send("fullscreenchange");
        assert.deepEqual(asked.at(-1), ["unlock"]);
        canvas.send("pointerup");
        assert.equal(asked.filter(([what]) => what === "fullscreen").length, 1, "Leaving with the back gesture stands until the game asks again.");
        assert.deepEqual(changes, [true, false]);

        // An iPhone has no fullscreen for a page.
        canvas.requestFullscreen = undefined;
        page.imports.windowApply(true, 0, 0, 0, "Game", 2, "any");
        canvas.send("pointerup");
        await new Promise(resolve => setTimeout(resolve));
        assert.deepEqual(changes, [true, false, false], "The game learns that it stays in the page.");
    });
}

if (import.meta.url === pathToFileURL(process.argv[1] ?? "").href) {
    await checkPhonePage(pathToFileURL(resolve(process.argv[2] ?? new URL("../src/Vultured.Web/wwwroot", import.meta.url).pathname.replace(/^\/(\w:)/, "$1")) + "/"));
    console.log("Vultured Web: phone and gamepad checks passed.");
}
