import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { existsSync } from "node:fs";
import { mkdir, mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";

// Drives a web export in headless, muted Chrome that emulates a phone: its screen, its fingers, a notch, a gamepad, a tab
// in the background and a browser without WebGPU. No phone takes part, so touch hardware, thermals, the graphics driver and
// iOS stay untested. `--example` also plays samples/Web's own controls, and `--platformer` those of the 2D platformer template.
// Usage: node tools/phone-web-test.mjs <server URL> [--example | --platformer] [--shots <folder>] [--chrome <path>]

const args = process.argv.slice(2);
const value = name => args.includes(name) ? args[args.indexOf(name) + 1] : undefined;
const url = args[0];
if (!url || url.startsWith("--")) throw new Error("Usage: node tools/phone-web-test.mjs <server URL> [--example | --platformer] [--shots <folder>] [--chrome <path>]");
const example = args.includes("--example"), platformer = args.includes("--platformer");
const shots = value("--shots") && resolve(value("--shots"));
if (shots) await mkdir(shots, { recursive: true });
const chrome = value("--chrome") ?? process.env.CHROME_PATH ?? [
    "C:/Program Files/Google/Chrome/Application/chrome.exe",
    "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome", "/usr/bin/google-chrome", "/usr/bin/chromium",
].find(existsSync);
if (!chrome) throw new Error("Chrome was not found. Pass --chrome <path>.");

const pause = milliseconds => new Promise(done => setTimeout(done, milliseconds));
/** Calls `check` until it returns something, for at most `seconds`. */
async function until(what, check, seconds = 20) {
    const end = Date.now() + seconds * 1000;
    for (;;) {
        const result = await check();
        if (result) return result;
        if (Date.now() > end) throw new Error(`Waited ${seconds} s for ${what}.`);
        await pause(50);
    }
}

const profile = await mkdtemp(join(tmpdir(), "vultured-phone-"));
const browser = spawn(chrome, ["--headless=new", "--mute-audio", "--remote-debugging-port=0", `--user-data-dir=${profile}`,
    "--no-first-run", "--no-default-browser-check", "--enable-unsafe-webgpu", "about:blank"], { stdio: "ignore" });
let socket;
try {
    const port = await until("Chrome", async () => existsSync(join(profile, "DevToolsActivePort"))
        && (await readFile(join(profile, "DevToolsActivePort"), "utf8")).split("\n")[0]);
    const [page] = (await (await fetch(`http://127.0.0.1:${port}/json/list`)).json()).filter(target => target.type === "page");
    socket = new WebSocket(page.webSocketDebuggerUrl);
    await new Promise((open, failed) => { socket.onopen = open; socket.onerror = failed; });
    const session = connect(socket);
    await run(session).catch(error => { console.error(session.logs.slice(-15).map(entry => `[${entry.type}] ${entry.text}`).join("\n")); throw error; });
    console.log("Vultured Web: phone emulation passed. This is desktop Chrome in a phone's shape, not a phone.");
} finally {
    socket?.close();
    browser.kill();
    await until("Chrome to close", () => browser.exitCode !== null || browser.signalCode !== null, 10).catch(() => { });
    await rm(profile, { recursive: true, force: true, maxRetries: 10, retryDelay: 300 }).catch(() => { });
}

function connect(channel) {
    let id = 0;
    const waiting = new Map();
    const logs = [];
    channel.onmessage = ({ data }) => {
        const message = JSON.parse(data);
        if (message.id) {
            const [done, failed] = waiting.get(message.id);
            waiting.delete(message.id);
            if (message.error) failed(new Error(message.error.message)); else done(message.result);
        } else if (message.method === "Runtime.consoleAPICalled")
            logs.push({ type: message.params.type, text: message.params.args.map(arg => arg.value ?? arg.description ?? "").join(" ") });
        else if (message.method === "Runtime.exceptionThrown")
            logs.push({ type: "error", text: message.params.exceptionDetails.exception?.description ?? message.params.exceptionDetails.text });
    };
    const send = (method, params = {}) => new Promise((done, failed) => {
        waiting.set(++id, [done, failed]);
        channel.send(JSON.stringify({ id, method, params }));
    });
    return { send, logs };
}

async function run({ send, logs }) {
    const evaluate = async expression => {
        const { result, exceptionDetails } = await send("Runtime.evaluate", { expression, awaitPromise: true, returnByValue: true });
        if (exceptionDetails) throw new Error(exceptionDetails.exception?.description ?? exceptionDetails.text);
        return result.value;
    };
    const logged = (pattern, seconds) => until(`the log to have ${pattern}`, () => logs.find(entry => pattern.test(entry.text)), seconds);
    const shot = async name => {
        if (!shots) return;
        const { data } = await send("Page.captureScreenshot", { format: "png" });
        await writeFile(join(shots, `${name}.png`), Buffer.from(data, "base64"));
    };
    const touch = async (type, ...points) => {
        await send("Input.dispatchTouchEvent", { type, touchPoints: points.map(([finger, x, y]) => ({ id: finger, x, y })) });
        await pause(60);
    };
    const tap = async (x, y) => { await touch("touchStart", [1, x, y]); await touch("touchEnd"); };
    const screen = async (width, height, angle, insets) => {
        await send("Emulation.setDeviceMetricsOverride", {
            width, height, deviceScaleFactor: 2.625, mobile: true, screenWidth: width, screenHeight: height,
            screenOrientation: { type: angle ? "landscapePrimary" : "portraitPrimary", angle },
        });
        await send("Emulation.setSafeAreaInsetsOverride", { insets });
    };
    const canvas = () => evaluate(`(() => { const c = document.querySelector("canvas"), r = c.getBoundingClientRect();
        return { width: c.width, height: c.height, left: r.left, top: r.top, cssWidth: r.width, cssHeight: r.height }; })()`);
    const settles = (width, height) => until(`a canvas of ${width} by ${height}`, async () => {
        const size = await canvas();
        return Math.abs(size.width - width) <= 1 && Math.abs(size.height - height) <= 1 && size;
    }, 5);
    const state = () => evaluate(`document.querySelector("[role=status]").dataset.state`);
    const running = () => until("the game to run", async () => {
        if (await state() === "error") throw new Error(await evaluate(`document.querySelector("[role=status]").textContent`));
        return await state() === "running";
    }, 120);

    for (const domain of ["Page", "Runtime"]) await send(`${domain}.enable`);
    await send("Emulation.setUserAgentOverride", {
        userAgent: "Mozilla/5.0 (Linux; Android 16; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/144.0.0.0 Mobile Safari/537.36", platform: "Android",
        userAgentMetadata: { platform: "Android", platformVersion: "16", architecture: "", model: "Emulated phone", mobile: true },
    });
    await send("Emulation.setTouchEmulationEnabled", { enabled: true, maxTouchPoints: 5 });
    await screen(412, 915, 0, { top: 30, bottom: 24 });

    // Pads and a tab in the background are the page's own objects here: Chrome has no command for either.
    const { identifier: stubs } = await send("Page.addScriptToEvaluateOnNewDocument", { source: `
        window.testPads = []; window.testRumbles = 0; window.testHidden = false;
        const fullscreen = Element.prototype.requestFullscreen;
        Element.prototype.requestFullscreen = function (options) {
            window.testFullscreen = { active: navigator.userActivation.isActive, ...options };
            return fullscreen.call(this, options);
        };
        navigator.getGamepads = () => window.testPads;
        window.testPad = (pressed = [], axes = [0, 0, 0, 0]) => ({ id: "Emulated pad (STANDARD GAMEPAD)", index: 0, connected: true, mapping: "standard", axes,
            buttons: Array.from({ length: 17 }, (_, i) => ({ pressed: pressed.includes(i), value: pressed.includes(i) ? 1 : 0 })),
            vibrationActuator: { playEffect: () => (window.testRumbles++, Promise.resolve()), reset: () => Promise.resolve() } });
        for (const [name, read] of [["hidden", () => window.testHidden], ["visibilityState", () => window.testHidden ? "hidden" : "visible"]])
            Object.defineProperty(document, name, { get: read });
        window.testHide = hidden => { window.testHidden = hidden; document.dispatchEvent(new Event("visibilitychange")); };` });
    const press = async button => {
        await evaluate(`window.testPads = [testPad([${button}])]; undefined`);
        await pause(120);
        await evaluate(`window.testPads = [testPad()]; undefined`);
        await pause(120);
    };

    await send("Page.navigate", { url: url + (url.includes("?") ? "&" : "?") + "debug" });
    await running();
    await pause(500);

    // The mobile preset draws 1.5 pixels to a CSS pixel of a screen that has 2.625, over the whole page.
    const preset = JSON.parse(await evaluate(`fetch("./player.json").then(r => r.text())`)).web.mobile.maxPixelRatio;
    const ratio = Math.min(preset || Infinity, 2.625);
    let size = await settles(412 * ratio, 915 * ratio);
    assert.deepEqual([size.left, size.top, size.cssWidth, size.cssHeight], [0, 0, 412, 915], "The canvas fills the phone.");
    await shot("portrait");

    // The browser's bar slides in, then the player turns the phone.
    await screen(412, 859, 0, { top: 0, bottom: 24 });
    await settles(412 * ratio, 859 * ratio);
    await screen(915, 412, 90, { left: 30, bottom: 21 });
    size = await settles(915 * ratio, 412 * ratio);
    assert.equal(size.cssWidth, 915);
    assert.equal(await evaluate("scrollX + scrollY + document.scrollingElement.scrollTop"), 0);
    await shot("landscape");

    // The first tap turns on the sound and asks for fullscreen, which headless Chrome grants to no page: the request must come
    // from the gesture, and the game must go on in the page. web-phone-checks.mjs has the granted half. Fingers never scroll, zoom, select or open a menu.
    await evaluate(`window.testMenu = 0; document.addEventListener("contextmenu", event => { if (!event.defaultPrevented) testMenu++; }); undefined`);
    await tap(460, 60);
    assert.deepEqual(await until("the fullscreen request", () => evaluate("window.testFullscreen"), 5), { active: true, navigationUI: "hide" });
    await until("the sound", () => evaluate(`document.querySelector("footer button").textContent === "Audio enabled"`), 5);
    await touch("touchStart", [1, 400, 200], [2, 500, 200]);
    await touch("touchMove", [1, 300, 100], [2, 600, 300]);
    await touch("touchEnd");
    await touch("touchStart", [1, 450, 200]);
    await pause(900);
    await touch("touchEnd");
    assert.deepEqual(await evaluate(`[scrollX, scrollY, visualViewport.scale, String(getSelection()), testMenu]`), [0, 0, 1, "", 0]);

    // Chrome's own opinion on whether the game installs.
    if (JSON.parse(await evaluate(`fetch("./player.json").then(r => r.text())`)).web.installable) {
        const { errors, data } = await send("Page.getAppManifest");
        assert.deepEqual(errors, []);
        assert.match(data, /"start_url"/);
        const { installabilityErrors } = await send("Page.getInstallabilityErrors");
        assert.deepEqual(installabilityErrors, []);
    }

    if (example) await playExample({ evaluate, logged, logs, touch, tap, press, shot });
    if (platformer) await playPlatformer({ evaluate, logs, touch, tap, press, shot });

    // Out of sight nothing runs; back in sight the game goes on without a jump.
    await evaluate("vulturedWeb.stats(); testHide(true)");
    await pause(100);
    await evaluate("vulturedWeb.stats(); undefined");
    await pause(500);
    assert.equal(await evaluate("vulturedWeb.stats().cpu.frames"), 0, "A hidden page draws no frames.");
    await evaluate("testHide(false)");
    await until("frames again", async () => await evaluate("vulturedWeb.stats().cpu.frames") > 0, 5);
    assert.equal(await state(), "running");
    const errors = logs.filter(entry => entry.type === "error");
    assert.deepEqual(errors, [], "The console has no errors.");

    // A browser without WebGPU says so in words, over the page and not in the console alone.
    await send("Page.removeScriptToEvaluateOnNewDocument", { identifier: stubs });
    await send("Page.addScriptToEvaluateOnNewDocument", { source: `Object.defineProperty(Navigator.prototype, "gpu", { get: () => undefined });` });
    await screen(412, 915, 0, { top: 30, bottom: 24 });
    await send("Page.reload");
    const message = await until("the message", () => evaluate(`document.querySelector("#loading")?.hidden === false
        && document.querySelector("[role=status]").dataset.state === "error" && document.querySelector("#loading p").textContent`), 60);
    assert.match(message, /no WebGPU.*Chrome on Android/);
    await shot("no-webgpu");
}

/** The 2D platformer template: a stick at the lower left, Jump at the lower right and Menu above it. */
async function playPlatformer({ evaluate, logs, touch, tap, press, shot }) {
    const falls = () => logs.filter(entry => /The player went back to/.test(entry.text)).length;
    // Without a jump the walk to the right ends in the first pit; with the menu open the game stands still.
    await touch("touchStart", [1, 184, 297]);
    await until("the first pit", () => falls() === 1, 15);
    await touch("touchStart", [1, 184, 297], [2, 835, 303]);
    await pause(150);
    await shot("platformer-jump");
    await touch("touchEnd");
    await tap(861, 54);
    await pause(300);
    await shot("platformer-menu");
    await evaluate("window.testPads = [testPad([], [1, 0, 0, 0])]; undefined");
    await pause(6000);
    assert.equal(falls(), 1, "The level waits behind the menu.");
    await press(1);
    await evaluate("window.testPads = [testPad([], [1, 0, 0, 0])]; undefined");
    await until("the first pit with a pad", () => falls() === 2, 15);
    await evaluate("window.testPads = [testPad()]; undefined");
}

/** samples/Web: PhoneControls.cs has a stick at the lower left, a menu button at the lower right and a look by drag. */
async function playExample({ evaluate, logged, logs, touch, tap, press, shot }) {
    await logged(/Handheld True, quality Low, at most 1\.5/);
    await logged(/Window Windowed 1373 x 618, safe area 30 0 0 21/);
    // Two thumbs at once: one walks and the other looks.
    await touch("touchStart", [1, 116, 249]);
    await touch("touchStart", [1, 116, 249], [2, 600, 150]);
    await touch("touchMove", [1, 116, 200], [2, 680, 140]);
    await new Promise(done => setTimeout(done, 600));
    await shot("two-thumbs");
    await touch("touchEnd");

    await tap(859, 279);
    await logged(/Settings menu opened with Touch/);
    await shot("settings");

    // The pad appears, closes the menu with its right button and opens it again with Start, which shakes it.
    await evaluate("window.testPads = [testPad()]; undefined");
    await logged(/Gamepad Emulated pad .* for player 0/);
    await press(1);
    await press(9);
    await logged(/Settings menu opened with Gamepad/);
    assert.ok(await evaluate("testRumbles") > 0, "The pad shook.");
    await shot("settings-pad");

    // On the page of the controls a finger drags the list up and picks the pad's button for Menu; the pad then answers.
    const opened = () => logs.filter(entry => /Settings menu opened with Gamepad/.test(entry.text)).length;
    await tap(276, 84);
    await touch("touchStart", [1, 300, 280]);
    for (let y = 270; y >= 120; y -= 10) await touch("touchMove", [1, 300, y]);
    await touch("touchEnd");
    await tap(726, 295);
    await press(4);
    await shot("rebound");
    await tap(823, 343);
    const before = opened();
    await press(9);
    await pause(200);
    assert.equal(opened(), before, "Start no longer opens the menu.");
    await press(4);
    await until("the menu on its new button", () => opened() === before + 1, 5);
    await press(1);
}
