// Cursor helpers for the {x} variable menu of the bulk editor.

function find(id) {
    const element = document.getElementById(id);
    if (!element) {
        return null;
    }

    // MudTextField puts the id on the wrapper in some versions: use the inner input/textarea then.
    if (element.tagName === 'INPUT' || element.tagName === 'TEXTAREA') {
        return element;
    }

    return element.querySelector('input, textarea');
}

/** Returns [selectionStart, selectionEnd] or [-1, -1] when the element is unknown. */
export function getSelection(id) {
    const element = find(id);
    if (!element || element.selectionStart == null) {
        return [-1, -1];
    }

    return [element.selectionStart, element.selectionEnd];
}

/** Focuses the element and puts the cursor at the position. */
export function setCaret(id, position) {
    const element = find(id);
    if (!element) {
        return;
    }

    element.focus();
    element.setSelectionRange(position, position);
}
