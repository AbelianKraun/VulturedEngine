/**
 * App.Window for the page: canvas size, title, frame-rate cap and fullscreen. Browsers start fullscreen only during a user
 * gesture, so a wish waits here for the next click or key press. `changed(active)` tells the player when it starts or ends.
 */
export function createWindow(canvas, { titled, changed }) {
    let wanted = false;
    let busy = false;
    let cap = 0;
    const active = () => document.fullscreenElement === canvas;

    // Runs on gestures and after every frame: a script asks in its Update, just after the key press that made it ask.
    function sync(gesture) {
        if (busy || wanted === active()) return;
        if (wanted && !(gesture || navigator.userActivation?.isActive)) return;
        busy = true;
        const request = wanted ? canvas.requestFullscreen?.() ?? Promise.reject(new Error("not supported")) : document.exitFullscreen();
        request.catch(error => {
            // An embedded page needs the fullscreen permission. Without it the game goes on in the page.
            console.info("The browser refused to change fullscreen:", error.message);
            wanted = active();
            changed(wanted);
        }).finally(() => { busy = false; });
    }

    document.addEventListener("fullscreenchange", () => {
        // Esc leaves fullscreen without asking the game.
        if (!active()) wanted = false;
        changed(active());
    });
    canvas.addEventListener("pointerup", () => sync(true));
    canvas.addEventListener("keydown", event => { if (event.key !== "Escape") sync(true); });

    return {
        sync,
        /** Whether a frame at `now` keeps under the cap. A display shows whole refreshes, so 45 on a 60 Hz one gives 30. */
        due: (now, previous) => cap <= 0 || previous === undefined || now - previous >= 1000 / cap - 1,
        imports: {
            windowApply(fullscreen, width, height, frameRateCap, title) {
                wanted = fullscreen;
                cap = frameRateCap;
                const sized = width > 0;
                canvas.style.placeSelf = sized ? "center" : "";
                canvas.style.maxWidth = canvas.style.maxHeight = sized ? "100%" : "";
                canvas.style.width = sized ? `${width}px` : "";
                canvas.style.height = sized ? `${height}px` : "";
                if (title !== document.title) titled(title);
            },
            windowMeasure: () => [canvas.clientWidth, canvas.clientHeight, screen.width, screen.height]
                .map(size => Math.max(1, Math.round(size * devicePixelRatio))),
        },
    };
}
