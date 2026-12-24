// Pictures and clips of the game, offered as downloads. The renderer copies its finished picture into the canvas of a tap:
// for a clip whenever a frame is due, which MediaRecorder encodes off the page's thread, and for a picture once.
const CONTAINERS = {
    Mp4: ["video/mp4;codecs=avc1.640034,mp4a.40.2", "video/mp4;codecs=avc1.42E034,mp4a.40.2", "video/mp4;codecs=avc1.42E01F,opus", "video/mp4"],
    WebM: ["video/webm;codecs=vp9,opus", "video/webm;codecs=vp8,opus", "video/webm"],
};

/** The container and codecs to record, or an error that says why there are none. */
export function chooseVideo(format, supports) {
    if (format === "Images") throw new Error("The browser records no image sequences: use Auto, Mp4 or WebM.");
    const types = format === "Auto" ? [...CONTAINERS.Mp4, ...CONTAINERS.WebM] : CONTAINERS[format];
    const type = types.find(supports);
    if (!type) throw new Error(`This browser does not record ${format === "Auto" ? "video" : format}.`);
    return type;
}

/** Whether a frame `seconds` into a clip belongs in it, and its number. It may come half a frame early, as on desktop. */
export function duePlace(seconds, rate, last) {
    const place = seconds * rate;
    return place >= last + 0.5 ? Math.max(last + 1, Math.round(place)) : undefined;
}

export function createCaptures(audio, answer, limit) {
    const taps = [];
    const clips = new Map();
    let size;

    function download(blob, name) {
        const link = document.createElement("a");
        link.href = URL.createObjectURL(blob);
        link.download = name;
        link.click();
        // The browser reads the address when it starts the download, which may take a moment.
        setTimeout(() => URL.revokeObjectURL(link.href), 60000);
    }

    function surface(width, height) {
        const canvas = document.createElement("canvas");
        [canvas.width, canvas.height] = [width, height];
        return canvas;
    }

    const forget = tap => {
        const index = taps.indexOf(tap);
        if (index >= 0) taps.splice(index, 1);
    };

    // One MediaRecorder on the clip's tracks. Its frames and seconds count from its own start.
    function record(clip) {
        const take = { began: performance.now(), frames: clip.frames, blobs: [] };
        take.recorder = new MediaRecorder(clip.stream, { mimeType: clip.type, videoBitsPerSecond: clip.bitrate, audioBitsPerSecond: 192000 });
        take.recorder.ondataavailable = event => take.blobs.push(event.data);
        take.recorder.onerror = event => {
            end(clip);
            answer(clip.id, "", 0, 0, 0, `The clip broke off: ${event.error?.message ?? "the browser stopped the encoder"}.`);
        };
        take.recorder.start();
        clip.takes.push(take);
    }

    function finish(clip, take, name) {
        const seconds = (performance.now() - take.began) / 1000;
        const frames = clip.frames - take.frames;
        clip.takes.splice(clip.takes.indexOf(take), 1);
        take.recorder.onstop = () => {
            const blob = new Blob(take.blobs, { type: clip.type });
            if (!blob.size || !frames) return answer(clip.id, "", 0, 0, 0, "The clip ended before a frame was drawn.");
            const file = `${name}.${clip.type.startsWith("video/mp4") ? "mp4" : "webm"}`;
            download(blob, file);
            answer(clip.id, file, blob.size, seconds, frames, "");
        };
        take.recorder.stop();
    }

    // The last seconds come from two recordings in turns: a video cannot lose its beginning without being encoded again. The
    // older one holds between one and two times the seconds asked for, once that long has passed.
    function turn(clip) {
        while (clip.takes.length > 1) drop(clip.takes.shift());
        record(clip);
    }

    function drop(take) {
        take.recorder.ondataavailable = take.recorder.onerror = null;
        if (take.recorder.state !== "inactive") take.recorder.stop();
    }

    function end(clip) {
        clearInterval(clip.timer);
        forget(clip.tap);
        clips.delete(clip.id);
        clip.takes.splice(0).forEach(drop);
        release(clip);
    }

    function release(clip) {
        clip.stream.getVideoTracks().forEach(track => track.stop());
        clip.sound?.stop();
    }

    return {
        taps,
        /** The size the game's picture is drawn at for a photo in place of the window's, if any. */
        get size() { return size; },
        imports: {
            captureLimit: limit,
            captureSize(width, height) { size = width ? { width, height } : undefined; },
            /** Saves the frame being drawn, with what the game draws over the scene or without. */
            capturePicture(id, width, height, hud, name) {
                const canvas = surface(width, height);
                const tap = {
                    canvas, hud, due: () => true,
                    drawn() {
                        forget(tap);
                        canvas.toBlob(blob => {
                            if (!blob) return answer(id, "", 0, 0, 0, "The browser could not write the picture.");
                            download(blob, `${name}.png`);
                            answer(id, `${name}.png`, blob.size, 0, 0, "");
                        }, "image/png");
                    },
                };
                taps.push(tap);
            },
            /** Starts a clip, or with `keep` the last seconds. Returns what encodes it, or "!" and why it cannot. */
            recordClip(id, width, height, rate, bitrate, withAudio, hud, format, keep) {
                try {
                    if (typeof MediaRecorder === "undefined") throw new Error("This browser does not record video.");
                    const type = chooseVideo(format, name => MediaRecorder.isTypeSupported(name));
                    const canvas = surface(width, height);
                    const stream = canvas.captureStream();
                    const sound = withAudio ? audio.listen() : undefined;
                    if (sound) stream.addTrack(sound.track);
                    const clip = { id, type, bitrate, stream, sound, frames: 0, takes: [] };
                    const began = performance.now();
                    let last = -1;
                    clip.tap = {
                        canvas, hud,
                        due() {
                            const place = duePlace((performance.now() - began) / 1000, rate, last);
                            if (place === undefined) return false;
                            last = place;
                            return true;
                        },
                        drawn() {
                            clip.frames++;
                        },
                    };
                    taps.push(clip.tap);
                    clips.set(id, clip);
                    record(clip);
                    if (keep > 0) clip.timer = setInterval(() => turn(clip), keep * 1000);
                    clip.keep = keep;
                    return type;
                } catch (error) { return `!${error.message}`; }
            },
            clipFrames: id => clips.get(id)?.frames ?? 0,
            /** Ends a clip and downloads it, or downloads the last seconds and goes on. */
            saveClip(id, name) {
                const clip = clips.get(id);
                if (!clip) return answer(id, "", 0, 0, 0, "The clip had ended already.");
                if (clip.keep > 0) {
                    const take = clip.takes[0];
                    finish(clip, take, name);
                    // With the older one gone the younger goes on, or a new one when there was no other.
                    if (!clip.takes.length) record(clip);
                    return;
                }
                clearInterval(clip.timer);
                forget(clip.tap);
                clips.delete(id);
                clip.takes[0].recorder.addEventListener("stop", () => release(clip));
                finish(clip, clip.takes[0], name);
            },
            cancelClip(id) {
                const clip = clips.get(id);
                if (clip) end(clip);
            },
        },
        dispose() {
            for (const clip of [...clips.values()]) end(clip);
            taps.length = 0;
        },
    };
}
