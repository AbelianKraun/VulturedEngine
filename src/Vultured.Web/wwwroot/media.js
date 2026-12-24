import { createAudio } from "./audio.js";

export function createMedia(button, canvas, removeVideoTexture) {
    const videos = new Map();
    const audio = createAudio(() => {
        for (const video of videos.values()) updateVideo(video);
        button.textContent = "Audio enabled";
        button.disabled = true;
    });

    function removeVideo(id) {
        const video = videos.get(id);
        if (!video) return;
        const url = video.src;
        if (video.frameCallback !== undefined) video.cancelVideoFrameCallback(video.frameCallback);
        video.pause();
        video.removeAttribute("src");
        video.load();
        URL.revokeObjectURL(url);
        audio.forgetVideo(video);
        videos.delete(id);
        removeVideoTexture(id);
    }

    function updateVideo(video) {
        video.muted = !audio.enabled;
        if (audio.enabled) audio.routeVideo(video);
        if (video.wantsPlayback) video.play().catch(error => {
            if (error.name !== "NotAllowedError" && error.name !== "AbortError")
                console.warn("Vultured Web could not play the video", error);
        });
        else video.pause();
    }

    const unlock = () => audio.enable().catch(error => {
        button.textContent = "Retry audio";
        console.error(error);
    });
    button.addEventListener("click", () => unlock().then(() => canvas.focus()));
    // Browsers start audio only from a gesture: the first click or key press in the game counts as one.
    // A finger counts only once it is lifted.
    canvas.addEventListener("pointerdown", unlock);
    canvas.addEventListener("pointerup", unlock);
    canvas.addEventListener("keydown", unlock);

    return {
        videos,
        listen: () => audio.listen(),
        /** Holds every sound and video where it is while the page is out of sight. */
        suspend() {
            audio.suspend();
            for (const video of videos.values()) video.pause();
        },
        resume() {
            audio.resume();
            for (const video of videos.values()) updateVideo(video);
        },
        imports: {
            ...audio.imports,
            addVideo(id, file, bytes) {
                removeVideo(id);
                const video = document.createElement("video");
                video.playsInline = true;
                video.preload = "auto";
                video.muted = !audio.enabled;
                video.bus = "Master";
                video.preservesPitch = false;
                video.endings = 0;
                // Each picture the browser presents, where it reports them; until then a new time stands for a new picture.
                video.presented = 0;
                video.mediaTime = 0;
                video.frameKey = () => video.presented > 0 ? -video.presented : video.currentTime;
                const onFrame = (now, metadata) => {
                    video.presented++;
                    video.mediaTime = metadata.mediaTime;
                    video.frameCallback = video.requestVideoFrameCallback(onFrame);
                };
                video.frameCallback = video.requestVideoFrameCallback?.(onFrame);
                // The element never loops by itself, so every end counts once for VideoPlayer.EndOfStream.
                video.addEventListener("ended", () => {
                    video.endings++;
                    if (video.wantsLoop) {
                        video.currentTime = 0;
                        updateVideo(video);
                    } else video.wantsPlayback = false;
                });
                const extension = file.split(".").pop().toLowerCase();
                const type = { webm: "video/webm", mp4: "video/mp4", ogv: "video/ogg" }[extension] ?? "";
                video.src = URL.createObjectURL(new Blob([bytes], { type }));
                videos.set(id, video);
            },
            setVideo(id, playing, loop, volume, rate) {
                const video = videos.get(id);
                video.wantsPlayback = playing;
                video.wantsLoop = loop;
                video.volume = Math.min(1, Math.max(0, volume));
                video.playbackRate = rate;
                updateVideo(video);
            },
            setVideoBus(id, bus) {
                const video = videos.get(id);
                video.bus = bus;
                updateVideo(video);
            },
            seekVideo(id, seconds) {
                videos.get(id).currentTime = seconds;
            },
            // Per id: ready state, time, duration, ends, width, height, error code, seeking, dropped frames, the presented
            // picture's key and its media time.
            readVideos(ids) {
                const states = [];
                for (const id of ids.split("\n")) {
                    const video = videos.get(id);
                    states.push(video.readyState, video.currentTime, Number.isFinite(video.duration) ? video.duration : 0,
                        video.endings, video.videoWidth, video.videoHeight, video.error?.code ?? 0, video.seeking ? 1 : 0,
                        video.getVideoPlaybackQuality?.().droppedVideoFrames ?? 0, video.frameKey(),
                        video.presented > 0 ? video.mediaTime : video.currentTime);
                }
                return states;
            },
            removeVideo,
        },
        dispose() {
            for (const id of videos.keys()) removeVideo(id);
            audio.dispose();
        },
    };
}
