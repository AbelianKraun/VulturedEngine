/**
 * What the player needs to know about the device and the page it runs on. Everything here is a plain function of its
 * arguments, so tools/web-phone-checks.mjs runs it under Node.
 */

/** Whether a finger is the main pointer: a phone or a tablet, and not a laptop whose screen also takes touches. */
export function isHandheld({ mobile, touchPoints, coarsePointer }) {
    return Boolean(mobile || (touchPoints > 0 && coarsePointer));
}

/**
 * Whether the export's mobile preset is in force. `?mobile` in the address turns it on for a test on a computer and
 * `?mobile=off` turns it off on a phone.
 */
export function usesMobilePreset(preset, handheld, search = "") {
    if (!preset) return false;
    const asked = new URLSearchParams(search).get("mobile");
    if (asked !== null) return asked !== "off";
    return preset.use === "Always" || (preset.use !== "Never" && handheld);
}

/**
 * The pixels of a canvas of `width` by `height` CSS pixels and how many of them make one CSS pixel. The sharpness of the
 * screen counts up to `maxPixelRatio` (0 for all of it). A canvas past `limit` shrinks as a whole, so the
 * picture keeps its shape. `device` is the size the browser measured in whole screen pixels, when it did.
 */
export function canvasSize({ width, height, pixelRatio, maxPixelRatio = 0, limit = 8192, device }) {
    width = Math.max(1, width);
    height = Math.max(1, height);
    const ratio = Math.min(pixelRatio, maxPixelRatio > 0 ? maxPixelRatio : Infinity, limit / width, limit / height);
    // At full sharpness one canvas pixel must be one screen pixel, or the browser resamples the picture and blurs it. The
    // measurement arrives after layout, so it only counts while it agrees with the size of now.
    if (device && ratio === pixelRatio && Math.abs(device[0] - width * ratio) < 1 && Math.abs(device[1] - height * ratio) < 1)
        return { width: device[0], height: device[1], ratio };
    return { width: Math.max(1, Math.round(width * ratio)), height: Math.max(1, Math.round(height * ratio)), ratio };
}

/**
 * How far notches, rounded corners and system bars reach into the canvas, as [left, top, right, bottom] in CSS pixels.
 * `insets` are those of the viewport, whose edges the canvas does not have to touch.
 */
export function safeArea(insets, canvas, viewport) {
    const [left, top, right, bottom] = insets;
    return [left - canvas.left, top - canvas.top, right - (viewport.width - canvas.right), bottom - (viewport.height - canvas.bottom)]
        .map(inset => Math.max(0, Math.round(inset)));
}

/** Why the page cannot draw, for the player to read, or undefined when it can. */
export function webGpuProblem({ secure = true, gpu, adapter, sampledTextures, needed }) {
    if (!gpu) return secure
        ? "This browser has no WebGPU, which this game draws with. Try an up-to-date Chrome on Android 12 or later, Safari on iOS 26 or later, or Chrome or Edge on a computer."
        : "This page was opened over an insecure address, where browsers turn WebGPU off. Open it with https://, or on localhost.";
    if (!adapter) return "WebGPU found no graphics hardware it can use here. Update the browser and the system, or try another device.";
    if (sampledTextures < needed)
        return `This device's graphics hardware is too limited for this game: it reads ${sampledTextures} textures per shader stage through WebGPU, and the player needs ${needed}.`;
    return undefined;
}

/** What the browser says about the device. */
export function describeDevice() {
    const touchPoints = navigator.maxTouchPoints ?? 0;
    return {
        touch: touchPoints > 0,
        handheld: isHandheld({
            mobile: navigator.userAgentData?.mobile, touchPoints, coarsePointer: matchMedia("(pointer: coarse)").matches,
        }),
    };
}

/** Lets the browser install the game: the export wrote the web app manifest and the icons beside the page. */
export function offerInstall() {
    for (const [rel, href] of [["manifest", "./manifest.webmanifest"], ["icon", "./icon-192.png"], ["apple-touch-icon", "./icon-192.png"]]) {
        const link = document.querySelector(`link[rel=${rel}]`) ?? document.createElement("link");
        link.rel = rel;
        link.href = href;
        document.head.append(link);
    }
}
