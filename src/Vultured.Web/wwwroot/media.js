export function createMedia(button, canvas, removeVideoTexture) {
    const clips = new Map();
    const effects = new Map();
    const sources = new Map();
    const videos = new Map();
    let context;
    let pending;
    let enabled = false;

    function audioBuffer(key) {
        const clip = clips.get(key);
        if (!clip.buffer) {
            const frames = clip.samples.length / clip.channels;
            clip.buffer = context.createBuffer(clip.channels, frames, clip.sampleRate);
            for (let channel = 0; channel < clip.channels; channel++) {
                const output = clip.buffer.getChannelData(channel);
                for (let i = 0; i < frames; i++) output[i] = clip.samples[i * clip.channels + channel] / 32768;
            }
            clip.samples = undefined;
        }
        return clip.buffer;
    }

    function playSound(key, volume) {
        if (context?.state !== "running") {
            pending = { key, volume };
            return;
        }
        effects.get(key)?.stop();
        const voice = context.createBufferSource();
        const gain = context.createGain();
        voice.buffer = audioBuffer(key);
        gain.gain.value = Math.max(0, volume);
        voice.connect(gain).connect(context.destination);
        voice.onended = () => {
            if (effects.get(key) === voice) effects.delete(key);
            gain.disconnect();
        };
        effects.set(key, voice);
        voice.start();
    }

    function startSource(source) {
        if (source.voice || context?.state !== "running") return;
        const voice = context.createBufferSource();
        const gain = context.createGain();
        voice.buffer = audioBuffer(source.key);
        voice.loop = source.loop;
        voice.playbackRate.value = Math.max(0.01, source.pitch);
        gain.gain.value = Math.max(0, source.gain);
        voice.connect(gain);
        if (source.spatial) {
            const panner = context.createPanner();
            panner.distanceModel = "inverse";
            panner.refDistance = Math.max(0.01, source.referenceDistance);
            panner.maxDistance = Math.max(panner.refDistance, source.maxDistance);
            panner.rolloffFactor = Math.max(0, source.rolloff);
            setPosition(panner, ...source.position);
            gain.connect(panner).connect(context.destination);
            source.panner = panner;
        } else gain.connect(context.destination);
        source.voice = voice;
        voice.onended = () => {
            gain.disconnect();
            source.panner?.disconnect();
            source.ended = true;
        };
        voice.start();
    }

    function removeAudioSource(id) {
        const source = sources.get(id);
        if (source?.voice && !source.ended) source.voice.stop();
        sources.delete(id);
    }

    function removeVideo(id) {
        const video = videos.get(id);
        if (!video) return;
        const url = video.src;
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

    button.addEventListener("click", async () => {
        try {
            context ??= new AudioContext();
            await context.resume();
            enabled = true;
            if (pending) {
                playSound(pending.key, pending.volume);
                pending = undefined;
            }
            for (const source of sources.values()) startSource(source);
            for (const video of videos.values()) updateVideo(video);
            button.textContent = "Audio enabled";
            button.disabled = true;
            canvas.focus();
        } catch (error) {
            button.textContent = "Retry audio";
            console.error(error);
        }
    });

    return {
        videos,
        imports: {
            addSound(key, channels, sampleRate, bytes) {
                clips.set(key, { channels, sampleRate, samples: new Int16Array(bytes.slice().buffer) });
            },
            playSound,
            addAudioSource(id, key, spatial, loop, gain, pitch, referenceDistance, maxDistance, rolloff) {
                removeAudioSource(id);
                const source = { key, spatial, loop, gain, pitch, referenceDistance, maxDistance, rolloff, position: [0, 0, 0] };
                sources.set(id, source);
                startSource(source);
            },
            moveAudioSource(id, x, y, z) {
                const source = sources.get(id);
                source.position = [x, y, z];
                if (source.panner) setPosition(source.panner, x, y, z);
            },
            removeAudioSource,
            setListener(x, y, z, fx, fy, fz, ux, uy, uz) {
                if (!context) return;
                const listener = context.listener;
                setPosition(listener, x, y, z);
                listener.forwardX.value = fx;
                listener.forwardY.value = fy;
                listener.forwardZ.value = fz;
                listener.upX.value = ux;
                listener.upY.value = uy;
                listener.upZ.value = uz;
            },
            addVideo(id, file, bytes) {
                removeVideo(id);
                const video = document.createElement("video");
                video.playsInline = true;
                video.preload = "auto";
                const extension = file.split(".").pop().toLowerCase();
                const type = { webm: "video/webm", mp4: "video/mp4", ogv: "video/ogg" }[extension] ?? "";
                video.src = URL.createObjectURL(new Blob([bytes], { type }));
                videos.set(id, video);
            },
            setVideo(id, playing, loop, volume) {
                const video = videos.get(id);
                video.wantsPlayback = playing;
                video.loop = loop;
                video.volume = Math.min(1, Math.max(0, volume));
                updateVideo(video);
            },
            removeVideo,
        },
        dispose() {
            for (const id of videos.keys()) removeVideo(id);
            for (const id of sources.keys()) removeAudioSource(id);
            context?.close();
        },
    };
}

function setPosition(target, x, y, z) {
    target.positionX.value = x;
    target.positionY.value = y;
    target.positionZ.value = z;
}
