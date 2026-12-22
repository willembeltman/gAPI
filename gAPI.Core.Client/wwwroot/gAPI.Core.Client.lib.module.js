let installed = false;
let checking = false;

function install() {
    if (installed) return;
    installed = true;

    const resume = async () => {
        if (document.visibilityState !== "visible" || checking) return;
        checking = true;
        try {
            await DotNet.invokeMethodAsync("gAPI.Core.Client", "OnBrowserResumed");
        } catch {
            // The runtime may be shutting down during navigation.
        } finally {
            checking = false;
        }
    };

    document.addEventListener("visibilitychange", resume);
    window.addEventListener("pageshow", resume);
    window.addEventListener("online", resume);
    window.addEventListener("pagehide", () => {
        try {
            // Synchronous interop is best effort during page unloading in WASM.
            DotNet.invokeMethod("gAPI.Core.Client", "OnBrowserPageHidden");
        } catch { }
    });
}

export function afterStarted() { install(); }
export function afterWebAssemblyStarted() { install(); }
