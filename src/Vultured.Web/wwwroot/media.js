export function createMedia(button, canvas, removeVideoTexture) {
    const sounds = new Map();
    const voices = new Map();
    const videos = new Map();
    let context;
    let master;
    let masterVolume = 1;
    let listener = [0, 0, 0, 0, 0, -1, 0, 1, 0];
    let enabled = false;

    function audioBuffer(sound) {
        if (!sound.buffer) {
            const frames = sound.samples.length / sound.channels;
            sound.buffer = context.createBuffer(sound.channels, frames, sound.sampleRate);
            for (let channel = 0; channel < sound.channels; channel++) {
                const output = sound.buffer.getChannelData(channel);
                for (let i = 0; i < frames; i++) output[i] = sound.samples[i * sound.channels + channel] / 32768;
            }
            sound.samples = undefined;
        }
        return sound.buffer;
    }

    // A voice keeps its settings while silent; its node chain exists only while it plays.
    function route(voice) {
        voice.gainNode.disconnect();
        if (voice.spatial) {
            voice.panner ??= Object.assign(context.createPanner(), { panningModel: "HRTF", rolloffFactor: 0 });
            setPosition(voice.panner, ...voice.position);
            voice.gainNode.connect(voice.panner).connect(master);
        } else voice.gainNode.connect(master);
        voice.routedSpatial = voice.spatial;
    }

    function startVoice(voice, offset = 0) {
        const sound = sounds.get(voice.sound);
        if (!sound || context?.state !== "running") return;
        stopNode(voice);
        voice.gainNode ??= context.createGain();
        voice.gainNode.gain.value = voice.gain;
        route(voice);
        const node = context.createBufferSource();
        node.buffer = audioBuffer(sound);
        node.loop = voice.loop;
        node.playbackRate.value = voice.pitch;
        node.connect(voice.gainNode);
        node.onended = () => {
            if (voice.node !== node) return;
            voice.node = undefined;
            voice.playing = false;
        };
        voice.node = node;
        voice.startedAt = context.currentTime - offset / voice.pitch;
        node.start(0, offset % node.buffer.duration);
    }

    function stopNode(voice) {
        const node = voice.node;
        voice.node = undefined;
        if (node) try { node.stop(); } catch { }
    }

    function enable() {
        if (enabled) return Promise.resolve();
        context ??= new AudioContext();
        master ??= context.createGain();
        master.gain.value = masterVolume;
        master.connect(context.destination);
        return context.resume().then(() => {
            if (enabled) return;
            enabled = true;
            applyListener();
            // One-shots asked for while the page was silent are gone; loops pick up where the game expects them.
            for (const voice of voices.values()) if (voice.playing && voice.loop) startVoice(voice);
            for (const video of videos.values()) updateVideo(video);
            button.textContent = "Audio enabled";
            button.disabled = true;
        });
    }

    function applyListener() {
        if (!context) return;
        const [x, y, z, fx, fy, fz, ux, uy, uz] = listener;
        const target = context.listener;
        setPosition(target, x, y, z);
        target.forwardX.value = fx;
        target.forwardY.value = fy;
        target.forwardZ.value = fz;
        target.upX.value = ux;
        target.upY.value = uy;
        target.upZ.value = uz;
    }

    function removeVideo(id) {
        const video = videos.get(id);
        if (!video) return;
        const url = video.src;
        if (video.frameCallback !== undefined) video.cancelVideoFrameCallback(video.frameCallback);
        video.pause();
        video.removeAttribute("src");
        video.load();
        URL.revokeObjectURL(url);
        videos.delete(id);
        removeVideoTexture(id);
    }

    function updateVideo(video) {
        video.muted = !enabled;
        if (video.wantsPlayback) video.play().catch(error => {
            if (error.name !== "NotAllowedError" && error.name !== "AbortError")
                console.warn("Vultured Web could not play the video", error);
        });
        else video.pause();
    }

    const unlock = () => enable().catch(error => {
        button.textContent = "Retry audio";
        console.error(error);
    });
    button.addEventListener("click", () => unlock().then(() => canvas.focus()));
    // Browsers start audio only from a gesture: the first click or key press in the game counts as one.
    canvas.addEventListener("pointerdown", unlock);
    canvas.addEventListener("keydown", unlock);

    return {
        videos,
        imports: {
            addSound(id, channels, sampleRate, bytes) {
                sounds.set(id, { channels, sampleRate, samples: new Int16Array(bytes.slice().buffer) });
            },
            releaseSound(id) { sounds.delete(id); },
            createVoice(id, sound) {
                voices.set(id, { sound, gain: 1, pitch: 1, loop: false, spatial: false, position: [0, 0, 0], playing: false });
            },
            updateVoice(id, gain, pitch, loop, spatial, x, y, z) {
                const voice = voices.get(id);
                Object.assign(voice, { gain: Math.max(0, gain), pitch: Math.max(0.01, pitch), loop, spatial, position: [x, y, z] });
                if (!voice.node) return;
                voice.gainNode.gain.value = voice.gain;
                voice.node.playbackRate.value = voice.pitch;
                voice.node.loop = loop;
                if (voice.routedSpatial !== spatial) route(voice);
                else if (spatial) setPosition(voice.panner, x, y, z);
            },
            playVoice(id) {
                const voice = voices.get(id);
                const offset = voice.paused ?? 0;
                voice.paused = undefined;
                voice.playing = true;
                startVoice(voice, offset);
            },
            pauseVoice(id) {
                const voice = voices.get(id);
                if (!voice.playing) return;
                voice.paused = voice.node ? (context.currentTime - voice.startedAt) * voice.pitch : 0;
                voice.playing = false;
                stopNode(voice);
            },
            stopVoice(id) {
                const voice = voices.get(id);
                voice.playing = false;
                voice.paused = undefined;
                stopNode(voice);
            },
            voicePlaying: id => voices.get(id)?.playing ?? false,
            deleteVoice(id) {
                const voice = voices.get(id);
                if (!voice) return;
                stopNode(voice);
                voice.gainNode?.disconnect();
                voice.panner?.disconnect();
                voices.delete(id);
            },
            masterGain(gain) {
                masterVolume = gain;
                if (master) master.gain.value = gain;
            },
            setListener(...values) {
                listener = values;
                applyListener();
            },
            addVideo(id, file, bytes) {
                removeVideo(id);
                const video = document.createElement("video");
                video.playsInline = true;
                video.preload = "auto";
                video.muted = !enabled;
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
            for (const voice of voices.values()) stopNode(voice);
            voices.clear();
            context?.close();
        },
    };
}

function setPosition(target, x, y, z) {
    target.positionX.value = x;
    target.positionY.value = y;
    target.positionZ.value = z;
}
