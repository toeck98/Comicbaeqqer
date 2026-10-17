// Resizable dialog with remembered size (module web-explorer-editor, plan 08 section 8.5).
// Finds the nearest .mud-dialog, applies the stored size (clamped to the viewport), makes it resizable and reports changes once the
// user stopped dragging.
const clamp = (v, min, max) => Math.min(Math.max(v, min), max);

export function attach(anchor, dotNetRef, options) {
    const dialog = anchor.closest(".mud-dialog");
    if (!dialog) {
        return { dispose() {} };
    }

    const { min, max } = options;
    const limitW = () => Math.max(min, Math.min(max, window.innerWidth - 16));
    const limitH = () => Math.max(min, Math.min(max, window.innerHeight - 16));

    dialog.style.resize = "both";
    dialog.style.overflow = "auto";
    dialog.style.maxWidth = "none";
    dialog.style.maxHeight = "calc(100vh - 16px)";

    let applied = null;
    if (options.width > 0 && options.height > 0) {
        const w = clamp(options.width, min, limitW());
        const h = clamp(options.height, min, limitH());
        dialog.style.width = w + "px";
        dialog.style.height = h + "px";
        applied = { w, h };
    }

    let timer = 0;
    let last = applied;
    let first = true;
    const observer = new ResizeObserver(() => {
        if (first) {
            first = false; // initial observation is not a user change
            if (!applied) {
                const r = dialog.getBoundingClientRect();
                last = { w: Math.round(r.width), h: Math.round(r.height) };
            }

            return;
        }

        window.clearTimeout(timer);
        timer = window.setTimeout(() => {
            const r = dialog.getBoundingClientRect();
            const w = Math.round(r.width);
            const h = Math.round(r.height);
            if (last && last.w === w && last.h === h) {
                return;
            }

            last = { w, h };
            dotNetRef.invokeMethodAsync("OnResized", w, h);
        }, 400);
    });
    observer.observe(dialog);

    return {
        dispose() {
            window.clearTimeout(timer);
            observer.disconnect();
        },
    };
}
