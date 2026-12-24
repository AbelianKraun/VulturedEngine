import { canvasSize, safeArea } from "./page.js";

/**
 * App.Window for the page: canvas size and sharpness, title, frame-rate cap, fullscreen, orientation and safe area. Browsers
 * start fullscreen only during a user gesture, so a wish waits here for the next click, tap or key press. `changed(active)`
 * tells the player when it starts or ends.
 */
export function createWindow(canvas, { titled, changed }) {
    let wanted = false;
    let busy = false;
    let cap = 0;
    let maxPixelRatio = 0;
    let orientation = "any";
    let turned = false;
    let device;
    let insets;
    const active = () => document.fullscreenElement === canvas;

    // The viewport's insets are only in CSS, so an element without size carries them as its padding.
    const probe = document.createElement("div");
    probe.style.cssText = "position:fixed;visibility:hidden;pointer-events:none;padding:"
        + ["top", "right", "bottom", "left"].map(side => `env(safe-area-inset-${side}, 0px)`).join(" ");
    document.body.append(probe);
    const moved = () => { insets = undefined; };
    for (const name of ["resize", "orientationchange"]) window.addEventListener(name, moved);

    // Fractional pixel ratios leave the canvas a fraction of a pixel off; this is what it covers on the screen.
    const observer = new ResizeObserver(([entry]) => {
        const box = entry.devicePixelContentBoxSize?.[0];
        device = box && [box.inlineSize, box.blockSize];
        moved();
    });
    try { observer.observe(canvas, { box: "device-pixel-content-box" }); }
    catch { observer.observe(canvas); }

    const measure = limit => canvasSize({
        width: canvas.clientWidth, height: canvas.clientHeight, pixelRatio: devicePixelRatio, maxPixelRatio, limit, device,
    });

    function readInsets() {
        const style = getComputedStyle(probe);
        return safeArea([style.paddingLeft, style.paddingTop, style.paddingRight, style.paddingBottom].map(parseFloat),
            canvas.getBoundingClientRect(), { width: innerWidth, height: innerHeight });
    }

    // Phones turn the screen only for a fullscreen page or an installed app, and iOS not at all.
    function turn() {
        const locks = orientation !== "any" && (active() || matchMedia("(display-mode: fullscreen), (display-mode: standalone)").matches);
        if (locks) {
            turned = true;
            (screen.orientation?.lock?.(orientation) ?? Promise.reject(new Error("not supported")))
                .catch(error => console.info(`The browser does not keep the screen ${orientation}:`, error.message));
        } else if (turned) {
            turned = false;
            screen.orientation?.unlock?.();
        }
    }

    // Runs on gestures and after every frame: a script asks in its Update, just after the key press that made it ask.
    function sync(gesture) {
        if (busy || wanted === active()) return;
        if (wanted && !(gesture || navigator.userActivation?.isActive)) return;
        busy = true;
        const request = wanted ? canvas.requestFullscreen?.({ navigationUI: "hide" }) ?? Promise.reject(new Error("not supported")) : document.exitFullscreen();
        request.catch(error => {
            // An embedded page needs the fullscreen permission. Without it the game goes on in the page.
            console.info("The browser refused to change fullscreen:", error.message);
            wanted = active();
            changed(wanted);
        }).finally(() => { busy = false; });
    }

    document.addEventListener("fullscreenchange", () => {
        // Esc, or a phone's back gesture, leaves fullscreen without asking the game.
        if (!active()) wanted = false;
        moved();
        turn();
        changed(active());
    });
    canvas.addEventListener("pointerup", () => sync(true));
    canvas.addEventListener("keydown", event => { if (event.key !== "Escape") sync(true); });

    return {
        sync,
        measure,
        /** The safe area as [left, top, right, bottom] when it may have changed since the last call. */
        takeInsets() {
            if (insets) return undefined;
            return insets = readInsets();
        },
        /** Whether a frame at `now` keeps under the cap. A display shows whole refreshes, so 45 on a 60 Hz one gives 30. */
        due: (now, previous) => cap <= 0 || previous === undefined || now - previous >= 1000 / cap - 1,
        imports: {
            windowApply(fullscreen, width, height, frameRateCap, title, pixelRatioLimit, screenOrientation) {
                wanted = fullscreen;
                cap = frameRateCap;
                maxPixelRatio = pixelRatioLimit;
                const sized = width > 0;
                canvas.style.placeSelf = sized ? "center" : "";
                canvas.style.maxWidth = canvas.style.maxHeight = sized ? "100%" : "";
                canvas.style.width = sized ? `${width}px` : "";
                canvas.style.height = sized ? `${height}px` : "";
                moved();
                if (orientation !== screenOrientation) {
                    orientation = screenOrientation;
                    turn();
                }
                if (title !== document.title) titled(title);
            },
            windowMeasure() {
                const { width, height } = measure();
                return [width, height, ...[screen.width, screen.height].map(size => Math.max(1, Math.round(size * devicePixelRatio))), ...readInsets()];
            },
        },
    };
}
