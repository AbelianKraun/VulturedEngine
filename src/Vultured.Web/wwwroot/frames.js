/**
 * Writes down one frame for App.CaptureFrame: every pass that the device's encoders record and its draws. The device's own
 * functions are only replaced while a frame is captured, so other frames cost nothing.
 */
export function createFrameCapture(device) {
    let passes;
    let result = "";

    const triangles = (pipeline, count) => pipeline?.strip ? Math.max(0, count - 2) : Math.floor(count / 3);

    /** Hears of each call of the pass and lets it through. */
    function listen(pass, label, compute) {
        const entry = { name: label || (compute ? "Compute" : "Unnamed pass"), draws: [] };
        passes.push(entry);
        let pipeline;
        const before = (name, note) => {
            const own = pass[name];
            pass[name] = (...args) => {
                note(...args);
                return own.apply(pass, args);
            };
        };
        const add = (kind, count, instances, indirect = false) => entry.draws.push({
            kind, pipeline: pipeline?.label ?? "", instances, triangles: indirect ? 0 : triangles(pipeline, count) * instances, indirect,
        });
        before("setPipeline", value => { pipeline = value; });
        if (compute) {
            before("dispatchWorkgroups", () => add("Dispatch", 0, 1));
            before("dispatchWorkgroupsIndirect", () => add("Dispatch", 0, 1, true));
        } else {
            before("draw", (count, instances = 1) => add("Draw", count, instances));
            before("drawIndexed", (count, instances = 1) => add("Draw", count, instances));
            before("drawIndirect", () => add("Draw", 0, 1, true));
            before("drawIndexedIndirect", () => add("Draw", 0, 1, true));
        }
        return pass;
    }

    return {
        /** Captures from here to the end of the frame. */
        captureFrame() {
            if (passes) return;
            passes = [];
            // An own property hides the function of the prototype until it is deleted.
            const create = device.createCommandEncoder;
            device.createCommandEncoder = descriptor => {
                const encoder = create.call(device, descriptor);
                const { beginRenderPass, beginComputePass } = encoder;
                encoder.beginRenderPass = value => listen(beginRenderPass.call(encoder, value), value.label, false);
                encoder.beginComputePass = value => listen(beginComputePass.call(encoder, value), value?.label, true);
                return encoder;
            };
        },
        /** Runs after the frame is submitted. */
        finishFrame() {
            if (!passes) return;
            delete device.createCommandEncoder;
            result = JSON.stringify(passes);
            passes = undefined;
        },
        /** The captured frame as JSON, once; empty when there is none. */
        takeFrame() {
            const taken = result;
            result = "";
            return taken;
        },
    };
}
