import { dotnet } from "./_framework/dotnet.js";

export async function fetchFile(path) {
    const url = new URL(path, import.meta.url);
    const response = await fetch(url);
    if (!response.ok) throw new Error(`${url.pathname}: HTTP ${response.status}`);
    return response;
}

export async function loadRuntime(imports) {
    const framework = new URL("./_framework/", import.meta.url);
    const resource = (name, file = name) => ({ name, resolvedUrl: new URL(file, framework).href });
    const files = await (await fetchFile("./_framework/assemblies.txt")).text();
    const assembly = files.trim().split(/\r?\n/).map(name => ({ ...resource(name), virtualPath: name }));
    const runtime = await dotnet.withConfig({
        mainAssemblyName: "Vultured.Web.dll",
        globalizationMode: "invariant",
        resources: {
            assembly,
            jsModuleNative: [resource("dotnet.native.js")],
            jsModuleRuntime: [resource("dotnet.runtime.js")],
            wasmNative: [resource("dotnet.native.wasm", "vultured.wasm")],
        },
    }).create();
    runtime.setModuleImports("vulturedWeb", imports);
    const exports = await runtime.getAssemblyExports("Vultured.Web.dll");
    return exports.Vultured.Web.BrowserPlayer;
}
