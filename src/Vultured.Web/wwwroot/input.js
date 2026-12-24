/** Keys, mouse, fingers and gamepads of the page, sent to the player's exports. */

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

/**
 * Listens on the canvas. `handheld` devices never capture the mouse: a drag stands for its movement there.
 * Returns `capture()`, which starts the pointer lock a script asked for, and `locked()`.
 */
export function bindInput(canvas, player, { handheld = false } = {}) {
    const locked = () => document.pointerLockElement === canvas;

    // Browsers grant pointer lock only during a user gesture: a click captures the mouse when a script asked for it.
    function capture() {
        if (!player.WantsPointerLock() || locked()) return;
        // Without a lock the script gets its cursor back, or the GUI would wait for one that never comes.
        if (handheld || !canvas.requestPointerLock) player.PointerLocked(false);
        else canvas.requestPointerLock()?.catch?.(() => player.PointerLocked(false));
    }

    function keyboard(event, down) {
        const code = event.code;
        // A printed character goes to GUI text fields as well as the key itself, as Silk.NET's KeyChar does on desktop.
        if (down && event.key.length === 1 && !event.ctrlKey && !event.metaKey && !event.altKey) {
            event.preventDefault();
            player.TypeText(event.key);
        }
        const name = keyNames[code] ??
            (/^Key[A-Z]$/.test(code) ? code.slice(3) : /^Digit[0-9]$/.test(code) ? `Number${code.slice(5)}` :
                /^Numpad[0-9]$/.test(code) ? `Keypad${code.slice(6)}` : /^F([1-9]|1[0-2])$/.test(code) ? code : undefined);
        if (!name || event.altKey || event.metaKey || (event.ctrlKey && !code.startsWith("Control"))) return;
        // Tab leaves the canvas, and reload, fullscreen and the developer tools stay the browser's too.
        if (!["Tab", "F5", "F11", "F12"].includes(code)) event.preventDefault();
        player.Keyboard(name, down);
    }

    // Under a pointer lock the cursor stays put; the position scripts read keeps moving by the raw motion, as on desktop,
    // in pixels of the screen whatever the resolution of the canvas.
    let mouse = [0, 0];
    const point = event => {
        const rect = canvas.getBoundingClientRect();
        return [(event.clientX - rect.left) * canvas.width / rect.width, (event.clientY - rect.top) * canvas.height / rect.height];
    };
    const position = event => {
        mouse = locked()
            ? [mouse[0] + event.movementX * devicePixelRatio, mouse[1] + event.movementY * devicePixelRatio]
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
    // The canvas keeps its gestures: no long-press menu, no text selection and no pinch zoom, which Safari reports by its
    // own event. The style sheet turns off scrolling and the rest.
    for (const name of ["contextmenu", "selectstart", "gesturestart"])
        canvas.addEventListener(name, event => event.preventDefault());
    canvas.addEventListener("blur", () => player.ResetInput());
    window.addEventListener("blur", () => player.ResetInput());
    return { capture, locked };
}

/**
 * The Gamepad API has no input events: `poll(player)` reads the pads once per frame. A pad shows up after its first
 * button press. `rumble(index, low, high)` sets motor speeds that last until the next call, while a browser effect has a
 * length: polling renews the effect, so a pad stops by itself when the tab goes to the background.
 */
export function createGamepads(read = () => navigator.getGamepads?.(), now = () => performance.now()) {
    const pads = new Map();
    const rumbles = new Map();

    function list() {
        // Without a secure context, or in a frame without the permission, there are none.
        try { return read() ?? []; } catch { return []; }
    }

    function rumble(index, low, high) {
        const actuator = list()[index]?.vibrationActuator;
        const on = low > 0 || high > 0;
        if (on) rumbles.set(index, { low, high, until: now() + 800 });
        else rumbles.delete(index);
        const effect = on ? actuator?.playEffect?.("dual-rumble", { duration: 1000, strongMagnitude: low, weakMagnitude: high }) : actuator?.reset?.();
        effect?.catch?.(() => { });
    }

    return {
        rumble,
        stop() { for (const index of [...rumbles.keys()]) rumble(index, 0, 0); },
        poll(player) {
            const present = new Set();
            for (const pad of list()) {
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
            for (const index of [...pads.keys()])
                if (!present.has(index)) {
                    pads.delete(index);
                    rumbles.delete(index);
                    player.GamepadDisconnected(index);
                }
            for (const [index, { low, high, until }] of [...rumbles])
                if (now() > until) rumble(index, low, high);
        },
    };
}
