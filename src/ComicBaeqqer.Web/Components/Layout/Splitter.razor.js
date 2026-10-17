// Pointer driven splitter (module web-explorer-editor, plan 08 section 8.5).
// During a drag only the CSS custom property on the nearest [data-cb-layout] element changes; the final value is reported once.
const STEP = 16;

const clamp = (v, min, max) => Math.min(Math.max(v, min), max);

export function attach(element, dotNetRef, options) {
    const { variable, min, max, horizontal, invert } = options;
    const fallback = options.default;
    const target = () => element.closest("[data-cb-layout]") || document.documentElement;

    let startPos = 0;
    let startValue = 0;
    let dragging = false;
    let current = 0;

    const currentValue = () => {
        const attr = parseFloat(element.getAttribute("data-value"));
        if (Number.isFinite(attr)) {
            return attr;
        }

        const css = parseFloat(getComputedStyle(target()).getPropertyValue(variable));
        return Number.isFinite(css) ? css : fallback;
    };

    const apply = (value) => {
        current = clamp(Math.round(value), min, max);
        target().style.setProperty(variable, current + "px");
        element.setAttribute("aria-valuenow", String(current));
        return current;
    };

    const commit = (value) => dotNetRef.invokeMethodAsync("OnCommit", value);

    const onDown = (e) => {
        if (e.button !== undefined && e.button !== 0) {
            return;
        }

        dragging = true;
        startPos = horizontal ? e.clientY : e.clientX;
        startValue = currentValue();
        current = startValue;
        element.setPointerCapture(e.pointerId);
        element.classList.add("cb-splitter-active");
        document.body.classList.add("cb-resizing");
        e.preventDefault();
    };

    const onMove = (e) => {
        if (!dragging) {
            return;
        }

        const delta = (horizontal ? e.clientY : e.clientX) - startPos;
        apply(startValue + (invert ? -delta : delta));
    };

    const end = (e, cancelled) => {
        if (!dragging) {
            return;
        }

        dragging = false;
        element.classList.remove("cb-splitter-active");
        document.body.classList.remove("cb-resizing");
        try {
            element.releasePointerCapture(e.pointerId);
        } catch {
            // capture already released
        }

        if (cancelled) {
            apply(startValue);
            return;
        }

        if (current !== startValue) {
            commit(current);
        }
    };

    const onUp = (e) => end(e, false);
    const onCancel = (e) => end(e, true);

    const onDouble = () => {
        commit(apply(fallback));
    };

    const onKey = (e) => {
        const grow = horizontal ? "ArrowDown" : "ArrowRight";
        const shrink = horizontal ? "ArrowUp" : "ArrowLeft";
        let next = null;
        if (e.key === grow) {
            next = currentValue() + (invert ? -STEP : STEP);
        } else if (e.key === shrink) {
            next = currentValue() + (invert ? STEP : -STEP);
        } else if (e.key === "Home") {
            next = min;
        } else if (e.key === "End") {
            next = max;
        } else if (e.key === "Enter") {
            next = fallback;
        }

        if (next === null) {
            return;
        }

        e.preventDefault();
        element.setAttribute("data-value", String(apply(next)));
        commit(current);
    };

    element.addEventListener("pointerdown", onDown);
    element.addEventListener("pointermove", onMove);
    element.addEventListener("pointerup", onUp);
    element.addEventListener("pointercancel", onCancel);
    element.addEventListener("dblclick", onDouble);
    element.addEventListener("keydown", onKey);

    return {
        dispose() {
            element.removeEventListener("pointerdown", onDown);
            element.removeEventListener("pointermove", onMove);
            element.removeEventListener("pointerup", onUp);
            element.removeEventListener("pointercancel", onCancel);
            element.removeEventListener("dblclick", onDouble);
            element.removeEventListener("keydown", onKey);
            document.body.classList.remove("cb-resizing");
        },
    };
}
