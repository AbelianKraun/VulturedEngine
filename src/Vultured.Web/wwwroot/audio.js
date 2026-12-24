// The mixer's Web Audio graph. Each bus: input > high-pass > low-pass > compressor > volume > its parent, with the
// reverberation of what leaves the compressor added before the volume and two analysers after it. Each voice: source >
// low-pass > gain > panner > its bus, and a share before the panner to the reverberation of the acoustic zones.
const NEUTRAL_LOW_PASS = 22000, NEUTRAL_HIGH_PASS = 10;
// Web Audio's Q is in dB: a flat passband.
const BUTTERWORTH = -3.0103;
const SMOOTH = 0.01;
// Seconds in which a stream passes from one element to the other at its loop point.
const HANDOVER = 0.02;

export function createAudio(onEnabled) {
    const sounds = new Map();
    const voices = new Map();
    const buses = new Map();
    // The video elements that play on a bus.
    const routed = new Set();
    let context;
    let output;
    // After the output: what the player hears, which a mute silences while a clip still records the sound.
    let speakers;
    let surroundings;
    let room = { mix: 0, decay: 1, damping: 0 };
    let muted = false;
    let listener = [0, 0, 0, 0, 0, -1, 0, 1, 0];
    let enabled = false;

    const slide = (param, value) => param.setTargetAtTime(value, context.currentTime, SMOOTH);

    // ---- Buses

    function filter(type) {
        const node = context.createBiquadFilter();
        node.type = type;
        node.Q.value = BUTTERWORTH;
        node.frequency.value = type === "lowpass" ? NEUTRAL_LOW_PASS : NEUTRAL_HIGH_PASS;
        return node;
    }

    const cutoff = value => Math.min(value > 0 ? value : NEUTRAL_LOW_PASS, context.sampleRate / 2);

    /** A mono input into a stereo room; its level is that of the desktop's reverberation, whose echoes sum to the input's energy. */
    function createReverb() {
        const input = context.createGain();
        input.channelCount = 1;
        input.channelCountMode = "explicit";
        const convolver = context.createConvolver();
        convolver.normalize = false;
        const mix = context.createGain();
        mix.gain.value = 0;
        input.connect(convolver).connect(mix);
        return { input, convolver, mix, decay: 0, damping: 0 };
    }

    function tuneReverb(reverb, mix, decay, damping) {
        slide(reverb.mix.gain, mix);
        // A new room interrupts the old one's tail, so one that hardly differs keeps it.
        const same = (value, other, near) => Math.abs(value - other) <= near;
        if (mix <= 0 || same(decay, reverb.decay, reverb.decay * 0.1) && same(damping, reverb.damping, 0.08)) return;
        [reverb.decay, reverb.damping] = [decay, damping];
        reverb.convolver.buffer = impulse(decay, damping);
    }

    function impulse(decay, damping) {
        const rate = context.sampleRate;
        const frames = Math.max(1, Math.ceil(rate * Math.min(decay, 12)));
        const buffer = context.createBuffer(2, frames, rate);
        // Each echo between the walls loses high notes once more.
        const perPass = (1 - damping * 0.9) / (1 + damping * 0.9);
        const start = Math.floor(rate * 0.02);
        for (let channel = 0; channel < 2; channel++) {
            const data = buffer.getChannelData(channel);
            let energy = 0;
            for (let i = start; i < frames; i++) {
                data[i] = (Math.random() * 2 - 1) * Math.pow(10, -3 * (i - start) / (rate * decay));
                energy += data[i] * data[i];
            }
            const scale = energy > 0 ? 1 / Math.sqrt(energy) : 0;
            let held = 0, pole = 0;
            for (let i = start; i < frames; i++) {
                if ((i - start) % 256 === 0) {
                    const high = Math.max(1e-3, Math.pow(perPass, (i - start) / rate / 0.033));
                    pole = (1 - high) / (1 + high);
                }
                held = data[i] * scale * (1 - pole) + held * pole;
                data[i] = held;
            }
        }
        return buffer;
    }

    function createBus(name) {
        const bus = { name, input: context.createGain(), highPass: filter("highpass"), lowPass: filter("lowpass"), volume: context.createGain(), meters: [], samples: new Float32Array(2048) };
        bus.volume.channelCount = 2;
        bus.volume.channelCountMode = "explicit";
        const split = context.createChannelSplitter(2);
        bus.volume.connect(split);
        for (let channel = 0; channel < 2; channel++) {
            const meter = context.createAnalyser();
            meter.fftSize = bus.samples.length;
            split.connect(meter, channel);
            bus.meters.push(meter);
        }
        bus.input.connect(bus.highPass).connect(bus.lowPass);
        return bus;
    }

    const settings = new Map();

    function applyBus(name) {
        const state = settings.get(name);
        // A bus that a script moved under a newer one comes first in the settings.
        if (state.parent && !buses.has(state.parent)) applyBus(state.parent);
        let bus = buses.get(name);
        const created = !bus;
        if (created) buses.set(name, bus = createBus(name));
        if (created) bus.volume.gain.value = state.volume;
        else slide(bus.volume.gain, state.volume);
        slide(bus.lowPass.frequency, cutoff(state.lowPass));
        slide(bus.highPass.frequency, state.highPass > 0 ? state.highPass : NEUTRAL_HIGH_PASS);

        const reverbs = state.reverbMix > 0, compresses = state.ratio > 0;
        if (reverbs !== !!bus.reverb || compresses !== !!bus.compressor || created) {
            bus.lowPass.disconnect();
            bus.compressor?.disconnect();
            bus.makeup?.disconnect();
            bus.reverb?.mix.disconnect();
            bus.compressor = compresses ? context.createDynamicsCompressor() : undefined;
            bus.makeup = compresses ? context.createGain() : undefined;
            if (bus.compressor) bus.compressor.knee.value = 0;
            bus.reverb = reverbs ? bus.reverb ?? createReverb() : undefined;
            const last = compresses ? bus.lowPass.connect(bus.compressor).connect(bus.makeup) : bus.lowPass;
            last.connect(bus.volume);
            if (reverbs) {
                last.connect(bus.reverb.input);
                bus.reverb.mix.connect(bus.volume);
            }
        }
        if (reverbs) tuneReverb(bus.reverb, state.reverbMix, state.reverbDecay, state.reverbDamping);
        if (compresses) {
            const ratio = Math.min(20, Math.max(1, state.ratio));
            bus.compressor.threshold.value = state.threshold;
            bus.compressor.ratio.value = ratio;
            bus.compressor.attack.value = state.attack;
            bus.compressor.release.value = state.release;
            // The node turns itself up by 0.6 of what full scale loses; that is taken back.
            const own = -0.6 * state.threshold * (1 - 1 / ratio);
            slide(bus.makeup.gain, Math.pow(10, (state.makeup - own) / 20));
        }

        if (bus.parent !== state.parent) {
            bus.parent = state.parent;
            if (bus.out) bus.volume.disconnect(bus.out);
            bus.out = state.parent ? buses.get(state.parent).input : output;
            bus.volume.connect(bus.out);
        }
        if (!state.parent) {
            surroundings.mix.disconnect();
            surroundings.mix.connect(bus.input);
        }
    }

    const busInput = name => (buses.get(name) ?? buses.get("Master")).input;

    // ---- Voices. One keeps its settings while silent; its chain exists only once it has played.

    const isFile = voice => !!sounds.get(voice.sound)?.url;

    function chain(voice) {
        if (!voice.input) {
            voice.input = filter("lowpass");
            voice.gainNode = context.createGain();
            voice.input.connect(voice.gainNode);
            voice.gainNode.gain.value = voice.gain;
            voice.input.frequency.value = cutoff(voice.lowPass);
        }
        if (voice.routed === `${voice.bus}|${voice.spatial}`) return;
        voice.routed = `${voice.bus}|${voice.spatial}`;
        voice.gainNode.disconnect();
        voice.panner?.disconnect();
        if (voice.spatial) {
            voice.panner ??= Object.assign(context.createPanner(), { panningModel: "HRTF", rolloffFactor: 0 });
            setPosition(voice.panner, ...voice.position);
            voice.gainNode.connect(voice.panner).connect(busInput(voice.bus));
            voice.sendNode ??= context.createGain();
            voice.sendNode.gain.value = voice.send;
            voice.gainNode.connect(voice.sendNode).connect(surroundings.input);
        } else voice.gainNode.connect(busInput(voice.bus));
    }

    function applyVoice(voice) {
        if (!voice.gainNode) return;
        slide(voice.gainNode.gain, voice.gain);
        slide(voice.input.frequency, cutoff(voice.lowPass));
        chain(voice);
        if (!voice.spatial) return;
        setPosition(voice.panner, ...voice.position);
        slide(voice.sendNode.gain, voice.send);
    }

    function loopRange(voice, duration) {
        const end = voice.loopEnd > 0 ? Math.min(voice.loopEnd, duration) : duration;
        return [Math.min(voice.loopStart, end), end];
    }

    function startVoice(voice) {
        if (!enabled || !sounds.has(voice.sound)) return;
        chain(voice);
        if (isFile(voice)) startFile(voice);
        else startBuffer(voice);
    }

    function haltVoice(voice) {
        for (const deck of voice.decks ?? []) deck.element.pause();
        const node = voice.node;
        voice.node = undefined;
        if (node) try { node.stop(); } catch { }
    }

    function audioBuffer(sound) {
        if (!sound.buffer) {
            const frames = sound.samples.length / sound.channels;
            sound.buffer = context.createBuffer(sound.channels, frames, sound.sampleRate);
            for (let channel = 0; channel < sound.channels; channel++) {
                const data = sound.buffer.getChannelData(channel);
                for (let i = 0; i < frames; i++) data[i] = sound.samples[i * sound.channels + channel] / 32768;
            }
            sound.samples = undefined;
        }
        return sound.buffer;
    }

    function startBuffer(voice) {
        haltVoice(voice);
        const node = context.createBufferSource();
        node.buffer = audioBuffer(sounds.get(voice.sound));
        node.playbackRate.value = voice.pitch;
        [node.loopStart, node.loopEnd] = loopRange(voice, node.buffer.duration);
        node.loop = voice.loop;
        node.connect(voice.input);
        node.onended = () => {
            if (voice.node !== node) return;
            voice.node = undefined;
            voice.playing = false;
            voice.at = 0;
        };
        voice.node = node;
        voice.startedAt = context.currentTime;
        node.start(0, Math.min(voice.at, node.buffer.duration));
    }

    /** Seconds into the sound; also makes it the place a voice goes on from. */
    function place(voice) {
        if (voice.sought) return voice.at;
        if (voice.decks) return voice.at = voice.decks[voice.deck].element.currentTime;
        if (!voice.node) return voice.at;
        voice.at += (context.currentTime - voice.startedAt) * voice.node.playbackRate.value;
        voice.startedAt = context.currentTime;
        const [start, end] = loopRange(voice, voice.node.buffer.duration);
        if (voice.loop && end > start && voice.at > end) voice.at = start + (voice.at - start) % (end - start);
        return voice.at;
    }

    // Two elements for each file, so that the loop's first note is ready when its last one ends.
    function startFile(voice) {
        voice.decks ??= [0, 1].map(() => {
            const element = new Audio();
            element.preload = "auto";
            element.preservesPitch = false;
            element.src = sounds.get(voice.sound).url;
            const gain = context.createGain();
            context.createMediaElementSource(element).connect(gain).connect(voice.input);
            element.addEventListener("ended", () => {
                if (voice.decks?.[voice.deck].element !== element || !voice.playing) return;
                if (voice.loop) turn(voice);
                else {
                    voice.playing = false;
                    voice.at = 0;
                }
            });
            element.addEventListener("error", () => voice.error ||= element.error?.message || "the browser cannot play this file");
            return { element, gain };
        });
        voice.deck ??= 0;
        voice.decks.forEach((deck, index) => {
            deck.element.playbackRate = Math.min(16, Math.max(0.0625, voice.pitch));
            deck.gain.gain.cancelScheduledValues(0);
            deck.gain.gain.value = index === voice.deck ? 1 : 0;
        });
        const { element } = voice.decks[voice.deck];
        if (Math.abs(element.currentTime - voice.at) > 1e-3) element.currentTime = voice.at;
        voice.decks[1 - voice.deck].element.currentTime = voice.loopStart;
        playElement(voice, element);
    }

    function playElement(voice, element) {
        element.play().catch(error => {
            if (error.name === "AbortError") return;
            voice.error ||= error.message;
            if (error.name !== "NotAllowedError") voice.playing = false;
        });
    }

    function turn(voice) {
        const [from, to] = [voice.decks[voice.deck], voice.decks[1 - voice.deck]];
        voice.deck = 1 - voice.deck;
        const now = context.currentTime;
        from.gain.gain.setValueAtTime(1, now);
        from.gain.gain.linearRampToValueAtTime(0, now + HANDOVER);
        to.gain.gain.setValueAtTime(0, now);
        to.gain.gain.linearRampToValueAtTime(1, now + HANDOVER);
        playElement(voice, to.element);
        setTimeout(() => {
            if (voice.decks?.[voice.deck] !== to) return;
            from.element.pause();
            from.element.currentTime = voice.loopStart;
        }, HANDOVER * 2000);
    }

    // Once a frame: a media element has no loop points of its own.
    function turnFiles() {
        for (const voice of voices.values()) {
            if (!voice.decks || !voice.playing || !voice.loop) continue;
            const { element } = voice.decks[voice.deck];
            if (!Number.isFinite(element.duration)) continue;
            const [start, end] = loopRange(voice, element.duration);
            if (end > start && element.currentTime >= end - HANDOVER * voice.pitch) turn(voice);
        }
    }

    function enable() {
        // A phone call or another app can stop the sound for good; the next touch brings it back.
        if (enabled) return context.state === "running" ? Promise.resolve() : context.resume();
        if (!context) {
            context = new AudioContext();
            output = context.createGain();
            speakers = context.createGain();
            speakers.gain.value = muted ? 0 : 1;
            output.connect(speakers).connect(context.destination);
            surroundings = createReverb();
            for (const name of settings.keys()) applyBus(name);
            tuneReverb(surroundings, room.mix, room.decay, room.damping);
        }
        return context.resume().then(() => {
            if (enabled) return;
            enabled = true;
            applyListener();
            for (const voice of voices.values()) if (voice.playing) startVoice(voice);
            onEnabled();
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

    function deleteVoice(id) {
        const voice = voices.get(id);
        if (!voice) return;
        voices.delete(id);
        haltVoice(voice);
        const { decks } = voice;
        voice.decks = undefined;
        for (const { element, gain } of decks ?? []) {
            element.removeAttribute("src");
            element.load();
            gain.disconnect();
        }
        for (const node of [voice.input, voice.gainNode, voice.panner, voice.sendNode]) node?.disconnect();
    }

    function releaseSound(id) {
        const url = sounds.get(id)?.url;
        if (url) URL.revokeObjectURL(url);
        sounds.delete(id);
    }

    const api = {
        enable,
        get enabled() { return enabled; },
        suspend() { if (enabled) context.suspend(); },
        /** Goes on after `suspend`. A browser that wants a gesture first gets it with the next touch, through `enable`. */
        resume() { if (enabled) context.resume().catch(() => { }); },
        /** Sends the sound of a video element through a bus. Only once the page may play sound: a silent graph would hold the video. */
        routeVideo(video) {
            video.audioNode ??= context.createMediaElementSource(video);
            routed.add(video);
            const input = busInput(video.bus);
            if (video.audioInput === input) return;
            video.audioInput = input;
            video.audioNode.disconnect();
            video.audioNode.connect(input);
        },
        forgetVideo(video) {
            routed.delete(video);
            video.audioNode?.disconnect();
        },
        imports: {
            addSound(id, channels, sampleRate, bytes) {
                sounds.set(id, { channels, sampleRate, samples: new Int16Array(bytes.slice().buffer) });
            },
            addFile(id, file, bytes) {
                const extension = file.split(".").pop().toLowerCase();
                const type = { ogg: "audio/ogg", opus: "audio/ogg", mp3: "audio/mpeg", flac: "audio/flac", m4a: "audio/mp4", aac: "audio/aac" }[extension] ?? "";
                sounds.set(id, { url: URL.createObjectURL(new Blob([bytes], { type })) });
            },
            releaseSound,
            createVoice(id, sound, streamed) {
                voices.set(id, {
                    sound, streamed, bus: "Master", gain: 1, pitch: 1, loop: false, lowPass: 0, send: 0, spatial: false, position: [0, 0, 0],
                    playing: false, at: 0, loopStart: 0, loopEnd: 0, error: "",
                });
            },
            updateVoice(id, bus, gain, pitch, loop, lowPass, send, spatial, x, y, z) {
                const voice = voices.get(id);
                pitch = Math.max(0.01, pitch);
                if (voice.node && voice.pitch !== pitch) {
                    place(voice);
                    voice.node.playbackRate.value = pitch;
                }
                if (voice.node && voice.loop !== loop) {
                    place(voice);
                    voice.node.loop = loop;
                }
                for (const deck of voice.decks ?? []) deck.element.playbackRate = Math.min(16, Math.max(0.0625, pitch));
                Object.assign(voice, { bus, gain, pitch, loop, lowPass, send, spatial, position: [x, y, z] });
                applyVoice(voice);
            },
            loopVoice(id, start, end) {
                const voice = voices.get(id);
                place(voice);
                [voice.loopStart, voice.loopEnd] = [start, end];
                if (voice.node) [voice.node.loopStart, voice.node.loopEnd] = loopRange(voice, voice.node.buffer.duration);
                if (voice.decks) voice.decks[1 - voice.deck].element.currentTime = start;
            },
            playVoice(id) {
                const voice = voices.get(id);
                if (!voice.paused && !voice.sought) voice.at = 0;
                voice.paused = voice.sought = false;
                // A one-shot asked for while the page is silent is gone; loops and streams start with the sound.
                voice.playing = enabled || voice.loop || voice.streamed;
                startVoice(voice);
            },
            pauseVoice(id) {
                const voice = voices.get(id);
                if (!voice.playing) return;
                place(voice);
                voice.paused = true;
                voice.playing = false;
                haltVoice(voice);
            },
            stopVoice(id) {
                const voice = voices.get(id);
                if (!voice) return;
                voice.playing = voice.paused = voice.sought = false;
                voice.at = 0;
                haltVoice(voice);
            },
            seekVoice(id, seconds) {
                const voice = voices.get(id);
                voice.at = seconds;
                // Where a voice that does not play yet will start.
                if (!voice.playing) voice.sought = true;
                else startVoice(voice);
            },
            voicePlaying: id => voices.get(id)?.playing ?? false,
            voicePosition: id => place(voices.get(id)),
            voiceDuration(id) {
                const voice = voices.get(id);
                const sound = sounds.get(voice.sound);
                if (sound.url) return Number.isFinite(voice.decks?.[0].element.duration) ? voice.decks[0].element.duration : 0;
                return sound.buffer?.duration ?? sound.samples.length / sound.channels / sound.sampleRate;
            },
            voiceError: id => voices.get(id)?.error ?? "",
            deleteVoice,
            updateBus(name, parent, volume, lowPass, highPass, reverbMix, reverbDecay, reverbDamping, ratio, threshold, attack, release, makeup) {
                settings.set(name, { parent, volume, lowPass, highPass, reverbMix, reverbDecay, reverbDamping, ratio, threshold, attack, release, makeup });
                const added = !buses.has(name);
                if (context) applyBus(name);
                if (added) for (const video of routed) api.routeVideo(video);
            },
            deleteBus(name) {
                settings.delete(name);
                const bus = buses.get(name);
                if (!bus) return;
                buses.delete(name);
                bus.volume.disconnect();
                for (const voice of voices.values()) if (voice.bus === name && voice.gainNode) {
                    voice.routed = undefined;
                    chain(voice);
                }
                for (const video of routed) api.routeVideo(video);
            },
            readBuses(names) {
                turnFiles();
                return names.split("\n").flatMap(name => {
                    const bus = buses.get(name);
                    let peak = 0, square = 0;
                    if (bus && enabled) for (const meter of bus.meters) {
                        meter.getFloatTimeDomainData(bus.samples);
                        let sum = 0;
                        for (const sample of bus.samples) {
                            peak = Math.max(peak, Math.abs(sample));
                            sum += sample * sample;
                        }
                        square = Math.max(square, sum / bus.samples.length);
                    }
                    return [peak, square];
                });
            },
            setSurroundings(mix, decay, damping) {
                room = { mix, decay, damping };
                if (context) tuneReverb(surroundings, mix, decay, damping);
            },
            muteAudio(value) {
                muted = value;
                if (speakers) speakers.gain.value = value ? 0 : 1;
            },
            setListener(...values) {
                listener = values;
                applyListener();
            },
        },
        /** A track of everything the game plays, or nothing before the first gesture has turned the sound on. */
        listen() {
            if (!context) return undefined;
            const destination = context.createMediaStreamDestination();
            output.connect(destination);
            const [track] = destination.stream.getAudioTracks();
            return {
                track,
                stop() {
                    output.disconnect(destination);
                    track.stop();
                },
            };
        },
        dispose() {
            for (const id of [...voices.keys()]) deleteVoice(id);
            for (const id of [...sounds.keys()]) releaseSound(id);
            context?.close();
        },
    };
    return api;
}

function setPosition(target, x, y, z) {
    target.positionX.value = x;
    target.positionY.value = y;
    target.positionZ.value = z;
}
