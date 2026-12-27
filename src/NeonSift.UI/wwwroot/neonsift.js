// The little the grid needs from the browser that Blazor cannot give it: how wide it is,
// and moving keyboard focus between photos. Nothing here talks to the network.

export function observeWidth(element, dotnet) {
    let last = -1;
    const report = () => {
        const width = element.clientWidth;
        if (width > 0 && width !== last) {
            last = width;
            dotnet.invokeMethodAsync("OnWidthChanged", width);
        }
    };
    const observer = new ResizeObserver(report);
    observer.observe(element);
    report();
    return { dispose: () => observer.disconnect() };
}

// Focus the photo at a catalog position, if it is on the page. Returns whether it was.
export function focusCell(element, index) {
    const cell = element.querySelector(`[data-index="${index}"]`);
    if (!cell) {
        return false;
    }
    cell.focus({ preventScroll: false });
    return true;
}

// Scroll so a given row is in view; used when the keyboard moves past what is rendered.
export function scrollToRow(element, row, rowHeight) {
    const top = element.getBoundingClientRect().top + window.scrollY + row * rowHeight;
    window.scrollTo({ top: Math.max(0, top - window.innerHeight / 3) });
}
