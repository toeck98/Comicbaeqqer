// Width fitting of the grouped toolbar (module web-explorer-editor, plan 08 section 8.1): reports how many group buttons fit next to the
// fixed parts ([data-cb-fixed]: direct buttons, selection indicator, format selector). Groups that were already measured keep their cached
// width after they moved into the "Mehr" menu (they are no longer rendered), so the result does not flip back and forth.
const MORE_WIDTH = 96;
const FALLBACK_GROUP_WIDTH = 120;
const GAP = 4;

export function attach(root, ref) {
    const widths = {};
    let last = -1;
    let frame = 0;

    const fit = () => {
        frame = 0;
        const keys = (root.dataset.cbGroups || "").split(",").filter(Boolean);
        root.querySelectorAll("[data-cb-group]").forEach(el => {
            if (el.offsetWidth > 0) {
                widths[el.dataset.cbGroup] = el.offsetWidth;
            }
        });

        let fixed = 0;
        root.querySelectorAll("[data-cb-fixed]").forEach(el => { fixed += el.offsetWidth + GAP; });
        const free = root.clientWidth - fixed;
        const sizes = keys.map(k => (widths[k] ?? FALLBACK_GROUP_WIDTH) + GAP);
        const total = sizes.reduce((a, b) => a + b, 0);

        let count = keys.length;
        if (total > free) {
            count = 0;
            let used = 0;
            for (const size of sizes) {
                if (used + size > free - MORE_WIDTH) {
                    break;
                }

                used += size;
                count++;
            }
        }

        if (count !== last) {
            last = count;
            ref.invokeMethodAsync("OnFitAsync", count);
        }
    };

    const schedule = () => {
        if (!frame) {
            frame = requestAnimationFrame(fit);
        }
    };

    const observer = new ResizeObserver(schedule);
    observer.observe(root);
    schedule();

    return {
        dispose() {
            observer.disconnect();
            if (frame) {
                cancelAnimationFrame(frame);
            }
        },
    };
}
