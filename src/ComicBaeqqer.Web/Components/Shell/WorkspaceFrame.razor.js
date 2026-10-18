// Viewport and Esc hooks of the workspace frame (module web-explorer-editor, plan 08 sections 8.4/8.5).
// Reports the window width (debounced) so the server can collapse the side columns on narrow windows without touching the stored
// layout, and tells the frame when Esc was pressed while an overlay is open.
export function attach(dotNetRef) {
    let timer = 0;
    // documentElement.clientWidth is the initial containing block: on phones window.innerWidth grows with content that overflows
    // (the wide grid before the narrow layout applies), so the narrow mode would never switch on (plan 13 section 13.3)
    const width = () => document.documentElement.clientWidth || window.innerWidth;
    const report = () => dotNetRef.invokeMethodAsync("OnViewportAsync", Math.round(width()));
    const onResize = () => {
        window.clearTimeout(timer);
        timer = window.setTimeout(report, 120);
    };

    const onKey = (e) => {
        if (e.key === "Escape" && !e.defaultPrevented && document.querySelector(".cb-workspace .cb-overlay")) {
            dotNetRef.invokeMethodAsync("OnEscapeAsync");
        }
    };

    window.addEventListener("resize", onResize);
    document.addEventListener("keydown", onKey);
    report();

    return {
        dispose() {
            window.clearTimeout(timer);
            window.removeEventListener("resize", onResize);
            document.removeEventListener("keydown", onKey);
        },
    };
}
