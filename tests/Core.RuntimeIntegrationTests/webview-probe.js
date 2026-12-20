(async function runtimeWebViewProbe() {
    try {
        const assert = (value, message) => { if (!value) throw new Error(message); };
        assert((await window.__alekGameEnsure("Fixture", "real_world")).ok, "ensure");
        assert((await window.__alekGameWrite("Fixture", "map", { value: 42 })).ok, "save");
        const read = await window.__alekGameRead("Fixture", "map");
        assert(read.ok && read.data.value === 42, "read");
        assert((await window.__alekReadText("../outside.txt")).error === "invalid_path", "sandbox");
        await window.__alekWriteJson("ready.json", { ok: true, checks: ["sqlite", "sandbox"] });
        for (let i = 0; i < 1000; i++) {
            if ((await window.__alekReadText("stop.txt")).ok) {
                window.__alekWriteText("tail.txt", "drained before exit");
                window.__alekAPI("app.exit", {});
                return;
            }
            await new Promise(resolve => setTimeout(resolve, 100));
        }
        throw new Error("No stop signal");
    } catch (error) {
        await window.__alekWriteJson("ready.json", { ok: false, error: String(error.stack || error) });
        window.__alekAPI("app.exit", {});
    }
})();
