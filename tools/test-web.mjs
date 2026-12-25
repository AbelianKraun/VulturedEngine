import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { resolve } from "node:path";
import { pathToFileURL } from "node:url";
import { checkPhonePage } from "./web-phone-checks.mjs";

const [directory, url = "http://localhost:8080/", compression] = process.argv.slice(2);
// What the player logs. The runtime keeps the function it finds at startup.
const said = [], log = console.log;
console.log = (...text) => { said.push(text.join(" ")); log(...text); };
if (!directory) throw new Error("Usage: node tools/test-web.mjs <published Web example directory> [server URL] [--precompressed]");
const site = pathToFileURL(resolve(directory) + "/");
const base = new URL(url.endsWith("/") ? url : url + "/");
for (const [file, type] of [
    ["index.html", "text/html"], ["vultured.js", "text/javascript"],
    ["_framework/vultured.wasm", "application/wasm"], ["game.pack.json", "application/json"],
    ["game.pack.000", "application/octet-stream"],
]) {
    const response = await fetch(new URL(file, base), { method: "HEAD" });
    assert.equal(response.status, 200, file);
    assert.equal(response.headers.get("content-type").split(";")[0], type, file);
}

if (compression === "--precompressed") {
    const wasm = "_framework/vultured.wasm";
    const original = await readFile(new URL(wasm, site));
    for (const [encoding, suffix] of [["br", ".br"], ["gzip", ".gz"], ["identity", ""]]) {
        const headers = { "Accept-Encoding": encoding };
        const target = new URL(wasm, base);
        const head = await fetch(target, { method: "HEAD", headers });
        const sidecar = await readFile(new URL(wasm + suffix, site));
        assert.equal(head.status, 200);
        assert.equal(head.headers.get("content-encoding"), encoding === "identity" ? null : encoding);
        assert.equal(Number(head.headers.get("content-length")), sidecar.length);
        assert.ok(head.headers.get("vary").toLowerCase().split(/,\s*/).includes("accept-encoding"));
        const response = await fetch(target, { headers });
        assert.equal(response.status, 200);
        assert.deepEqual(Buffer.from(await response.arrayBuffer()), original);
    }
}

// Node loads the published ES modules from disk. Route their fetch requests through the local HTTP server.
const nativeFetch = globalThis.fetch;
globalThis.fetch = (input, init) => {
    const path = String(input);
    return nativeFetch(path.startsWith(site.href) ? new URL(path.slice(site.href.length), base) : input, init);
};
const { createRuntime, fetchFile, fetchPack, startPlayer } = await import(new URL("vultured-runtime.js", site));

const { nextMip } = await import(new URL("webgpu.js", site));
await checkAudioGraph();
await checkCaptures();
await checkFrames();
await checkPhonePage(site);
const texels = new Uint8Array([0, 0, 0, 10, 255, 255, 255, 210, 0, 0, 0, 80]);
assert.deepEqual([...nextMip(texels, 3, 1, false).rgba], [85, 85, 85, 100]);
assert.deepEqual([...nextMip(texels, 3, 1, true).rgba], [156, 156, 156, 100]);

let frames = 0;
let submissions;
let lightCount;
let profileUploads = 0;
let activeShadow;
let fogUniforms;
let postUniforms;
let frameValues;
let precipitationCounts;
let cloudConstants;
let cloudSlot;
let sunScreen;
let environmentBakes = 0;
let screenConstants;
let waterDraws = [];
// The visible decals the last decals() call sent (DecalBatcher.GpuDecal, 36 floats each) and the decal image layers filled.
let decalList = [];
// The surface graphs' node table the last surfaceGraphs() call sent (SurfaceGraph.Pack, rows of two vec4s).
let graphRows;
let graphUploads = 0;
const decalImageLayers = [];
let rainDrops = 0;
const waters = new Set();
let ltcTexels = 0;
let lightValues;
const lightImageLayers = [];
let nextId = 1;
const meshes = new Map();
// Uploads of edited script meshes, by mesh.
const meshUpdates = new Map();
const textures = new Map();
const textureSizes = new Map();
const textureSamplers = new Map();
const textureMips = new Map();
const layerSurfaces = new Map();
const checkRects = (rects, rgba) => {
    let bytes = 0;
    for (let i = 0; i < rects.length; i += 5) bytes += rects[i + 3] * rects[i + 4] * 4;
    assert.equal(bytes, rgba.byteLength);
};
// Each video element: its time, ends reached and the playback the player asked for. The clip lasts clipSeconds.
const videos = new Map();
// The VideoTextures the player created, by texture.
const videoTextures = new Set();
// The files the game gave the player to keep, by name.
const downloads = new Map();
const clipSeconds = 3;
const sounds = new Map();
const voices = new Map();
let canvasVertices = 0;
let viewDraws = [];
const viewTextures = new Map();
let canvasImages = [];
let canvasBackdrop;
let canvasAtlas;
const dynamicWrites = new Map();
let worldText;
let particles;
let particleCalls = 0;
let trails;
let spriteDraws;
let picture;
let detail;
// Whether the main view averages its transparent layers.
let weighted;
const spriteChunks = new Map();
let nextSpriteChunk = 1;
let trailCalls = 0;
const statuses = [];
// What App.Window asked the page for.
const windowRequests = [];
// The mixer's buses, by name with their volume.
const buses = new Map();
let uploadedAudio = 0;
let playedAudio = 0;
function floats(bytes) {
    return new Float32Array(bytes.buffer, bytes.byteOffset, bytes.byteLength / 4);
}

const { createStorage } = await import(new URL("storage.js", site));
const start = performance.now();
const player = await startPlayer(await createRuntime(), {
    // Node has no localStorage, so this is the page's fallback for a browser that blocks it.
    ...createStorage(),
    beginFrame(view, lights, shadow, fog, post, precipitation, clouds, write, sun, environment, screenSpace, lut) {
        assert.equal(view.byteLength, 1376);
        // ScreenSpaceHistory.Uniforms while the scene asks for screen-space AO or reflections.
        assert.ok(screenSpace.byteLength === 0 || screenSpace.byteLength === 240);
        screenConstants = screenSpace.byteLength ? [...floats(screenSpace)] : undefined;
        assert.equal(typeof environment, "boolean");
        if (environment) environmentBakes++;
        precipitationCounts = [...precipitation];
        // CloudConstants while the scene has a cloud layer, and the SunScreen of the god rays and lens flare.
        assert.ok(clouds.byteLength === 0 || clouds.byteLength === 96);
        cloudConstants = clouds.byteLength ? [...floats(clouds)] : undefined;
        cloudSlot = write;
        assert.equal(sun.byteLength, 20);
        sunScreen = [...floats(sun)];
        assert.equal(post.byteLength, 128);
        assert.equal(lut, 0, "The example has no colour table.");
        postUniforms = [...floats(post)];
        frameValues = [...floats(view)];
        // The lights, then the waters that throw light patterns (UnderwaterView).
        assert.equal(lights.byteLength, 16 * 128 + 784);
        assert.ok(fog.byteLength === 0 || fog.byteLength === 1168);
        lightCount = floats(view)[51];
        lightValues = [...floats(lights)];
        // The fog grid (slices, log depth range) is zero exactly when no fog uniforms are sent.
        assert.equal(floats(view)[76] === 0, fog.byteLength === 0);
        fogUniforms = fog.byteLength ? [...floats(fog)] : undefined;
        activeShadow = shadow;
        submissions = [];
        viewDraws = [];
        waterDraws = [];
        particles = undefined;
        trails = undefined;
        spriteDraws = undefined;
    },
    // Nothing is drawn, so there is no picture for automatic exposure to measure.
    meteredPicture: () => new Uint8Array(),
    pixelPicture(...values) {
        picture = values;
    },
    weightedTransparency(on) {
        weighted = on;
    },
    pictureDetail(...values) {
        detail = values;
    },
    surfaceGraphs(rows) {
        assert.ok(rows.byteLength >= 32 && rows.byteLength % 32 === 0);
        graphRows = [...floats(rows)];
        assert.deepEqual(graphRows.slice(0, 8), [0, 0, 0, 0, 0, 0, 0, 0], "Row 0 is the empty header of draws without a graph.");
        graphUploads++;
    },
    // The scene has no baked reflection probe: a one-pixel array stands in, and the shader reads a count of zero.
    reflectionPictures(...size) {
        assert.deepEqual(size, [1, 1]);
    },
    reflectionPicture: () => assert.fail("No scene of this package has a reflection bake."),
    reflectionProbes(probes) {
        assert.deepEqual([...new Uint32Array(probes.slice().buffer)], [0, 0, 0, 0]);
    },
    // Sixteen tables of 181 x 144 16-bit values, sent when a light shows a profile for the first time.
    lightProfiles(tables) {
        assert.equal(tables.byteLength, 16 * 181 * 144 * 2);
        profileUploads++;
    },
    ltcTable(texels) {
        assert.equal(texels.byteLength, 64 * 64 * 8 * 2);
        ltcTexels++;
    },
    lightImage(layer, rgba) {
        // Eight layers for spot cookies and area-light images, then four point cookie cubes of six layers.
        assert.ok(layer >= 0 && layer < 8 + 4 * 6);
        assert.equal(rgba.byteLength, 256 * 256 * 4);
        lightImageLayers.push(layer);
    },
    addMesh(vertices, indices) {
        assert.equal(vertices.byteLength % 76, 0);
        assert.equal(indices.byteLength % 12, 0);
        meshes.set(nextId, vertices.byteLength);
        return nextId++;
    },
    releaseMesh(id) { assert.ok(meshes.delete(id)); },
    updateMesh(id, vertices, indices) {
        assert.ok(meshes.has(id));
        assert.equal(vertices.byteLength % 76, 0);
        assert.equal(indices.byteLength % 12, 0);
        meshes.set(id, vertices.byteLength);
        meshUpdates.set(id, (meshUpdates.get(id) ?? 0) + 1);
    },
    updateMeshVertices(id, vertices) {
        assert.equal(vertices.byteLength, meshes.get(id));
        meshUpdates.set(id, (meshUpdates.get(id) ?? 0) + 1);
    },
    addTexture(width, height, srgb, rgba, mipmaps) {
        assert.equal(width * height * 4, rgba.byteLength);
        textureMips.set(nextId, mipmaps);
        textures.set(nextId, srgb);
        textureSizes.set(nextId, `${width}x${height}`);
        return nextId++;
    },
    addTextureLevels(format, width, height, bytes, lengths) {
        assert.ok(["rgba8unorm", "rgba8unorm-srgb"].includes(format), "Without BC support the player decodes blocks.");
        assert.equal(lengths[0], width * height * 4);
        assert.equal(lengths.reduce((sum, length) => sum + length, 0), bytes.byteLength);
        textures.set(nextId, format.endsWith("-srgb"));
        textureMips.set(nextId, lengths.length > 1);
        textureSizes.set(nextId, `${width}x${height}`);
        return nextId++;
    },
    textureSampler(id, point, wrap) {
        assert.ok(textures.has(id));
        textureSamplers.set(id, `${point ? "point" : "linear"} ${wrap}`);
    },
    releaseTexture(id) { assert.ok(textures.delete(id)); viewTextures.delete(id); },
    addDynamicTexture(width, height, srgb) {
        textures.set(nextId, srgb);
        return nextId++;
    },
    writeDynamicTexture(id, rects, rgba) {
        checkRects(rects, rgba);
        assert.ok(textures.has(id));
        dynamicWrites.set(id, (dynamicWrites.get(id) ?? 0) + 1);
    },
    addLayerSurface(size, layers, patternSize, data) {
        assert.ok(layers >= 1 && layers <= 5 && data.byteLength >= 176);
        layerSurfaces.set(nextId, layers);
        return nextId++;
    },
    layerPattern(id, layer, rgba) { assert.ok(layer < layerSurfaces.get(id)); assert.equal(rgba.byteLength, 256 * 256 * 4); },
    writeLayers(id, rects, rgba) { checkRects(rects, rgba); assert.ok(layerSurfaces.has(id)); },
    releaseLayerSurface(id) { assert.ok(layerSurfaces.delete(id)); },
    // Shader assets: each kind of surface has pipelines of its own, ready at once here.
    addShader(name, source, marker, blended, mirrored, outlined) {
        assert.ok(source.includes(marker) && [blended, mirrored, outlined].every(flag => typeof flag === "boolean"), name);
        return nextId++;
    },
    shaderState() { return ""; },
    useShader(id, parameters, images) { assert.ok(id > 0 && parameters.byteLength >= 16 && images.length === 4); },
    drawMesh(mesh, albedo, normal, mr, ao, emission, height, ramp, uniforms, skin, mirrored, blended, depth, video, occludes, layers, mask) {
        assert.equal(typeof occludes, "boolean");
        assert.ok(Number.isInteger(mask) && mask !== 0, "Every draw names the layers views see it on.");
        // DrawData: the 192 bytes of the lit surface, then toon, outline, coat, sheen, relief (ShadingConstants) and TextureMapping.
        assert.equal(uniforms.byteLength, 336);
        assert.ok(layers === 0 || layerSurfaces.has(layers));
        assert.equal(skin.byteLength % 64, 0);
        assert.ok(meshes.has(mesh));
        for (const id of [albedo, normal, mr, ao, emission, height, ramp]) assert.ok(id === 0 || textures.has(id));
        if (video) assert.ok(videos.has(video));
        assert.ok(Number.isFinite(depth));
        const values = floats(uniforms);
        submissions.push({
            mesh, albedo, normal, emission, height, mask, rotation: values[2], emissive: values[40],
            channels: new Uint32Array(uniforms.slice().buffer)[47],
            joints: [...floats(skin)], blended, video, occludes, graph: values[46],
            world: [...values.subarray(0, 16)], color: [...values.subarray(32, 36)],
            toon: [...values.subarray(48, 52)], outline: [...values.subarray(52, 56)], coat: [...values.subarray(56, 60)],
            sheen: [...values.subarray(60, 64)], relief: [...values.subarray(64, 68)],
            uv: [...values.subarray(68, 72)].map(v => v + 0), // -0 reads as 0
        });
    },
    endFrame() { frames++; },
    addViewTexture(width, height) {
        textures.set(nextId, true);
        viewTextures.set(nextId, `${width}x${height}`);
        return nextId++;
    },
    drawView(texture, left, top, width, height, view, post, mask, lut, averages) {
        assert.equal(averages, weighted, "A view averages transparent layers as its scene does.");
        assert.ok(viewTextures.has(texture) && textures.has(texture), "A view renders into a live view texture.");
        assert.equal(view.byteLength, 1376);
        assert.equal(post.byteLength, 128);
        assert.equal(lut, 0);
        const [outputWidth, outputHeight] = viewTextures.get(texture).split("x").map(Number);
        assert.ok(left >= 0 && top >= 0 && width > 0 && height > 0 && left + width <= outputWidth && top + height <= outputHeight);
        viewDraws.push({ texture, area: [left, top, width, height], frame: [...floats(view)], post: [...floats(post)], mask });
    },
    addWater() {
        waters.add(nextId);
        return nextId++;
    },
    removeWater(id) { assert.ok(waters.delete(id)); },
    waterWaves(waves) { assert.equal(waves.byteLength, 11 * 16); },
    drawWater(id, mesh, indexCount, uniforms, flow, normal, impulses, steps, courant, damping) {
        assert.ok(waters.has(id) && meshes.has(mesh));
        assert.equal(uniforms.byteLength, 128);
        assert.equal(impulses.length % 4, 0);
        assert.ok(indexCount > 0 && indexCount % 3 === 0 && steps >= 0 && courant > 0 && damping > 0);
        waterDraws.push({ id, values: [...floats(uniforms)], flow, normal, impulses: [...impulses], steps });
    },
    decals(count, decals, tiles) {
        assert.equal(decals.byteLength, count * 144);
        const words = new Uint32Array(tiles.slice().buffer);
        // Each of the 32 x 18 tiles names a range of the indices after the header, which point at sent decals.
        assert.equal(words.length > 0, count > 0);
        if (count) {
            assert.equal(words[0], 32 * 18 * 2);
            for (let i = 32 * 18 * 2; i < words.length; i++) assert.ok(words[i] < count);
        }
        const values = floats(decals);
        decalList = Array.from({ length: count }, (_, i) => ({
            tint: [...values.slice(i * 36 + 16, i * 36 + 20)], maps: [...values.slice(i * 36 + 28, i * 36 + 32)],
        }));
    },
    decalImage(layer, rgba) {
        // Thirty-two albedo layers, then thirty-two normal map layers, 128 px square.
        assert.ok(layer >= 0 && layer < 64);
        assert.equal(rgba.byteLength, 128 * 128 * 4);
        decalImageLayers.push(layer);
    },
    loadingStatus(name) { statuses.push(name); },
    downloadFile(name, bytes) { downloads.set(name, Buffer.from(bytes)); },
    windowApply(fullscreen, width, height, frameRateCap, title, maxPixelRatio, orientation) { windowRequests.push({ fullscreen, width, height, frameRateCap, title, maxPixelRatio, orientation }); },
    windowMeasure: () => [960, 540, 1920, 1080, 0, 0, 0, 0],
    addSound(id, channels, rate, pcm) {
        assert.equal(channels, 1);
        assert.equal(rate, 22050);
        assert.ok(pcm.byteLength > 0);
        sounds.set(id, pcm.byteLength);
        uploadedAudio++;
    },
    releaseSound(id) { assert.ok(sounds.delete(id)); },
    createVoice(id, sound, streamed) {
        assert.ok(sounds.has(sound));
        voices.set(id, { sound, streamed });
    },
    updateVoice(id, bus, gain, pitch, loop, lowPass, send, spatial, x, y, z) {
        assert.ok(voices.has(id));
        assert.ok(buses.has(bus), "A voice plays on a bus the page already has.");
        assert.ok(gain >= 0 && pitch > 0 && lowPass >= 0 && send >= 0 && [x, y, z].every(Number.isFinite));
        Object.assign(voices.get(id), { gain, spatial });
    },
    playVoice(id) {
        const voice = voices.get(id);
        if (!voice.spatial) {
            // A mono sound that is not placed shares its power between the speakers.
            assert.ok(Math.abs(voice.gain - 0.35 * Math.SQRT1_2) < 1e-6);
            playedAudio++;
        }
    },
    pauseVoice(id) { assert.ok(voices.has(id)); },
    stopVoice(id) { assert.ok(voices.has(id)); },
    voicePlaying: id => voices.has(id),
    deleteVoice(id) { assert.ok(voices.delete(id)); },
    updateBus(name, parent, volume) {
        assert.ok(parent === "" || buses.has(parent), "Parents reach the page before their children.");
        buses.set(name, volume);
    },
    deleteBus(name) { assert.ok(buses.delete(name)); },
    readBuses: names => names.split("\n").flatMap(name => (assert.ok(buses.has(name)), [0, 0])),
    setSurroundings() {},
    setListener() {},
    canvasAtlas(width, height, rgba) {
        assert.equal(width * height * 4, rgba.byteLength);
        canvasAtlas = { width, height };
    },
    drawWorldText(instances, batches, style) {
        // WorldTextBatcher.GlyphInstance is eight vec4s; each batch is atlas, first glyph, glyph count, on top.
        assert.equal(instances.byteLength % 128, 0);
        assert.equal(batches.byteLength % 16, 0);
        const draws = new Int32Array(batches.buffer, batches.byteOffset, batches.byteLength / 4);
        worldText = { glyphs: instances.byteLength / 128, batches: [...draws], style: [...floats(style)], frame: frames };
        for (let i = 0; i < draws.length; i += 4) assert.ok(textures.has(draws[i]), "World text samples an uploaded atlas.");
    },
    drawParticles(instances, batches, axes) {
        // ParticleBatcher: 52-byte ParticleInstances; each batch is sprite, additive, first instance, instance count.
        assert.equal(instances.byteLength % 52, 0);
        assert.equal(batches.byteLength % 16, 0);
        assert.equal(axes.byteLength, 32);
        assert.equal(particles, undefined, "One particle upload per frame.");
        particleCalls++;
        const draws = [...new Int32Array(batches.buffer, batches.byteOffset, batches.byteLength / 4)];
        const values = floats(instances);
        const count = instances.byteLength / 52;
        let next = 0;
        const list = [];
        for (let i = 0; i < draws.length; i += 4) {
            const [sprite, additive, first, length] = draws.slice(i, i + 4);
            assert.ok(textures.has(sprite), "Particles sample an uploaded sprite.");
            assert.equal(first, next, "Batches cover the instances in order.");
            assert.ok(length > 0);
            next += length;
            list.push({ sprite, additive: additive === 1, first, count: length });
        }
        assert.equal(next, count);
        const instance = index => ({ position: [...values.subarray(index * 13, index * 13 + 3)], size: values[index * 13 + 3],
            color: [...values.subarray(index * 13 + 4, index * 13 + 8)], stretch: [...values.subarray(index * 13 + 10, index * 13 + 13)] });
        particles = { count, batches: list, axes: [...floats(axes)], instance };
    },
    addSpriteChunk(instances) {
        assert.ok(instances.byteLength > 0 && instances.byteLength % 112 === 0, "A chunk is whole tiles.");
        spriteChunks.set(nextSpriteChunk, instances.byteLength / 112);
        return nextSpriteChunk++;
    },
    releaseSpriteChunk(chunk) {
        assert.ok(spriteChunks.delete(chunk), "A chunk is freed once.");
    },
    drawSprites(instances, batches, spaces, lights, outlines, edges, skinVertices, skinIndices, skinData) {
        // SpriteBatcher: 112-byte SpriteInstance of seven vec4s; each batch is texture, normal map, lit, first instance, count,
        // the tilemap chunk the instances are in (0 for the frame's own), the index of its 96-byte space, the emission map,
        // whether it is additive and whether it draws sprite rigs, whose first and count are indices of 32-byte vertices bent
        // by the vec4s of skinData. Light2DPacker: a 16-byte header, the lights of nine vec4s, the corners of the freeform lights
        // and 32-byte shadow edges.
        assert.equal(instances.byteLength % 112, 0);
        assert.equal(batches.byteLength % 40, 0);
        assert.equal(outlines.byteLength % 16, 0);
        assert.equal(edges.byteLength % 32, 0);
        const [count2D, only2D] = new Uint32Array(lights.buffer, lights.byteOffset, 2);
        assert.equal(lights.byteLength, 16 + count2D * 144);
        assert.ok(spaces.byteLength > 0 && spaces.byteLength % 96 === 0);
        assert.equal(spriteDraws, undefined, "One sprite upload per frame.");
        const draws = new Int32Array(batches.buffer, batches.byteOffset, batches.byteLength / 4);
        const indices = new Uint32Array(skinIndices.buffer, skinIndices.byteOffset, skinIndices.byteLength / 4);
        const list = [];
        let next = 0, nextIndex = 0;
        for (let i = 0; i < draws.length; i += 10) {
            const [texture, normal, lit, first, count, chunk, space, emission, additive, skin] = draws.subarray(i, i + 10);
            assert.ok(textures.has(texture) && textures.has(normal) && textures.has(emission), "Sprites sample uploaded textures.");
            assert.ok(space >= 0 && space < spaces.byteLength / 96);
            assert.ok(count > 0);
            if (skin) {
                assert.ok(first === nextIndex && count % 3 === 0, "Rigs draw whole triangles, in order.");
                assert.ok(indices.subarray(first, first + count).every(index => index < skinVertices.byteLength / 32), "Triangles use uploaded vertices.");
                nextIndex += count;
            } else if (chunk) assert.ok(first + count <= spriteChunks.get(chunk), "A draw stays inside its chunk.");
            else {
                assert.equal(first, next, "Batches cover the instances in order.");
                next += count;
            }
            list.push({ texture, normal, lit: lit === 1, count, chunk, additive: additive === 1, skin: skin === 1 });
        }
        assert.equal(nextIndex, indices.length);
        assert.equal(skinData.byteLength % 16, 0);
        assert.equal(next, instances.byteLength / 112);
        const values = floats(instances);
        const lightValues = floats(lights.slice(16));
        spriteDraws = {
            skin: [...floats(skinData)], batches: list, only2D: only2D === 1, shadowEdges: edges.byteLength / 32,
            lights: Array.from({ length: count2D }, (_, i) => ({ type: lightValues[i * 36 + 3], x: lightValues[i * 36], softness: lightValues[i * 36 + 11], row: lightValues[i * 36 + 16], image: lightValues[i * 36 + 22] })),
            instance: i => ({ x: values[i * 28], y: values[i * 28 + 1], width: values[i * 28 + 4],
                center: [0, 1].map(k => values[i * 28 + k] + (values[i * 28 + 4 + k] + values[i * 28 + 8 + k]) / 2), uv: [...values.subarray(i * 28 + 12, i * 28 + 16)], color: [...values.subarray(i * 28 + 20, i * 28 + 24)] }),
        };
    },
    drawTrails(vertices, batches) {
        // TrailBatcher: 36-byte TrailVertex (position, colour, UV); each batch is texture, additive, first vertex, vertex
        // count and the softness as float bits, one triangle strip per trail.
        assert.equal(vertices.byteLength % 36, 0);
        assert.equal(batches.byteLength % 20, 0);
        assert.equal(trails, undefined, "One trail upload per frame.");
        trailCalls++;
        const draws = new Int32Array(batches.buffer, batches.byteOffset, batches.byteLength / 4);
        const softness = new Float32Array(batches.buffer, batches.byteOffset, batches.byteLength / 4);
        const values = floats(vertices);
        const list = [];
        let next = 0;
        for (let i = 0; i < draws.length; i += 5) {
            const [texture, additive, first, count] = draws.subarray(i, i + 4);
            assert.ok(textures.has(texture), "Trails sample an uploaded texture.");
            assert.ok(count >= 4 && count % 2 === 0, "Each strip pairs a left and a right vertex per section.");
            assert.ok(first >= 0 && first + count <= vertices.byteLength / 36);
            next += count;
            list.push({ texture, additive: additive === 1, first, count, softness: softness[i + 4] });
        }
        assert.equal(next, vertices.byteLength / 36, "The strips cover every vertex once.");
        const vertex = index => ({ position: [...values.subarray(index * 9, index * 9 + 3)],
            color: [...values.subarray(index * 9 + 3, index * 9 + 7)], uv: [...values.subarray(index * 9 + 7, index * 9 + 9)] });
        trails = { batches: list, vertex };
    },
    drawCanvas(vertices, batches, scale, backdropRadius) {
        // Each batch: first vertex, vertex count, scissor, then -1 for the font atlas, -2 for the blurred backdrop or the
        // texture of a DrawImage.
        assert.equal(vertices.byteLength % 120, 0);
        assert.equal(batches.byteLength % 28, 0);
        assert.equal(scale, 1);
        canvasVertices = vertices.byteLength / 20;
        const draws = new Int32Array(batches.buffer, batches.byteOffset, batches.byteLength / 4);
        const corners = new Float32Array(vertices.buffer, vertices.byteOffset, vertices.byteLength / 4);
        canvasImages = [];
        canvasBackdrop = undefined;
        for (let i = 6; i < draws.length; i += 7) {
            assert.ok(draws[i] >= -2 && (draws[i] < 0 || textures.has(draws[i])), "Canvas images sample an uploaded texture.");
            if (draws[i] >= 0) canvasImages.push(draws[i]);
            if (draws[i] !== -2) continue;
            // A vertex: position (2 floats), uv (2 floats), colour. The quad's first corner and its screen coordinate.
            const first = draws[i - 6] * 5;
            canvasBackdrop = { radius: backdropRadius, position: [...corners.subarray(first, first + 2)],
                uv: [...corners.subarray(first + 2, first + 4)] };
        }
        if (!canvasBackdrop) assert.equal(backdropRadius, 0, "No blur without a backdrop batch.");
    },
    addVideo(id, key, bytes) {
        assert.equal(key, "video-signal.webm");
        assert.equal(Buffer.from(bytes.subarray(0, 4)).toString("hex"), "1a45dfa3");
        videos.set(id, { time: 0, endings: 0, playing: false, loop: false, volume: 1, rate: 1 });
    },
    setVideoBus(id, bus) { assert.ok(videos.has(id) && buses.has(bus)); },
    setVideo(id, playing, loop, volume, rate) {
        assert.ok(volume >= 0 && volume <= 1 && rate >= 0.25 && rate <= 4);
        Object.assign(videos.get(id), { playing, loop, volume, rate });
    },
    seekVideo(id, seconds) { videos.get(id).time = seconds; },
    // One read a frame for every player of a scene: the elements advance a frame of their own clock, as a browser does.
    readVideos(ids) {
        const states = [];
        for (const id of ids.split("\n")) {
            const video = videos.get(id);
            if (video.playing) video.time += video.rate / 60;
            if (video.time >= clipSeconds) {
                video.endings++;
                video.time = video.loop ? 0 : clipSeconds;
                video.playing &&= video.loop;
            }
            states.push(4, video.time, clipSeconds, video.endings, 64, 36, 0, 0, 0, video.time, video.time);
        }
        return states;
    },
    addVideoTexture(video) {
        assert.ok(videos.has(video));
        textures.set(nextId, true);
        videoTextures.add(nextId);
        return nextId++;
    },
    removeVideo(id) { assert.ok(videos.delete(id)); },
});

// The pack arrives as the gzip parts game.pack.json lists; the export split it without changing a byte.
const index = JSON.parse(await readFile(new URL("game.pack.json", site), "utf8"));
const pack = await fetchPack();
assert.equal(pack.length, index.size);
assert.ok(index.parts.every(part => part.length <= 16 << 20), "Parts hold at most 16 MiB of the pack.");
assert.equal(index.parts.reduce((sum, part) => sum + part.length, 0), index.size);
assert.deepEqual([...pack.subarray(0, 4)], [0x50, 0x4b, 0x03, 0x04], "The assembled pack is the ZIP the exporter wrote.");
const manifest = await (await fetchFile("./player.json")).text();
assert.deepEqual(JSON.parse(manifest).inputActions.sets[0].actions[0].bindings.map(binding => binding.path), ["Key/Number3", "Pad/Y"],
    "The input map of the project settings travels in the manifest.");
assert.ok([".input.json", ".preset.json", "template.json"].every(name => !Buffer.from(pack).includes(name)),
    "Files that only the editor reads stay out of the package.");
const font = new Uint8Array(await readFile(new URL("Inter-Regular.ttf", site)));
assert.equal(player.Load(pack, manifest, font, false), "Vultured Web example");
const frame = (seconds = 1 / 60) => player.Frame(seconds, 800, 600, 1);
frame(0);
const firstFrameMilliseconds = performance.now() - start;
assert.equal(lightCount, 2);
assert.equal(activeShadow, true);
assert.equal(ltcTexels, 1, "The area-light LTC table reaches the GPU once.");
assert.equal(environmentBakes, 1, "The first frame bakes the environment maps.");
assert.equal(fogUniforms, undefined, "The example starts without fog.");
// Ground, cube, sphere, two robot parts, video panel and the crouch station: beam, two posts and the walker's body.
assert.equal(submissions.length, 10);
assert.equal(meshes.size, 6);
assert.ok(submissions[1].albedo);
assert.ok(submissions[1].normal);
assert.equal(textures.get(submissions[1].albedo), true);
assert.equal(textures.get(submissions[1].normal), false);
assert.equal(videos.size, 1);
assert.ok(canvasAtlas.width > 0, "The Canvas2D font atlas reaches the GPU.");
assert.ok(canvasVertices > 6, "The example's HUD text reaches the overlay pass.");
// The HUD draws spark.png, which the script loaded with App.LoadTexture, as an sRGB Canvas2D image.
assert.equal(canvasImages.length, 1, "Canvas2D.DrawImage reaches the overlay pass.");
const scriptSpark = canvasImages[0];
assert.equal(textures.get(scriptSpark), true, "App.LoadTexture samples a colour image as sRGB.");
// The sign's World Text component: one depth-tested batch of eight glyphs over Inter's signed distance atlas.
assert.equal(worldText?.glyphs, 8, "The sign's VULTURED reaches the scene pass.");
assert.deepEqual(worldText.batches.slice(1), [0, 8, 0]);
assert.deepEqual(worldText.style, [0, 8, 0, 0], "No world text fog; distance range of 8 texels.");
const textAtlas = worldText.batches[0];
// The Sparks component bursts 40 particles when the scene starts: one additive batch with its sRGB spark.png sprite.
// The Mist component has not spawned yet.
assert.equal(particles?.count, 40, "The authored burst reaches the particle pass.");
assert.deepEqual(particles.batches.map(({ additive, first, count }) => [additive, first, count]), [[true, 0, 40]]);
const sparkSprite = particles.batches[0].sprite;
assert.equal(textures.get(sparkSprite), true, "The component's texture is sampled as colour.");
const [right, up] = [particles.axes.slice(0, 3), particles.axes.slice(4, 7)];
const dot = (a, b) => a.reduce((sum, value, i) => sum + value * b[i], 0);
assert.ok(Math.abs(dot(right, right) - 1) < 1e-5 && Math.abs(dot(up, up) - 1) < 1e-5 && Math.abs(dot(right, up)) < 1e-5,
    "The quads face the camera along its right and up axes.");
const firstSpark = particles.instance(0);
assert.ok(firstSpark.color[0] > 1, "Additive sparks keep their HDR colour.");
assert.equal(player.WantsPointerLock(), false);
player.PointerLocked(true);
assert.equal(player.WantsPointerLock(), true);
player.PointerLocked(false);
const baseMeshes = meshes.size;
const firstRotation = submissions[1].rotation;
const firstPalette = submissions.find(draw => draw.joints.length === 32).joints;
player.Keyboard("L", true);
player.Keyboard("Space", true);
player.MousePosition(325, 320);
player.MouseButton(0, true);
frame();
assert.equal(lightCount, 1);
assert.ok(Math.abs(submissions[1].rotation - firstRotation) > 0.03);
assert.ok(submissions[1].emissive > 0, "Picking the cube changes the submitted surface.");
assert.notDeepEqual(submissions.find(draw => draw.joints.length === 32).joints, firstPalette);
assert.equal(uploadedAudio, 1);
assert.deepEqual([...buses.keys()].sort(), ["Master", "Music", "SFX", "UI", "Voice"]);
assert.equal(playedAudio, 1);
player.ResetInput();
for (let i = 0; i < 20; i++) frame();
// A third of a second later the mist is rising: its alpha particles come first, back to front from the camera, with the soft
// default sprite; the sparks follow in one additive batch. The emitters step every frame, so the particles move.
{
    const [alpha, additive] = particles.batches;
    assert.ok(particles.batches.length === 2 && !alpha.additive && additive.additive, "One alpha and one additive draw.");
    assert.equal(textures.get(alpha.sprite), false, "The soft default sprite is linear.");
    assert.equal(additive.sprite, sparkSprite, "The spark sprite uploads once.");
    assert.ok(alpha.count >= 5 && additive.count > 60, `Mist ${alpha.count}, sparks ${additive.count}.`);
    const eye = frameValues.slice(48, 51);
    const distance = index => particles.instance(index).position.reduce((sum, value, i) => sum + (value - eye[i]) ** 2, 0);
    for (let i = 1; i < alpha.count; i++) assert.ok(distance(i - 1) >= distance(i) - 1e-4, "Alpha particles are drawn back to front.");
    assert.notDeepEqual(particles.instance(alpha.count).position, firstSpark.position);
}

// The Paint mark's Decal component projects checker.png with checker-normal.png, each into the first layer of its kind.
{
    const [paint] = decalList;
    assert.equal(decalList.length, 1, "The authored decal reaches the mesh shader.");
    assert.deepEqual(paint.maps.slice(0, 3), [0, 32, 1]);
    assert.deepEqual(paint.tint.map(value => value.toFixed(2)), ["1.00", "0.55", "0.25", "1.00"]);
    assert.deepEqual(decalImageLayers, [0, 32], "Decal images upload once.");
}

// The Comet under the spinning cube carries a Trail component: one additive strip with the spark.png the Sparks component
// also names, so both share one upload, its HDR start colour at the newest end and the authored width.
{
    const comet = trails?.batches[0];
    assert.ok(trails?.batches.length === 1 && comet.additive, "The authored trail reaches the scene pass.");
    assert.equal(comet.texture, sparkSprite, "The component's image is the package image the particles use.");
    assert.equal(comet.softness, 0);
    const newest = trails.vertex(comet.first + comet.count - 1);
    assert.ok(newest.color[0] > 2.5, "Additive trails keep their HDR colour.");
    assert.deepEqual(newest.uv.map(value => value.toFixed(2)), ["1.00", "0.00"], "U spans the width; V starts at the newest end.");
    const width = Math.hypot(...newest.position.map((value, i) => value - trails.vertex(comet.first + comet.count - 2).position[i]));
    assert.ok(Math.abs(width - 0.3) < 1e-3, `The newest section is the authored 0.3 m wide (${width}).`);
}

function key(name) {
    player.Keyboard(name, true);
    frame();
    player.Keyboard(name, false);
}
// The script adds its own additive emitter with a burst of 120 and the spark.png it loaded, sways it every frame, paints
// it a sprite of its own, gives it back the soft default, then removes it.
key("E");
const fountain = particles.batches.at(-1);
assert.ok(fountain.additive && fountain.count >= 120, "The script's burst reaches the particle pass.");
assert.equal(fountain.sprite, scriptSpark, "The script's emitter draws the texture it loaded, uploaded once for the HUD and the particles.");
assert.notEqual(fountain.sprite, sparkSprite, "A texture the script loads is its own, as on desktop.");
frame();
{
    // The fountain is a flat fan across X of streaks along each particle's velocity, at most 0.25 m long and no longer
    // than the way each has come since its burst a frame ago.
    const fountain = particles.batches.at(-1);
    const streaks = Array.from({ length: fountain.count }, (_, i) => particles.instance(fountain.first + i).stretch);
    const lengths = streaks.map(stretch => Math.hypot(...stretch));
    assert.ok(lengths.every(length => length <= 0.25 + 1e-5), "Streaks stop at MaxStretch.");
    assert.ok(lengths.filter(length => length > 0.03).length >= 120, "The burst draws velocity-stretched streaks.");
    assert.ok(streaks.every(([, , z], i) => Math.abs(z) <= 0.03 * lengths[i] + 1e-6), "The streaks lie in the fan's plane.");
    const across = streaks.filter((_, i) => lengths[i] > 0.03).map(([x], i, all) => x / Math.hypot(...all[i]));
    assert.ok(Math.max(...across) - Math.min(...across) > 0.5, "The fan spreads its streaks across X.");
    assert.ok(particles.batches.slice(0, -1).every(batch => Array.from({ length: batch.count },
        (_, i) => particles.instance(batch.first + i).stretch).every(stretch => stretch.every(value => value === 0))),
        "Emitters without a stretch draw round quads.");
}
key("E");
const pulse = particles.batches.at(-1);
assert.ok(pulse.additive && pulse.count >= 120 && ![scriptSpark, sparkSprite].includes(pulse.sprite), "The live emitter changes sprite.");
assert.equal(textures.get(pulse.sprite), true, "The painted sprite is an sRGB dynamic texture.");
const pulseWrites = dynamicWrites.get(pulse.sprite);
frame();
frame();
assert.equal(particles.batches.at(-1).sprite, pulse.sprite, "The dynamic sprite keeps its texture.");
assert.equal(dynamicWrites.get(pulse.sprite), pulseWrites + 2, "Each frame the script paints it, its pixels reach the GPU.");
key("E");
const plain = particles.batches.at(-1);
assert.equal(textures.get(plain.sprite), false, "Setting the texture to null draws the soft default.");
frame();
assert.ok(!textures.has(pulse.sprite), "The dynamic sprite no pass draws is freed.");
key("E");
assert.ok(particles.batches.every(batch => batch.sprite !== plain.sprite || !batch.additive), "Removing the emitter stops its draw.");
// The script dresses the sphere in a material built from two loaded images, an sRGB albedo and a linear normal map, and
// gives back its own surface on the next press.
const sphereAlbedo = submissions[2].albedo;
key("M");
assert.ok(submissions[2].albedo !== sphereAlbedo && textures.get(submissions[2].albedo) === true, "The loaded albedo reaches the sphere.");
assert.ok(submissions[2].normal && textures.get(submissions[2].normal) === false, "The loaded normal map is linear.");
frame();
key("M");
assert.equal(submissions[2].albedo, sphereAlbedo, "The sphere gets its own surface back.");
// The script reads the Checker material asset's maps as textures (Material.Albedo, NormalMap) and builds a copy for the
// sphere: the package's checker image and normal map reach it, as sRGB and linear, at the size of the cube's checker.
frame();
key("B");
const borrowed = submissions[2];
assert.ok(borrowed.albedo !== sphereAlbedo && textures.get(borrowed.albedo) === true, "The asset's albedo getter reaches the sphere.");
assert.equal(textureSizes.get(borrowed.albedo), textureSizes.get(submissions[1].albedo), "It is the asset's checker image.");
assert.ok(borrowed.normal && textures.get(borrowed.normal) === false, "The asset's normal map getter is linear.");
frame();
key("B");
assert.equal(submissions[2].albedo, sphereAlbedo, "The sphere gets its own surface back.");
// Q steps the sphere through the script-set shading models: toon bands with an inverted hull of 3 px (the script turns
// the scene's hulls on), a clear coat over a sheen, then parallax relief from a linear height map; the fourth press gives
// the sphere its own surface back. DrawData carries ShadingConstants after the lit surface.
assert.deepEqual(submissions[2].toon.map(v => +v.toFixed(3)), [-1, 0.5, 0.25, 0.3], "A lit surface draws no toon.");
assert.deepEqual([submissions[2].outline[3], submissions[2].coat[3], submissions[2].relief[3]], [0, 0, 0], "Nor hulls, layers or relief.");
frame();
key("Q");
assert.deepEqual(submissions[2].toon.map(v => +v.toFixed(3)), [3, 0.5, 0.25, 0.5], "The toon material draws three bands and its rim.");
assert.equal(submissions[2].outline[3], 3, "Its hull is 3 px wide while the scene draws hulls.");
assert.equal(submissions[2].coat[3], 0, "A toon surface takes no layers, as on desktop.");
frame();
key("Q");
assert.deepEqual(submissions[2].coat.map(v => +v.toFixed(3)), [1, 0.05, 0.04, 1], "The clear coat reaches the sphere.");
assert.deepEqual(submissions[2].sheen.map(v => +v.toFixed(3)), [1, 0.7, 0.9, 0.5], "So does the sheen.");
assert.equal(submissions[2].outline[3], 0, "The script turned the hulls off.");
frame();
key("Q");
assert.deepEqual(submissions[2].relief.map(v => +v.toFixed(3)), [0.1, 0.5, 0, 1], "Parallax relief reaches the sphere.");
assert.deepEqual(submissions[2].uv, [2, 0, 0, 2], "The script's tiling reaches the sphere.");
assert.ok(submissions[2].height && textures.get(submissions[2].height) === false, "Its height map is linear.");
frame();
key("Q");
assert.equal(submissions[2].albedo, sphereAlbedo, "The sphere gets its own surface back.");
assert.equal(submissions[2].relief[3], 0, "Without relief.");
assert.deepEqual(submissions[2].uv, [1, 0, 0, 1], "Nor tiling.");
// 1 dresses the sphere in the script's surface graph: its seven nodes reach the node table once, and the sphere's draw
// names their header row; the next press gives the sphere its own surface back.
assert.ok(submissions.every(draw => draw.graph === 0), "No authored surface draws a graph.");
frame();
const uploadsBeforeGraph = graphUploads;
key("Number1");
{
    const row = submissions[2].graph;
    assert.ok(row > 0, "The sphere's draw names its graph.");
    const header = graphRows.slice(row * 8, row * 8 + 4);
    assert.deepEqual(header, [7, 4, 6, 0], "Seven nodes, colour from node 4, roughness from node 6.");
    const node = i => ({ value: graphRows.slice((row + 1 + i) * 8, (row + 1 + i) * 8 + 4).map(v => +v.toFixed(3)),
        code: graphRows.slice((row + 1 + i) * 8 + 4, (row + 1 + i) * 8 + 8) });
    assert.deepEqual(node(2), { value: [0, 0, 0, 8], code: [2, 0, 0, 0] }, "The checker keeps its frequency.");
    assert.deepEqual(node(4), { value: [0, 0, 0, 0.8], code: [4, 0, 3, 0] }, "The blend reads nodes 0 and 3.");
    assert.equal(graphUploads, uploadsBeforeGraph + 1);
}
frame();
assert.equal(graphUploads, uploadsBeforeGraph + 1, "An unchanged node table is not sent again.");
key("Number1");
assert.equal(submissions[2].graph, 0, "The sphere gets its own surface back.");
assert.equal(submissions[2].albedo, sphereAlbedo);
// The script throws a window it painted (a DynamicTexture) through the spot and gives the lamp a cube cookie: the window
// fills one light image layer and the cube six, once. The next press swaps the window for a loaded image, the third
// takes both cookies away. GpuLight.Extra: x = kind, y = image layer, z = first cube layer.
const localLights = () => Array.from({ length: lightCount }, (_, i) => lightValues.slice(i * 32 + 12, i * 32 + 16))
    .filter(extra => extra[0] === 0);
key("L");
assert.equal(lightCount, 2, "L switches the lamp back on.");
assert.ok(localLights().every(extra => extra[1] < 0 && extra[2] < 0), "The sample's lamp and spot start without cookies.");
lightImageLayers.length = 0;
key("K");
assert.deepEqual(lightImageLayers.filter(layer => layer >= 8), [8, 9, 10, 11, 12, 13], "The cube cookie fills the six layers after the images.");
const [windowLayer, ...otherImages] = lightImageLayers.filter(layer => layer < 8);
assert.equal(otherImages.length, 0, "The painted window fills one image layer.");
assert.ok(localLights().some(extra => extra[1] === windowLayer && extra[2] < 0), "The spot projects the window.");
assert.ok(localLights().some(extra => extra[1] < 0 && extra[2] === 8), "The lamp samples its cube.");
frame();
assert.equal(lightImageLayers.length, 7, "Cookies upload once, as on desktop.");
key("K");
assert.equal(lightImageLayers.length, 8, "The loaded image takes a layer of its own.");
assert.ok(localLights().some(extra => extra[1] === lightImageLayers[7]), "The spot projects the loaded image.");
assert.ok(localLights().some(extra => extra[2] === 8), "The lamp keeps its cube.");
// The spot also shines through an IES profile now, uploaded once, and leaves out the sphere's light channel.
const spotWords = () => {
    const spot = Array.from({ length: lightCount }, (_, i) => lightValues.slice(i * 32, i * 32 + 32)).find(light => light[13] >= 0);
    return new Uint32Array(new Float32Array(spot).buffer);
};
const [spotChannels, , spotProfile] = spotWords().slice(24);
assert.deepEqual([profileUploads, spotProfile, submissions[2].channels], [1, 1, 1 << 5]);
assert.equal(spotChannels & submissions[2].channels, 0, "The spot leaves out the sphere.");
assert.notEqual(spotChannels & submissions[0].channels, 0, "It lights the rest.");
frame();
assert.equal(profileUploads, 1, "An unchanged profile is not sent again.");
key("K");
assert.equal(submissions[2].channels, 1, "The sphere follows its layers again.");
assert.ok(localLights().every(extra => extra[1] < 0 && extra[2] < 0), "Null cookies leave the lights plain.");
key("L");
assert.equal(lightCount, 1);
// The script shows a frosted panel over the video board: one backdrop batch sampling the picture at its own screen
// position, blurred by the radius the script set (a Gaussian), then a wider one (Dual Kawase), then hidden.
assert.equal(canvasBackdrop, undefined, "The sample starts without a blurred panel.");
key("U");
assert.equal(canvasBackdrop?.radius, 6, "The script's backdrop radius reaches the overlay pass.");
const [panelX, panelY] = canvasBackdrop.position;
assert.ok(Math.abs(panelX - 800 * 0.55) < 1e-3 && Math.abs(panelY - 600 * 0.18) < 1e-3);
assert.ok(Math.abs(canvasBackdrop.uv[0] - panelX / 800) < 1e-6 && Math.abs(canvasBackdrop.uv[1] - panelY / 600) < 1e-6,
    "The panel samples the backdrop at its screen position.");
frame();
key("U");
assert.equal(canvasBackdrop?.radius, 32);
frame();
key("U");
assert.equal(canvasBackdrop, undefined, "The third press hides the panel.");
// The script rewrites the sign and turns on the world text fog.
key("N");
assert.equal(worldText.glyphs, 9, "HELLO, WEB draws nine glyphs.");
assert.equal(worldText.batches[0], textAtlas, "The font's atlas uploads once.");
assert.ok(Math.abs(worldText.style[0] - 0.08) < 1e-6, "WorldTextFogDensity reaches the text pass.");
frame();
key("N");
assert.equal(worldText.glyphs, 8);
// The script switches the scene's volumetric fog on: its density, albedo and anisotropy reach the fog pass.
key("F");
assert.ok(fogUniforms, "Fog uniforms reach the fog pass.");
assert.ok(Math.abs(fogUniforms[20] - 0.035) < 1e-6);
assert.ok(Math.abs(fogUniforms[27] - 0.4) < 1e-6);
frame();
assert.equal(fogUniforms[18], 1, "The second fog frame reprojects the first.");
key("F");
assert.equal(fogUniforms, undefined);
// PostUniforms: grade (contrast, saturation, temperature, exposure), finish (vignette, grain, frame), effects (bloom, FXAA).
assert.deepEqual(postUniforms.slice(0, 3), [1, 1, 0]);
assert.equal(postUniforms[4], 0);
assert.equal(postUniforms[9], 1, "FXAA is on by default.");
const grainFrame = postUniforms[6];
// The script grades the picture: saturation, temperature and vignette reach the tone mapping pass.
key("G");
assert.ok(Math.abs(postUniforms[1] - 0.3) < 1e-6);
assert.ok(Math.abs(postUniforms[2] + 0.4) < 1e-6);
assert.ok(Math.abs(postUniforms[4] - 0.5) < 1e-6);
assert.notEqual(postUniforms[6], grainFrame, "The grain moves every frame.");
frame();
key("G");
assert.deepEqual(postUniforms.slice(0, 3), [1, 1, 0]);
// The example's sky has clouds (coverage 0.5, density 1, 1500 m up, 1500 m thick): each frame marches them into the
// other history slot and reprojects the previous view, offset by the wind drift since.
assert.deepEqual(frameValues.slice(112, 116), [0.5, 1, 1500, 1500]);
assert.ok(cloudConstants, "The cloud layer is marched.");
const firstSlot = cloudSlot;
frame();
assert.equal(cloudSlot, 1 - firstSlot, "The cloud history ping-pongs.");
assert.equal(cloudConstants[19], 1, "The second cloud frame reprojects the first.");
assert.ok(cloudConstants[20] < 0 && cloudConstants[22] < 0, "The wind moved the clouds since the previous frame.");
// The script turns the scene's screen-space ambient occlusion on: its strength reaches the surfaces and the GTAO pass
// reprojects its history from the second frame, then turns it off again.
assert.equal(screenConstants, undefined, "The example starts without screen-space effects.");
assert.equal(frameValues[120], 0);
key("O");
assert.equal(frameValues[120], 1, "OcclusionStrength reaches the surfaces.");
assert.ok(Math.abs(screenConstants[48] - 0.8) < 1e-6, "OcclusionRadius reaches the GTAO pass.");
assert.equal(screenConstants[52], 0);
frame();
assert.equal(screenConstants[52], 1, "The second GTAO frame reprojects the first.");
key("O");
assert.equal(screenConstants, undefined);
assert.equal(frameValues[120], 0);
// The script clears the sky through Scene.Lighting, which stops the march, and brings the clouds back.
const bakesBeforeClear = environmentBakes;
key("C");
assert.equal(frameValues[112], 0);
assert.equal(cloudConstants, undefined);
frame();
for (let i = 0; i < 10; i++) frame();
assert.equal(environmentBakes, bakesBeforeClear + 1, "The cleared sky rebakes the environment once (IblSchedule).");
key("C");
assert.ok(cloudConstants, "The clouds come back.");
assert.equal(cloudConstants[19], 0, "History restarts after the sky was clear.");
// Rendering.GodRayStrength and LensFlareStrength (0.4 and 0.25 by default) scale with how far the sun is on screen.
assert.ok(sunScreen[3] >= 0 && sunScreen[3] <= 0.4 && sunScreen[4] >= 0 && sunScreen[4] <= 0.25);
assert.ok(sunScreen[3] === 0 || Math.abs(sunScreen[3] / sunScreen[4] - 0.4 / 0.25) < 1e-4);
// Frame floats: sun colour at 56, weather intensities (rain, snow, wetness, snow cover) at 96, the occlusion map's depth
// range at 101, the weather drift at 104.
const dryWeather = frameValues.slice(96, 104);
const drySun = frameValues[56];
assert.deepEqual(dryWeather, [0, 0, 0, 0, 0, 0, 0, 0], "The example starts without weather.");
assert.ok(!submissions.some(draw => draw.occludes), "Without weather no surface draws into the occlusion map.");
assert.deepEqual(precipitationCounts, [0, 0, 0, 0], "Without weather nothing falls.");
// The script brings rain in: the session advances the weather, which wets surfaces, dims the sun and draws the map.
key("T");
for (let i = 0; i < 200; i++) frame();
assert.ok(Math.abs(frameValues[96] - 0.82) < 1e-6 && Math.abs(frameValues[98] - 0.88) < 1e-6, "Rain and wetness reach the surfaces.");
assert.equal(frameValues[101], 256);
assert.ok(Math.abs(frameValues[56] / drySun - 0.38) < 1e-4, "Rain dims the sun as on desktop.");
assert.ok(frameValues[104] !== 0, "The weather's wind drifts the clouds.");
assert.ok(submissions.some(draw => draw.occludes && !draw.blended), "Opaque surfaces under the sky occlude the rain.");
// Rain streaks, snowflakes, splash rings and their four droplets each, as the desktop draws them.
assert.deepEqual(precipitationCounts, [7790, 0, 533, 2132], "Rain falls and splashes at the desktop's counts.");
key("T");
for (let i = 0; i < 200; i++) frame();
assert.deepEqual(frameValues.slice(96, 100), [0, 0, 0, 0], "The script clears the weather again.");
assert.deepEqual(precipitationCounts, [0, 0, 0, 0], "The rain stops with the weather.");
key("A");
frame();
assert.equal(statuses.at(-1), "Accent");
assert.equal(meshes.size, baseMeshes);
frame();
assert.deepEqual(statuses.slice(-2), ["Accent", ""]);
assert.equal(meshes.size, baseMeshes + 2);
assert.equal([...voices.values()].filter(voice => voice.spatial).length, 1);
assert.ok(submissions.some(draw => draw.blended));
key("A");
frame();
assert.equal(meshes.size, baseMeshes);
assert.equal([...voices.values()].filter(voice => voice.spatial).length, 0);
assert.ok(!submissions.some(draw => draw.blended));

key("A");
frame();
frame();
assert.equal(meshes.size, baseMeshes + 2);
key("R");
frame();
assert.equal(statuses.at(-1), "Main");
frame();
assert.equal(meshes.size, baseMeshes);
assert.equal([...voices.values()].filter(voice => voice.spatial).length, 0);
assert.equal(videos.size, 1);

meshes.clear();
textures.clear();
player.ResetGpu();
frame();
assert.equal(meshes.size, baseMeshes);
assert.equal(ltcTexels, 2, "A new device receives the LTC table again.");
const sprites = new Set(particles?.batches.map(batch => batch.sprite)).size;
assert.ok(sprites > 0, "The particles draw on the new device.");
assert.equal(canvasImages.length, 1, "The HUD image draws on the new device.");
assert.equal(textures.size, 3 + sprites + 1,
    "A new device receives the scene's maps, the world text atlas, the particle sprites and the HUD image in use again.");
assert.equal(videos.size, 1);

// The script lays a puddle: its level, look, reflections and wet shore reach the water pass (WaterSurfaceUniforms).
assert.equal(waters.size, 0);
key("P");
assert.equal(waters.size, 1);
const puddle = waterDraws[0].values;
assert.equal(waterDraws.length, 1);
assert.ok(Math.abs(puddle[2] - 0.01) < 1e-6, "The node's height is the water level.");
assert.equal(puddle[7], 1, "Still water in a rectangle.");
assert.deepEqual(puddle.slice(8, 11), [26, 28, 30]);
assert.ok(Math.abs(puddle[20] - 0.008) < 1e-6 && Math.abs(puddle[23] - 0.035) < 1e-6);
assert.deepEqual([puddle[21], puddle[22]], [1, 1], "Screen reflections and rain rings are on.");
assert.equal(frameValues[121], 1, "The script turned the scene's screen-space reflections on for the puddle.");
assert.ok(screenConstants, "The reflection trace runs over the screen prepass.");
assert.equal(screenConstants[53], 0, "The first traced frame has no reflection history.");
assert.ok(Math.abs(screenConstants[49] - 25) < 1e-6 && Math.abs(screenConstants[50] - 0.18) < 1e-6,
    "ReflectionDistance and ReflectionThickness reach the trace.");
assert.equal(decalList.filter(decal => decal.maps[3] === 1).length, 1, "The wet shore soaks the ground around the puddle.");
assert.ok(waterDraws[0].flow === 0 && waterDraws[0].normal === 0);
assert.equal(waterDraws[0].impulses.length, 4, "The puddle's Ripple component drops its first ring.");
let rings = 0;
for (let i = 0; i < 125; i++) {
    frame();
    rings += waterDraws[0].impulses.length / 4;
}
assert.equal(rings, 2, "The Ripple component drops a ring every second.");
assert.equal(screenConstants[53], 1, "Later traced frames read the previous frame's reflections.");
// A second press splashes it: the impulse reaches the ripple grid, which then steps every frame.
frame();
key("P");
assert.equal(waterDraws[0].impulses.length, 4);
assert.ok(waterDraws[0].impulses[3] > 0 && waterDraws[0].steps > 0);
frame();
assert.ok(waterDraws[0].steps > 0 && waterDraws[0].impulses.length === 0);
// Rain drops rings on the open puddle, as on desktop.
key("T");
for (let i = 0; i < 200; i++) {
    frame();
    rainDrops += waterDraws[0].impulses.length / 4;
}
assert.ok(rainDrops > 5, `Rain lands on the puddle (${rainDrops} drops).`);

// H sends the script's Walker crouching under the low beam, where TryStand fails; the next press walks it out and it
// stands once clear; the third destroys its controller and hides it. Its orange body follows the controller's height.
const walker = () => {
    const draws = submissions.filter(draw => Math.abs(draw.color[0] - 1) < 1e-3 && Math.abs(draw.color[1] - 0.45) < 1e-3 && Math.abs(draw.color[2] - 0.1) < 1e-3);
    assert.ok(draws.length <= 1);
    return draws[0] && { x: draws[0].world[12], height: draws[0].world[5] * 2, bottom: draws[0].world[13] - draws[0].world[5] };
};
frame();
const standing = walker();
assert.ok(standing && Math.abs(standing.height - 1.7) < 1e-3 && Math.abs(standing.x - 4.3) < 0.02, `The walker stands beside the beam (${JSON.stringify(standing)}).`);
key("H");
for (let i = 0; i < 120; i++) frame();
const crouched = walker();
// Default crouching height of a 0.3 by 1.7 m capsule: 0.6 + 1.1 x 0.4 = 1.04 m, under the beam's 1.375 m underside.
assert.ok(Math.abs(crouched.height - 1.04) < 1e-3 && Math.abs(crouched.x - 3) < 0.02, `The walker crouches under the beam (${JSON.stringify(crouched)}).`);
assert.ok(Math.abs(crouched.bottom) < 1e-3, "Crouching keeps the feet on the ground.");
key("H");
for (let i = 0; i < 20; i++) frame();
assert.ok(Math.abs(walker().height - 1.04) < 1e-3 && walker().x < 3.8, "Still under the beam, TryStand fails every frame.");
for (let i = 0; i < 120; i++) frame();
const stood = walker();
assert.ok(Math.abs(stood.height - 1.7) < 1e-3 && Math.abs(stood.x - 4.3) < 0.02, `Clear of the beam, the walker stands (${JSON.stringify(stood)}).`);
key("H");
frame();
assert.equal(walker(), undefined, "Destroying the controller hides the walker.");

// J replaces the Robot's animator from script: held at 0.55 s, then once at triple speed, then none, then the component's.
const palette = () => submissions.find(draw => draw.joints.length === 32)?.joints;
key("J");
const held = palette();
for (let i = 0; i < 10; i++) frame();
assert.deepEqual(palette(), held, "A paused animator holds its pose.");
key("J");
const once = palette();
assert.notDeepEqual(once, held, "The new animator starts the clip again.");
frame();
assert.notDeepEqual(palette(), once, "It plays.");
for (let i = 0; i < 50; i++) frame();
const last = palette();
frame();
assert.deepEqual(palette(), last, "Without looping it stops on the last key, 2.2 s into the clip at triple speed.");
assert.notDeepEqual(last, held, "The last key bends the arm the other way.");
key("J");
assert.equal(palette(), undefined, "Without an animator the robot draws its bind pose, unskinned.");
frame();
key("J");
const restored = palette();
frame();
assert.ok(restored && palette() && JSON.stringify(palette()) !== JSON.stringify(restored), "An animator from the component loops the wave again.");

// S exports the robot from script, and the page downloads it: a binary glTF with the skin and the clip.
key("S");
const exported = downloads.get("robot.glb");
assert.equal(exported?.toString("latin1", 0, 4), "glTF");
assert.equal(exported.readUInt32LE(8), exported.length);
const exportedJson = JSON.parse(exported.toString("utf8", 20, 20 + exported.readUInt32LE(12)));
assert.deepEqual([exportedJson.skins.length, exportedJson.animations.length], [1, 1]);

// V drives the Video panel's player from script: pause and seek, double speed with its texture on the HUD, a second
// player opened from script on the sphere, then that player removed.
const screen = submissions.find(draw => draw.video)?.video;
assert.ok(screen, "The Video component plays on the panel.");
const clip = videos.get(screen);
assert.deepEqual([clip.playing, clip.loop, clip.volume], [true, true, 0], "The component's settings reach the element.");
key("V");
assert.deepEqual([clip.playing, clip.time], [false, 1.5], "App.GetVideo's player pauses and seeks.");
frame();
frame();
assert.equal(clip.time, 1.5, "A paused player holds its frame.");
key("V");
assert.deepEqual([clip.playing, clip.rate], [true, 2]);
frame();
assert.ok(clip.time > 1.5, "It plays at double speed.");
const hudFrame = canvasImages.find(id => id !== scriptSpark);
assert.equal(textures.get(hudFrame), true, "Canvas2D draws the player's sRGB VideoTexture.");
key("V");
frame();
assert.equal(videos.size, 2, "App.Videos.Open adds an element.");
const sphereVideo = submissions.find(draw => draw.video && draw.video !== screen)?.video;
assert.ok(sphereVideo, "BindMaterial plays the script's player on the sphere.");
assert.deepEqual([videos.get(sphereVideo).playing, videos.get(sphereVideo).loop], [true, true]);
key("V");
frame();
assert.equal(videos.size, 1, "App.Videos.Remove closes the element.");
assert.equal(submissions.filter(draw => draw.video).length, 1, "The sphere draws its own material again.");
assert.equal(clip.rate, 1);

// X shows the hidden Ribbon with a mesh App.CreateMesh made, which the script waves every frame, and a tower built from
// an editable copy of the cube's mesh with the cube's material; the next press rebuilds the ribbon's collider, the third
// hides the ribbon and removes the tower, and a fourth shows both again from the same meshes.
const meshesBefore = new Set(meshes.keys());
key("X");
const scriptMeshes = [...meshes.keys()].filter(id => !meshesBefore.has(id));
assert.equal(scriptMeshes.length, 2, "The ribbon and the tower each upload once.");
const ribbonMesh = scriptMeshes.find(id => meshes.get(id) === 25 * 9 * 76);
const towerMesh = scriptMeshes.find(id => meshes.get(id) === 24 * 76);
assert.ok(ribbonMesh && towerMesh, "The uploads hold the 25 x 9 ribbon grid and the copy of the 24-vertex cube.");
const ribbonDraw = () => submissions.find(draw => draw.mesh === ribbonMesh);
const towerDraw = () => submissions.find(draw => draw.mesh === towerMesh);
assert.ok(ribbonDraw()?.albedo && textures.get(ribbonDraw().albedo) === true, "The ribbon keeps the Checker material of its key.");
assert.deepEqual(towerDraw()?.color.map(value => value.toFixed(2)), ["0.16", "0.60", "0.77", "1.00"],
    "The tower draws with the cube's Mesh Renderer material, the built-in default.");
assert.equal(meshUpdates.get(towerMesh), undefined, "The tower's edits before its first draw need no second upload.");
for (let i = 0; i < 3; i++) frame();
assert.equal(meshUpdates.get(ribbonMesh), 3, "The waving ribbon uploads once a frame.");
assert.equal(meshUpdates.get(towerMesh), undefined);
const ribbonWorld = ribbonDraw().world;
assert.deepEqual(ribbonWorld.slice(12, 15).map(value => value.toFixed(2)), ["2.40", "0.90", "2.40"]);
key("X");
assert.ok(ribbonDraw(), "Rebuilding the collider keeps the ribbon drawn.");
frame();
key("X");
assert.ok(!ribbonDraw() && !towerDraw(), "The ribbon hides and the tower goes.");
const updatesWhileHidden = meshUpdates.get(ribbonMesh);
frame();
assert.equal(meshUpdates.get(ribbonMesh), updatesWhileHidden, "A hidden mesh the script leaves alone uploads nothing.");
key("X");
assert.ok(ribbonDraw() && towerDraw(), "Both come back from the same meshes.");
assert.equal(meshes.size, meshesBefore.size + 2);

// I adds a trail from script that it feeds a figure eight every frame: an alpha strip drawn white, then wider and longer
// with checker.png repeating every half meter, then removed.
key("I");
assert.equal(trails.batches.length, 1, "One frame in, the script's trail has a single sample.");
frame();
frame();
const streak = () => trails.batches.find(batch => !batch.additive);
assert.ok(streak(), "The script's trail reaches the scene pass as an alpha strip before the additive comet.");
assert.equal(trails.batches.at(-1).additive, true);
assert.equal(textures.get(streak().texture), false, "Without a texture the ribbon samples linear white.");
const thinWidth = () => Math.hypot(...trails.vertex(streak().first + streak().count - 1).position
    .map((value, i) => value - trails.vertex(streak().first + streak().count - 2).position[i]));
assert.ok(Math.abs(thinWidth() - 0.18) < 1e-3, "The newest section is the script's width.");
for (let i = 0; i < 10; i++) frame();
const streakVertices = streak().count;
frame();
assert.ok(streak().count >= streakVertices, "The trail grows as the script moves its point.");
key("I");
assert.equal(textures.get(streak().texture), true, "The script's checker.png is sampled as sRGB colour.");
assert.ok(Math.abs(thinWidth() - 0.45) < 1e-3, "Width changes reach the ribbon at once.");
for (let i = 0; i < 60; i++) frame();
{
    // V counts meters back from the newest end at two repeats per meter, so the image repeats along the trail.
    let length = 0;
    for (let i = streak().first + 2; i < streak().first + streak().count; i += 2) {
        const [a, b] = [trails.vertex(i - 2).position, trails.vertex(i).position];
        const [c, d] = [trails.vertex(i - 1).position, trails.vertex(i + 1).position];
        length += Math.hypot(...a.map((value, k) => (value + c[k] - b[k] - d[k]) / 2));
    }
    const oldest = trails.vertex(streak().first).uv[1];
    assert.ok(length > 1 && Math.abs(oldest - length / 0.5) < 0.05 * oldest, `V ${oldest} over ${length} m.`);
}
key("I");
assert.equal(trails.batches.length, 1, "Removing the trail from Scene.Trails stops drawing it.");

// Y spawns six impacts through App.Decals and repaints the Paint mark through App.GetDecal, then recolours the mark's
// component, then hides every decal with Scene.DecalsEnabled, then restores the mark.
{
    const paints = () => decalList.filter(decal => decal.maps[3] === 0);
    const imageLayers = decalImageLayers.length;
    key("Y");
    assert.equal(paints().length, 7, "Six impacts join the authored decal.");
    const impacts = paints().filter(decal => decal.tint[1].toFixed(2) === "0.80");
    assert.equal(impacts.length, 6);
    assert.ok(impacts.every(decal => decal.maps[0] === impacts[0].maps[0] && decal.maps[1] === -1), "The impacts share the spark image.");
    const mark = paints().find(decal => decal.tint[1].toFixed(2) === "0.55");
    assert.ok(mark.maps[0] === impacts[0].maps[0] && mark.maps[1] >= 32, "The script's textures replace the mark's maps.");
    assert.equal(decalImageLayers.length, imageLayers + 2, "The spark and the loaded normal map each upload once.");
    assert.ok(decalList.indexOf(mark) < decalList.indexOf(impacts[0]), "Impacts, with the higher sort order, apply last.");
    frame();
    key("Y");
    assert.ok(paints().some(decal => decal.tint[2] === 1 && decal.tint[1].toFixed(2) === "0.55" && decal.maps[0] >= 0 && decal.tint[0] === 0.25),
        "A component edit reaches the decal the next frame.");
    frame();
    key("Y");
    assert.equal(decalList.length, 0, "Scene.DecalsEnabled hides them all.");
    frame();
    key("Y");
    assert.equal(paints().length, 1, "Clearing the pool leaves the restored mark.");
    assert.deepEqual(paints()[0].maps.slice(0, 2), [0, 32]);
}

// Z adds a security camera: a view into a 320 x 180 ViewTexture, shown by a monitor material and on the HUD; then shrinks
// its output, raises its exposure and leaves the metal sphere's layer out; then removes it.
{
    assert.equal(viewDraws.length, 0, "Without target views only the main camera renders.");
    key("Z");
    const [view] = viewDraws;
    assert.equal(viewDraws.length, 1, "The script's view reaches the renderer.");
    assert.equal(viewTextures.get(view.texture), "320x180");
    assert.deepEqual(view.area, [0, 0, 320, 180]);
    assert.equal(view.mask, -1);
    // Its own eye and pixel size, no froxel fog, and the flag that marches the clouds in its sky.
    assert.deepEqual(view.frame.slice(48, 51).map(value => value.toFixed(2)), ["-3.60", "2.60", "3.20"]);
    assert.deepEqual(view.frame.slice(72, 75).map(value => value.toFixed(2)), ["320.00", "180.00", "0.10"]);
    assert.equal(view.frame[76], 0);
    assert.equal(view.frame[123], 1);
    assert.notDeepEqual(view.frame.slice(0, 16), frameValues.slice(0, 16), "The view has its own projection.");
    const monitor = submissions.find(item => item.emission === view.texture);
    assert.ok(monitor, "App.CreateViewMaterial draws the view as the monitor's emission.");
    assert.deepEqual(monitor.color, [0, 0, 0, 1]);
    assert.ok(canvasImages.includes(view.texture), "Canvas2D.DrawImage draws the view texture.");
    frame();
    assert.equal(viewDraws.length, 1, "The view renders every frame.");
    key("Z");
    const [small] = viewDraws;
    assert.equal(viewTextures.get(small.texture), "96x54", "A resize gives the view a texture of the new size.");
    assert.ok(!textures.has(view.texture), "The old size is released.");
    assert.equal(small.mask, 1);
    assert.equal(small.post[3], 3, "The view's exposure reaches its tone mapping.");
    assert.ok(submissions.some(item => item.mask === 2), "The metal sphere moves to layer 2.");
    assert.ok(submissions.some(item => item.emission === small.texture), "The monitor follows the resize.");
    frame();
    key("Z");
    assert.equal(viewDraws.length, 0, "Removing the view from Scene.Views stops it.");
    frame();
    assert.ok(!textures.has(small.texture), "Disposing the view texture releases it.");
    assert.ok(!submissions.some(item => item.mask === 2));
}

// 2 shows the GUI panel, a tree of Widget components the scene hides: App.GetWidget gives the script the panel, which
// it frosts with Panel.BackgroundBlur, the button whose clicks it counts and the stack, where it adds an image bound to
// the video board's player. The mouse and wheel reach the GUI, and a click on the panel does not pick the scene.
{
    assert.equal(canvasBackdrop, undefined, "The GUI panel starts hidden.");
    const vertices = canvasVertices;
    key("Number2");
    frame();
    // The frost station (U) left the scene's backdrop radius set, so the script keeps it.
    assert.ok(canvasBackdrop?.radius > 0, "Panel.BackgroundBlur reaches the overlay pass.");
    const [x, y] = canvasBackdrop.position;
    assert.ok(Math.abs(x - (800 - 16 - 300)) < 1e-3 && Math.abs(y - 16) < 1e-3, `The panel hugs the top right (${x}, ${y}).`);
    assert.ok(canvasVertices > vertices + 60, "The widgets' boxes and text reach the overlay pass.");
    const mask = canvasImages.find(id => textureSizes.get(id) === "34x34");
    assert.equal(textures.get(mask), false, "Rounded boxes sample the linear rounded mask.");
    assert.ok(canvasImages.some(id => videoTextures.has(id)), "VideoPlayer.BindImage shows the board's video in the GUI image.");
    // The panel is 300 wide at the right edge; its stack holds the title (Title style), the slider and the button.
    // A click on the button's row counts in the title and leaves the scene's surfaces as they were.
    const emissive = submissions.map(draw => draw.emissive);
    const shown = canvasVertices;
    let clickedAt;
    for (let row = 40; row < 300 && clickedAt === undefined; row += 4) {
        player.MousePosition(800 - 16 - 150, row);
        player.MouseButton(0, true);
        frame();
        player.MouseButton(0, false);
        frame();
        if (canvasVertices > shown) clickedAt = row;
    }
    assert.ok(clickedAt !== undefined, "A click on the button adds the click count to the title.");
    assert.deepEqual(submissions.map(draw => draw.emissive), emissive, "Clicks on the GUI do not pick the scene.");
    player.MouseWheel(-1);
    player.TypeText("x");
    frame();
    key("Number2");
    frame();
    assert.equal(canvasBackdrop, undefined, "The next press hides the panel.");
    assert.ok(!canvasImages.some(id => videoTextures.has(id)), "Hiding the node hides its widgets.");
    player.ResetInput();
}

// The action on 3 shows pixel art in 2D: an orthographic main camera, two textures sampled as pixel art and Neutral tone mapping.
{
    const drawn = new Set(submissions.map(draw => draw.albedo));
    const [perspectiveFar, aces, exposure] = [frameValues[75], postUniforms[7], postUniforms[3]];
    assert.equal(perspectiveFar, 0);
    assert.equal(aces, 0);
    key("Number3");
    frame();
    assert.ok(frameValues[75] > 0, "The frame carries the far plane of the orthographic camera.");
    assert.equal(postUniforms[7], 1, "PostProcessing.ToneMapping reaches the tone mapping pass.");
    assert.equal(postUniforms[3], 1);
    const added = [...new Set(submissions.map(draw => draw.albedo))].filter(id => !drawn.has(id));
    assert.equal(added.length, 3, "The bay draws the painted sprite, the loaded image and the striped strip.");
    const plain = added.filter(id => !textureSamplers.has(id));
    assert.equal(plain.length, 1, "A script texture made without sampling keeps the default sampler, which repeats.");
    for (const id of added.filter(id => !plain.includes(id))) {
        assert.equal(textureSamplers.get(id), "point clamp-to-edge");
        assert.equal(textureMips.get(id), false, "TextureSampling.PixelArt uploads no mip levels.");
    }
    frame();
    key("Number3");
    frame();
    assert.equal(frameValues[75], 0);
    assert.equal(postUniforms[7], 0);
    assert.equal(postUniforms[3], exposure);
}

// 4 adds a nine-sliced panel, two discs and a sprite rig from one sheet the script cut, then lights the panel and swaps the image of the rig, then removes them.
{
    assert.equal(spriteDraws, undefined);
    key("Number4");
    assert.deepEqual(spriteDraws.batches.map(batch => [batch.skin, batch.count]), [[false, 11], [true, 24]], "Sprites that share a texture draw in one call, and a rig in another.");
    assert.equal(textureSamplers.get(spriteDraws.batches[0].texture), "point clamp-to-edge");
    assert.deepEqual(spriteDraws.instance(0).uv, [0.5, 1, 0.625, 0.75], "The panel's lower left corner comes first.");
    assert.ok(Math.abs(spriteDraws.instance(4).width - 2.15) < 1e-5, "The centre stretches between the borders.");
    assert.deepEqual([spriteDraws.instance(9).width, spriteDraws.instance(10).width], [0.5, -0.5], "FlipX mirrors the width.");
    const bones = spriteDraws.skin;
    frame();
    assert.notDeepEqual(spriteDraws.skin, bones, "The clip of the rig turns its bones.");
    key("Number4");
    assert.deepEqual(spriteDraws.batches.map(batch => [batch.lit, batch.count]), [[true, 9], [false, 2], [false, 6]], "A lit sprite draws on its own, and the rig shows its other image.");
    frame();
    key("Number4");
    frame();
    assert.equal(spriteDraws, undefined, "Removing the nodes stops drawing their sprites.");
}

// 5 opens a 2D level: a sprite animator, a pixel-perfect camera that follows it and parallax, drawn at art resolution.
{
    const size = () => frameValues.slice(72, 74);
    const eye = () => frameValues[48];
    assert.deepEqual(picture, [0, 0, 0, 0, 0], "Without a 2D camera the scene draws at the canvas's size.");
    key("Number5");
    frame();
    assert.deepEqual(picture, [160, 120, 0, 0, 5], "The picture is drawn small and enlarged five times.");
    assert.deepEqual(size(), [160, 120]);
    // Backdrop, nine pillars less those off the screen, floor and runner share the sheet.
    assert.equal(spriteDraws.batches.length, 1);
    const last = () => spriteDraws.instance(spriteDraws.batches.reduce((sum, batch) => sum + batch.count, 0) - 1);
    const seen = new Set();
    const eyes = [];
    for (let step = 0; step < 60; step++) {
        frame();
        seen.add(last().uv[0].toFixed(3));
        eyes.push(eye());
    }
    assert.deepEqual([...seen].sort(), ["0.000", "0.200", "0.400", "0.600"], "The animator shows the four frames of the strip.");
    assert.ok(eyes.at(-1) > eyes[0] + 1, "The camera follows the runner.");
    assert.ok(eyes.every(x => Math.abs(x * 16 - Math.round(x * 16)) < 1e-3), "The view moves in steps of one art pixel.");
    for (let step = 0; step < 150; step++) frame();
    // Half the view is 5 units, in a level that ends at 12.
    assert.ok(eye() <= 7 + 1 / 16, "The view stays in the level.");
    key("Number5");
    frame();
    assert.deepEqual(picture, [0, 0, 0, 0, 0], "Without Upscale the scene draws at the canvas's size.");
    assert.deepEqual(size(), [800, 600]);
    key("Number5");
    frame();
    assert.equal(spriteDraws, undefined, "Removing the level stops drawing it.");
}

// 6 builds a tilemap two chunks wide with a second layer, digs the tile a ray hits, then removes the map.
{
    key("Number6");
    // The chunks of one layer come in no particular order.
    const layers = () => [...spriteDraws.batches.slice(0, 2).sort((a, b) => b.count - a.count), ...spriteDraws.batches.slice(2)];
    assert.deepEqual(layers().map(batch => batch.count), [64, 16, 1], "Each chunk of each layer is one draw, the front layer last.");
    const uploaded = nextSpriteChunk;
    const [dug, side, disc] = layers().map(batch => batch.chunk);
    frame();
    assert.equal(nextSpriteChunk, uploaded, "Tiles that do not change are not uploaded again.");
    key("Number6");
    assert.deepEqual(layers().map(batch => batch.count), [63, 16, 1], "The ray from above hits the tile and the script digs it.");
    assert.deepEqual(layers().slice(1).map(batch => batch.chunk), [side, disc], "Only the edited chunk uploads again.");
    assert.notEqual(layers()[0].chunk, dug);
    frame();
    key("Number6");
    frame();
    assert.equal(spriteDraws, undefined, "Removing the node stops drawing its tiles.");
}

// 7 simulates 2D physics: crates land on a static body and hear of it, a disc swings on its hinge, and a character walks to
// a wall. Then a thrown disc knocks the crates over.
{
    key("Number7");
    const all = () => Array.from({ length: spriteDraws.batches.reduce((sum, batch) => sum + batch.count, 0) }, (_, i) => spriteDraws.instance(i));
    // The nine pieces of each crate that turned green.
    const crates = () => all().filter(item => Math.abs(item.color[0] - 0.4) < 0.01);
    assert.equal(crates().length, 0, "The crates start in the air.");
    for (let step = 0; step < 90; step++) frame();
    assert.equal(crates().length, 4 * 9, "OnCollisionEnter reached the crates that landed.");
    const stack = crates().map(item => item.y);
    frame();
    assert.deepEqual(crates().map(item => item.y), stack, "The stack stands still.");
    key("Number7");
    for (let step = 0; step < 60; step++) frame();
    assert.notDeepEqual(crates().map(item => item.y), stack, "The thrown disc moved the stack.");
    key("Number7");
    frame();
    assert.equal(spriteDraws, undefined, "Removing the node removes its bodies and sprites.");
}

// 9 hangs a static wire and a simulated rope over a beam; the next press cuts the rope and the third removes them.
{
    const before = new Set(meshes.keys());
    key("Number9");
    const added = () => [...meshes.keys()].filter(id => !before.has(id));
    const drawn = () => submissions.filter(draw => added().includes(draw.mesh));
    assert.equal(drawn().length, 3, "The beam, the wire and the rope draw.");
    const moved = () => new Map(added().map(id => [id, meshUpdates.get(id) ?? 0]));
    const start = moved();
    for (let step = 0; step < 20; step++) frame();
    const busy = [...moved()].filter(([id, updates]) => updates > start.get(id));
    assert.equal(busy.length, 1, "Only the simulated rope uploads its tube.");
    assert.ok(busy[0][1] - start.get(busy[0][0]) >= 19, "It uploads once a frame.");
    key("Number9");
    frame();
    assert.equal(drawn().length, 4, "Cut makes two ropes of one.");
    key("Number9");
    frame();
    assert.equal(drawn().length, 0, "Removing the node removes its cables.");
    // Nothing owns the tubes, so the player frees them once nothing has drawn them for a second.
    for (let step = 0; step < 61; step++) frame();
    assert.ok(added().length <= 1, `Only the mesh of the beam may stay: ${added().length}`);
}

// 8 hangs a wall lit by 2D lights alone, with shadows from two discs; the next press sharpens them and lets the scene's
// lights in, and the third removes the wall.
{
    key("Number8");
    const light = type => spriteDraws.lights.find(item => item.type === type);
    assert.deepEqual(spriteDraws.lights.map(item => item.type).sort(), [0, 1, 2, 3, 4], "Every 2D light reaches the pass.");
    assert.equal(spriteDraws.only2D, true, "Scene.Rendering.SpriteLighting leaves the sprites to the 2D lights.");
    assert.ok(spriteDraws.shadowEdges > 0 && light(0).row >= 0, "The discs cast shadows from the outline of their pixels.");
    assert.equal(light(2).row, -1, "A global light has no shadows.");
    assert.ok(light(4).image >= 0, "A sprite light has its cookie among the light images.");
    assert.deepEqual(spriteDraws.batches.map(batch => [batch.lit, batch.additive]), [[true, false], [false, true], [true, false]]);
    assert.ok(Math.abs(light(0).softness - 0.15) < 1e-6);
    const before = light(0).x;
    frame();
    assert.notEqual(light(0).x, before, "A light a script moves moves in the next frame.");
    key("Number8");
    assert.deepEqual([light(0).softness, spriteDraws.only2D], [0, false], "The script's settings reach the lights.");
    frame();
    key("Number8");
    frame();
    assert.equal(spriteDraws, undefined, "Removing the node removes its lights.");
}

// 0 swings a tail of six discs on spring bones from a peg that moves a metre and stops; the ball beside it holds it off.
// The next press blows a wind at it, and the third removes it.
{
    key("Number0");
    const tail = () => Array.from({ length: spriteDraws.batches.reduce((sum, batch) => sum + batch.count, 0) }, (_, i) => spriteDraws.instance(i).center)
        .sort((a, b) => b[1] - a[1]);
    for (let step = 0; step < 20; step++) frame();
    let discs = tail();
    assert.equal(discs.length, 6);
    assert.ok(discs[0][0] - discs[5][0] > 0.1, "The end of the tail is late.");
    for (let step = 0; step < 240; step++) frame();
    discs = tail();
    assert.ok(Math.hypot(discs[0][0], discs[0][1] - 3) < 1e-4, "The first disc stays on the peg.");
    for (const [x, y] of discs) assert.ok(Math.hypot(x - 0.25, y - 2.2) > 0.29, "The tail rests outside the ball.");
    const rest = discs[5][0];
    frame();
    assert.ok(Math.abs(tail()[5][0] - rest) < 1e-4, "The tail comes to rest.");
    key("Number0");
    for (let step = 0; step < 120; step++) frame();
    assert.ok(tail()[5][0] < rest - 0.2, "The wind a script sets blows the tail.");
    key("Number0");
    frame();
    assert.equal(spriteDraws, undefined, "Removing the node removes its springs.");
}

// D fits hitboxes to the Robot, shoots at its arm and holds each pose for a quarter of a second; the next press undoes it.
{
    said.length = 0;
    key("D");
    assert.ok(said.some(line => line.includes("The shot hit the Robot's Arm")), `The ray finds the bone: ${said.join("; ")}`);
    const poses = () => {
        const seen = new Set();
        for (let step = 0; step < 60; step++) {
            frame();
            seen.add(JSON.stringify(palette()));
        }
        return seen.size;
    };
    const held = poses();
    assert.ok(held >= 4 && held <= 6, `Four poses a second, not ${held}.`);
    key("D");
    const free = poses();
    assert.ok(free > 50, `A pose every frame again, not ${free}.`);
}

// W crosses three panes of glass, the next press averages their layers and the third removes them.
{
    const blended = () => submissions.filter(item => item.blended).length;
    const before = blended();
    assert.equal(weighted, false, "Transparent meshes start sorted.");
    key("W");
    assert.deepEqual([blended() - before, weighted], [3, false], "The panes draw blended, in order.");
    frame();
    key("W");
    assert.deepEqual([blended() - before, weighted], [3, true], "Scene.Rendering.Transparency reaches the renderer.");
    frame();
    key("W");
    frame();
    assert.deepEqual([blended() - before, weighted], [0, false]);
}

// The comma steps from High to Ultra and on to Low, whose settings reach the picture, the shadow map, the fog grid and the post pass.
{
    const size = () => frameValues.slice(72, 74);
    assert.deepEqual([detail, picture], [[1024, 160, 90], [0, 0, 0, 0, 0]], "High draws the scene as authored.");
    key("Comma");
    assert.deepEqual([detail, picture], [[1536, 160, 90], [0, 0, 0, 0, 0]], "Ultra sharpens the shadows.");
    frame();
    key("Comma");
    assert.deepEqual([detail, picture], [[512, 80, 45], [600, 450, 0, 0, 0]], "Low draws less and stretches it over the canvas.");
    assert.deepEqual(size(), [600, 450]);
    frame();
    key("Comma");
    assert.deepEqual(detail.slice(1), [160, 90], "Medium keeps the fog grid.");
    frame();
    key("Comma");
    assert.deepEqual([detail, size()], [[1024, 160, 90], [800, 600]]);
    frame();
}

while (frames < 2400) frame();
player.Unload();
assert.equal(waters.size, 0, "Unloading releases the water.");
assert.equal(frames, 2400);
assert.equal(meshes.size, 0);
assert.equal(textures.size, 0);
assert.equal(spriteChunks.size, 0, "Unloading releases the tilemap chunks.");
assert.equal(videos.size, 0);
assert.equal(playedAudio, 1);

const settings = JSON.parse(manifest);
// On a phone: fullscreen with the first tap, the preset's sharpness, and the on-screen stick beside the notch.
player.Device(true, true, true);
player.Load(pack, JSON.stringify({ ...settings, additive: ["Accent"] }), font, false);
frame(0);
assert.deepEqual([windowRequests.at(-1).fullscreen, windowRequests.at(-1).maxPixelRatio], [true, 1.5]);
player.SafeArea(60, 0, 60, 20);
frame();
const phoneEye = () => { frame(); return frameValues.slice(48, 51); };
const phoneView = () => { frame(); return frameValues.slice(0, 16); };
const rested = phoneEye();
// One finger on the stick, 16 units in from the notch and 72 up from the home bar, and one that looks around beside it.
player.Touch(1, 0, 146, 438);
frame();
player.Touch(1, 1, 146, 380);
assert.notDeepEqual(phoneEye(), rested, "The stick walks.");
player.Touch(1, 2, 146, 380);
frame();
const arrived = [phoneEye(), phoneView()];
assert.deepEqual(phoneEye(), arrived[0]);
player.Touch(2, 0, 420, 200);
frame();
player.Touch(2, 1, 460, 190);
frame();
player.Touch(2, 2, 460, 190);
assert.notDeepEqual(phoneView(), arrived[1], "A drag stands for the mouse in an action with the role Look.");
assert.deepEqual(phoneEye(), arrived[0]);
// A pad works beside the fingers, and is gone when it leaves.
player.GamepadConnected(0, "Test pad", true);
player.GamepadState(0, 0, 1, 0, 0, 0, 0, 0);
frame();
assert.notDeepEqual(phoneEye(), arrived[0], "The left stick walks as the finger does.");
player.GamepadDisconnected(0);
frame();
assert.deepEqual(phoneEye(), phoneEye());
player.Suspend();
player.Device(false, false, false);
assert.equal(meshes.size, baseMeshes + 2);
assert.equal(voices.size, 1);
player.Unload();
assert.equal(meshes.size, 0);
assert.equal(voices.size, 0);
assert.equal(sounds.size, 0);

const assemblies = (await readFile(new URL("_framework/assemblies.txt", site), "utf8")).trim().split(/\r?\n/);
const startup = ["index.html", "vultured.js", "vultured-runtime.js", "webgpu.js", "media.js", "storage.js", "window.js", "input.js", "page.js", "mesh.wgsl", "game.pack.json", "player.json",
    "Inter-Regular.ttf",
    ...["assemblies.txt", "dotnet.js", "dotnet.native.js", "dotnet.runtime.js", "vultured.wasm", ...assemblies]
        .map(file => `_framework/${file}`)];
if (compression === "--precompressed") {
    let transfer = 0;
    for (const file of startup) {
        const response = await fetch(new URL(file, base), { method: "HEAD", headers: { "Accept-Encoding": "br" } });
        assert.equal(response.status, 200, file);
        assert.equal(response.headers.get("content-encoding"), "br", file);
        transfer += Number(response.headers.get("content-length"));
    }
    // The parts are gzip already and travel as they are.
    transfer += index.parts.reduce((sum, part) => sum + part.size, 0);
    console.log(`Vultured Web: ${transfer} bytes at startup over Brotli (${startup.length + index.parts.length} requests).`);
}
assert.ok(particleCalls > 700, "Particles reach the GPU every frame.");
assert.ok(trailCalls > 700, "Trails reach the GPU every frame.");
console.log(`Vultured Web: ${frames - 1} WASM frames plus an additive startup. Input, skinned palette, scene lifecycle, media, device reset and HTTP passed. First simulated frame: ${firstFrameMilliseconds.toFixed(1)} ms.`);

/** The mixer's graph over a stub of Web Audio: what scripts do before the first click must still sound after it. */
async function checkAudioGraph() {
    const { createAudio } = await import(new URL("audio.js", site));
    const saved = [globalThis.AudioContext, globalThis.Audio];
    const started = [];
    const param = value => ({ value, setTargetAtTime(next) { this.value = next; }, setValueAtTime(next) { this.value = next; }, linearRampToValueAtTime(next) { this.value = next; }, cancelScheduledValues() { } });
    const node = extra => new Proxy({
        outputs: new Set(),
        connect(target) { this.outputs.add(target); return target; },
        disconnect(target) { target ? this.outputs.delete(target) : this.outputs.clear(); },
        start() { started.push(this); }, stop() { }, ...extra,
    }, { get: (target, key, self) => key in target ? target[key] : target[key] = param(0) });
    const destination = node();
    globalThis.AudioContext = class {
        currentTime = 0; sampleRate = 48000; destination = destination; listener = node();
        resume() { return Promise.resolve(); }
        createBuffer(channels, length, rate) { return { duration: length / rate, getChannelData: () => new Float32Array(length) }; }
        createMediaElementSource(element) { started.push(element); return node(); }
        constructor() { for (const kind of ["Gain", "BiquadFilter", "Convolver", "ChannelSplitter", "Analyser", "BufferSource", "DynamicsCompressor", "Panner"]) this[`create${kind}`] = () => node(); }
    };
    globalThis.Audio = class { currentTime = 0; addEventListener() { } play() { return Promise.resolve(); } pause() { } };
    try {
        let enabled = 0;
        const audio = createAudio(() => enabled++);
        const { imports } = audio;
        const bus = (name, parent) => imports.updateBus(name, parent, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0);
        const reaches = (from, seen = new Set()) => from === destination || [...from.outputs ?? []].some(next => !seen.has(next) && reaches(next, seen.add(next)));
        bus("Master", "");
        bus("SFX", "Master");
        bus("Group", "Master");
        bus("SFX", "Group");
        imports.addSound(1, 1, 48000, new Uint8Array(96000));
        imports.createVoice(1, 1, false);
        imports.updateVoice(1, "SFX", 1, 1, true, 0, 0, false, 0, 0, 0);
        imports.playVoice(1);
        await audio.enable();
        assert.equal(enabled, 1);
        assert.equal(started.length, 1);
        assert(reaches(started[0]), "a bus moved under a newer one before the first click is silent");

        // A label that shows the position each frame must not undo a seek made while the music is paused.
        imports.addFile(2, "theme.ogg", new Uint8Array(8));
        imports.createVoice(2, 2, true);
        imports.updateVoice(2, "Group", 1, 1, true, 0, 0, false, 0, 0, 0);
        imports.playVoice(2);
        const element = started[1];
        imports.pauseVoice(2);
        imports.seekVoice(2, 30);
        assert.equal(imports.voicePosition(2), 30);
        imports.playVoice(2);
        assert.equal(element.currentTime, 30);
        assert.equal(imports.voicePosition(2), 30);
    } finally { [globalThis.AudioContext, globalThis.Audio] = saved; }
}

/** A captured frame over a stub of the device, which gets its own functions back afterwards. */
async function checkFrames() {
    const { createFrameCapture } = await import(new URL("frames.js", site));
    const calls = [];
    const pass = () => Object.fromEntries(["setPipeline", "draw", "drawIndexed", "dispatchWorkgroups", "end"].map(name => [name, (...args) => calls.push([name, ...args])]));
    class Device { createCommandEncoder() { return { beginRenderPass: pass, beginComputePass: pass }; } }
    const device = new Device();
    const frames = createFrameCapture(device);
    const record = () => {
        const encoder = device.createCommandEncoder({});
        const fog = encoder.beginComputePass({ label: "Fog" });
        fog.setPipeline({ label: "fog" });
        fog.dispatchWorkgroups(4, 4);
        const scene = encoder.beginRenderPass({ label: "Scene" });
        scene.setPipeline({ label: "mesh" });
        scene.drawIndexed(36, 3);
        scene.setPipeline({ label: "trail", strip: true });
        scene.draw(6);
        scene.end();
    };
    record();
    const plain = calls.splice(0);
    frames.finishFrame();
    assert.equal(frames.takeFrame(), "");
    frames.captureFrame();
    record();
    frames.finishFrame();
    assert.deepEqual(calls, plain, "a captured frame draws what every frame draws");
    assert(!Object.hasOwn(device, "createCommandEncoder"));
    assert.deepEqual(JSON.parse(frames.takeFrame()), [
        { name: "Fog", draws: [{ kind: "Dispatch", pipeline: "fog", instances: 1, triangles: 0, indirect: false }] },
        { name: "Scene", draws: [
            { kind: "Draw", pipeline: "mesh", instances: 3, triangles: 36, indirect: false },
            { kind: "Draw", pipeline: "trail", instances: 1, triangles: 4, indirect: false },
        ] },
    ]);
    assert.equal(frames.takeFrame(), "");
}

/** Clips and pictures over stubs of MediaRecorder and the canvas: their files, their pace and the last seconds. */
async function checkCaptures() {
    const { createCaptures, chooseVideo, duePlace } = await import(new URL("captures.js", site));
    const { fitInside } = await import(new URL("webgpu.js", site));
    assert.deepEqual(fitInside(1920, 1080, 960, 540), [0, 0, 960, 540]);
    assert.deepEqual(fitInside(1920, 1080, 1000, 1000), [0, 218, 1000, 563]);
    assert.match(chooseVideo("Auto", type => type.includes("mp4")), /^video\/mp4/);
    assert.match(chooseVideo("Auto", type => type.includes("webm")), /^video\/webm/);
    assert.throws(() => chooseVideo("Mp4", type => type.includes("webm")), /does not record Mp4/);
    assert.throws(() => chooseVideo("Images", () => true), /image sequences/);
    // A game at 60 Hz gives every second frame to a clip of 30, beginning half a frame early.
    let last = -1;
    const taken = Array.from({ length: 60 }, (_, frame) => {
        const place = duePlace(frame / 60, 30, last);
        if (place !== undefined) last = place;
        return place !== undefined;
    });
    assert.equal(taken.filter(Boolean).length, 31);
    assert(taken.every((due, frame) => frame < 2 || due !== taken[frame - 1]), "a clip of half the rate takes neighbouring frames");

    const saved = [globalThis.document, globalThis.MediaRecorder, performance.now];
    const files = [], answers = [];
    let now = 0, sounds = 0;
    const track = () => ({ stop() { } });
    globalThis.document = { createElement: kind => kind === "a" ? { click() { files.push(this.download); } }
        : { captureStream: () => ({ addTrack() { sounds++; }, getVideoTracks: () => [track()] }), toBlob(done, type) { done(new Blob(["png"], { type })); } } };
    globalThis.MediaRecorder = class extends EventTarget {
        static isTypeSupported = type => type.startsWith("video/webm");
        state = "recording";
        start() { }
        stop() {
            this.state = "inactive";
            this.ondataavailable?.({ data: new Blob(["video"]) });
            this.onstop?.();
            this.dispatchEvent(new Event("stop"));
        }
    };
    performance.now = () => now;
    try {
        const captures = createCaptures({ listen: () => ({ track: track(), stop() { sounds--; } }) }, (...result) => answers.push(result), () => 8192);
        const { imports, taps } = captures;
        const frame = () => { for (const tap of [...taps]) if (tap.due()) tap.drawn(); };
        imports.capturePicture(1, 640, 360, true, "shot");
        frame();
        assert.deepEqual([files, answers.pop(), taps.length], [["shot.png"], [1, "shot.png", 3, 0, 0, ""], 0]);

        assert.match(imports.recordClip(2, 640, 360, 30, 1e6, true, true, "Auto", 0), /^video\/webm/);
        assert.equal(sounds, 1);
        for (; now < 1000; now += 1000 / 60) frame();
        const count = imports.clipFrames(2);
        assert(Math.abs(count - 30) <= 1, `${count} frames in a second of 30`);
        imports.saveClip(2, "clip");
        assert.equal(files.pop(), "clip.webm");
        assert.deepEqual([answers.at(-1)[0], answers.pop()[4], taps.length, sounds], [2, count, 0, 0]);
        assert.match(imports.recordClip(3, 640, 360, 30, 1e6, false, true, "Mp4", 0), /^!.*Mp4/);

        // The last seconds go on after each save, and stop without a file.
        imports.recordClip(4, 640, 360, 30, 1e6, false, false, "WebM", 5);
        now += 100; frame();
        imports.saveClip(4, "last");
        now += 100; frame();
        imports.saveClip(4, "last (2)");
        assert.deepEqual(files.splice(1), ["last.webm", "last (2).webm"]);
        imports.cancelClip(4);
        assert.deepEqual([taps.length, files.length], [0, 1]);
    } finally { [globalThis.document, globalThis.MediaRecorder, performance.now] = saved; }
}
