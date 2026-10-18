// Pointer driven splitter (module web-explorer-editor, plan 08 section 8.5).
// During a drag only the CSS custom property on the nearest [data-cb-layout] element changes; the final value is reported once.
// Overlay bars (options.overlayMargin set, plan 13 section 13.2) read their current upper limit from aria-valuemax (the server
// lowers it to the window width), cap it at the layout element's width minus the margin and swallow the click that ends a drag.
const STEP = 16;

const clamp = (v, min, max) => Math.min(Math.max(v, min), max);

export function attach(element, dotNetRef, options) {
    const { variable, min, max, horizontal, invert } = options;
    const fallback = options.default;
    const overlayMargin = Number.isFinite(options.overlayMargin) ? options.overlayMargin : null;
    const target = () => element.closest("[data-cb-layout]") || document.documentElement;

    // plain splitters keep their fixed limit; overlay bars follow the server value and the available width
    const upper = () => {
        if (overlayMargin === null) {
            return max;
        }

        const attr = parseFloat(element.getAttribute("aria-valuemax"));
        let limit = Number.isFinite(attr) ? attr : max;
        const width = target().clientWidth;
        if (width > 0) {
            limit = Math.min(limit, width - overlayMargin);
        }

        return Math.max(min, limit);
    };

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
        current = clamp(Math.round(value), min, upper());
        target().style.setProperty(variable, current + "px");
        element.setAttribute("aria-valuenow", String(current));
        return current;
    };

    const commit = (value) => dotNetRef.invokeMethodAsync("OnCommit", value);

    // the click following the pointerup of a drag must not reach the scrim behind an overlay
    let swallowTimer = 0;
    const swallow = (e) => {
        e.stopPropagation();
        e.preventDefault();
    };
    const swallowNextClick = () => {
        window.addEventListener("click", swallow, { capture: true, once: true });
        window.clearTimeout(swallowTimer);
        swallowTimer = window.setTimeout(() => window.removeEventListener("click", swallow, { capture: true }), 300);
    };

    const onDown = (e) => {
        if (e.button !== undefined && e.button !== 0) {
            return;
        }

        dragging = true;
        startPos = horizontal ? e.clientY : e.clientX;
        startValue = overlayMargin === null ? currentValue() : clamp(currentValue(), min, upper());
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

        if (overlayMargin !== null) {
            swallowNextClick();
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
            next = upper();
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
            window.clearTimeout(swallowTimer);
            window.removeEventListener("click", swallow, { capture: true });
        },
    };
}
