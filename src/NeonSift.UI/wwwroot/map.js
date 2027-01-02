// The map in the browser. Leaflet (./leaflet, shipped with the app) moves it and lays out its pictures; which photos
// are on it, and what choosing one does, is worked out in .NET (Pages/Map.razor). Everything asked for here is
// asked of the page's own host: the map's server is never in this file.
import "./leaflet/leaflet.js";

const L = window.L;
const edge = 85.0511287798066;

export function create(host, dotnet) {
    const still = window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    const map = L.map(host, {
        attributionControl: false,      // the page shows the credit, always, as the license asks
        zoomControl: false,
        maxBoundsViscosity: 1,
        zoomAnimation: !still,
        fadeAnimation: !still,
        markerZoomAnimation: !still,
        inertia: !still,
        worldCopyJump: false
    });
    L.control.zoom({ position: "bottomright" }).addTo(map);

    // The page can be gone before the browser has heard of it.
    const tell = (name, ...args) => { dotnet.invokeMethodAsync(name, ...args).catch(() => { }); };

    const shown = new Map();
    let pictures = null, web = null, ring = null, ready = false, gone = false, covered = false;

    // ---- What is in view -----------------------------------------------------------------

    // No farther out than the world fills the map from top to bottom.
    const hold = () => map.setMinZoom(Math.min(map.getMaxZoom(), Math.max(0, Math.ceil(Math.log2(Math.max(1, map.getSize().y) / 256) - 1e-9))));
    let reporting = false;
    const report = () => {
        if (!ready || reporting) {
            return;
        }
        reporting = true;
        queueMicrotask(() => {
            reporting = false;
            if (gone) {
                return;
            }
            const middle = map.getCenter(), size = map.getSize();
            tell("OnMoved", middle.lat, middle.lng, map.getZoom(), size.x, size.y);
        });
    };
    map.on("moveend resize", report);
    map.on("click", () => tell("OnMapClick"));
    const onKey = (event) => {
        if (event.key === "Escape") {
            tell("OnEscape");
        }
    };
    host.addEventListener("keydown", onKey);
    const observer = new ResizeObserver(() => {
        if (ready && host.clientWidth > 0 && host.clientHeight > 0) {
            map.invalidateSize({ animate: false });
            hold();
        }
    });
    observer.observe(host);

    // ---- The map's pictures --------------------------------------------------------------

    // One that did not come is asked for again while it is in view, less and less often. Leaflet itself never does.
    const failed = new Set();       // not by address: the same picture can be in view twice, in two copies of the world
    let pause = 5000, timer = 0, missing = false;
    const say = () => {
        const now = failed.size > 0;
        if (now !== missing) {
            missing = now;
            tell("OnPictures", missing);
        }
    };
    const again = () => {
        clearTimeout(timer);
        timer = 0;
        if (gone || failed.size === 0) {
            pause = 5000;
            return;
        }
        timer = setTimeout(() => {
            timer = 0;
            // Only a map that somebody sees asks.
            if (!document.hidden && !covered) {
                for (const tile of [...failed]) {
                    tile.src = tile.neonsiftUrl;
                }
                pause = Math.min(60000, pause * 2);
            }
            again();
        }, pause);
    };
    const settled = (tile) => {
        failed.delete(tile);
        say();
    };
    const setPictures = (address, maxZoom) => {
        map.setMaxZoom(maxZoom);
        pictures?.remove();
        pictures = null;
        failed.clear();
        clearTimeout(timer);
        timer = 0;
        pause = 5000;
        say();
        if (!address) {
            return;
        }
        // Nothing is fetched ahead, nor for a zoom that is only passed through.
        pictures = L.tileLayer(address, { maxZoom, updateWhenZooming: false, updateWhenIdle: true, keepBuffer: 1, alt: "" });
        pictures.on("tileloadstart", e => { e.tile.neonsiftUrl = e.tile.getAttribute("src"); });
        pictures.on("tileerror", e => {
            failed.add(e.tile);
            say();
            if (!timer) {
                again();
            }
        });
        pictures.on("tileload", e => {
            pause = 5000;
            settled(e.tile);
        });
        pictures.on("tileunload tileabort", e => settled(e.tile));
        pictures.addTo(map);
    };

    // ---- What is on it -------------------------------------------------------------------

    // Real buttons, so that a keyboard and a screen reader have them as any other. Text goes in as text.
    const button = (className, name, act) => {
        const made = document.createElement("button");
        made.type = "button";
        made.className = className;
        made.title = name;
        made.setAttribute("aria-label", name);
        // Letting go after dragging the map by a photo is not choosing the photo.
        made.addEventListener("click", event => {
            event.stopPropagation();
            if (event.detail !== 0 && map.dragging.moved()) {
                return;
            }
            act(event.detail === 0);
        });
        made.addEventListener("dblclick", event => event.stopPropagation());
        return made;
    };
    const picture = (into, address, name) => {
        let inside = into.firstElementChild;
        if (!inside || (address ? inside.tagName !== "IMG" : inside.tagName === "IMG")) {
            inside?.remove();
            inside = document.createElement(address ? "img" : "span");
            inside.className = address ? "" : "ns-blank";
            inside.draggable = false;
            into.prepend(inside);
        }
        if (!address) {
            inside.textContent = name ?? "";
        } else if (inside.getAttribute("src") !== address) {
            inside.alt = "";
            inside.decoding = "async";
            inside.src = address;
        }
    };
    const place = (latitude, longitude, element, above) => L.marker([latitude, longitude], {
        interactive: false,
        keyboard: false,
        zIndexOffset: above,
        icon: L.divIcon({ className: "ns-map-place", iconSize: [0, 0], html: element })
    }).addTo(map);

    const setGroups = (changed, removed) => {
        for (const key of removed) {
            shown.get(key)?.marker.remove();
            shown.delete(key);
        }
        for (const [key, id, turn, latitude, longitude, count, name, address] of changed) {
            let one = shown.get(key);
            if (!one) {
                const made = button("ns-map-marker", name, byKeyboard => tell("OnGroup", id, turn, byKeyboard));
                one = { made, marker: place(latitude, longitude, made, 0) };
                shown.set(key, one);
            } else {
                one.marker.setLatLng([latitude, longitude]);
            }
            one.made.title = name;
            one.made.setAttribute("aria-label", name);
            one.made.classList.toggle("ns-map-many", count !== "");
            picture(one.made, address, "");
            let number = one.made.querySelector(".ns-map-count");
            if (count === "") {
                number?.remove();
            } else {
                if (!number) {
                    number = document.createElement("span");
                    number.className = "ns-map-count";
                    one.made.append(number);
                }
                number.textContent = count;
            }
        }
    };

    const closeWeb = () => {
        web?.marker.remove();
        web = null;
        host.classList.remove("ns-map-web-open");
    };
    const openWeb = (latitude, longitude, name, photos, focus) => {
        const had = web ? web.photos.indexOf(document.activeElement) : -1;
        closeWeb();
        const whole = document.createElement("div");
        whole.className = "ns-map-web";
        whole.setAttribute("role", "group");
        whole.setAttribute("aria-label", name);
        const drawing = "http://www.w3.org/2000/svg";
        const threads = document.createElementNS(drawing, "svg");
        threads.setAttribute("aria-hidden", "true");
        whole.append(threads);
        const made = photos.map(([x, y, label, address, blank], index) => {
            const thread = document.createElementNS(drawing, "line");
            thread.setAttribute("x2", x);
            thread.setAttribute("y2", y);
            threads.append(thread);
            const photo = button("ns-map-marker", label, () => tell("OnWebPhoto", index));
            photo.style.left = `${x}px`;
            photo.style.top = `${y}px`;
            picture(photo, address, blank);
            whole.append(photo);
            return photo;
        });
        web = { marker: place(latitude, longitude, whole, 1000000), photos: made };
        host.classList.add("ns-map-web-open");
        if (had >= 0 || focus) {
            made[Math.max(0, Math.min(had, made.length - 1))]?.focus({ preventScroll: true });
        }
    };

    return {
        size: () => [host.clientWidth, host.clientHeight],
        pictures: setPictures,
        groups: setGroups,
        openWeb,
        closeWeb,
        look: (latitude, longitude, zoom) => {
            const first = !ready;
            ready = true;
            map.setView([latitude, longitude], zoom, { animate: !first && !still });
            if (first) {
                hold();
                // To the north and south edges of the world, and around it as often as anybody likes.
                map.setMaxBounds([[-edge, -36000], [edge, 36000]]);
            }
            report();
        },
        ring: (latitude, longitude) => {
            ring?.remove();
            ring = null;
            if (latitude != null) {
                const made = document.createElement("div");
                made.className = "ns-map-ring";
                ring = place(latitude, longitude, made, 2000000);
            }
        },
        cover: (is) => { covered = is; },
        focusGroup: (key) => (shown.get(key)?.made ?? host).focus({ preventScroll: true }),
        focusWeb: (index) => (web?.photos[index] ?? host).focus({ preventScroll: true }),
        dispose: () => {
            gone = true;
            clearTimeout(timer);
            observer.disconnect();
            host.removeEventListener("keydown", onKey);
            map.remove();
        }
    };
}

// Which photos of the strip are in view, so that only those and the ones beside them are made.
export function watchStrip(scroller, dotnet) {
    let last = "", waiting = 0;
    const report = () => {
        waiting = 0;
        const all = scroller.firstElementChild, count = Number(scroller.dataset.count);
        if (!all || !(count > 0) || all.offsetWidth === 0) {
            return;
        }
        const cell = all.offsetWidth / count;
        const first = Math.max(0, Math.floor(scroller.scrollLeft / cell));
        const end = Math.min(count, Math.ceil((scroller.scrollLeft + scroller.clientWidth) / cell));
        const now = `${first}-${end}-${count}`;
        if (now !== last) {
            last = now;
            dotnet.invokeMethodAsync("OnSeen", first, end).catch(() => { });
        }
    };
    const soon = () => { waiting ||= requestAnimationFrame(report); };
    // A mouse's wheel goes down and a strip goes sideways.
    const onWheel = (event) => {
        if (event.deltaX === 0 && !event.ctrlKey && !event.shiftKey) {
            scroller.scrollLeft += event.deltaY;
            event.preventDefault();
        }
    };
    const observer = new ResizeObserver(soon);
    observer.observe(scroller);
    scroller.addEventListener("scroll", soon, { passive: true });
    scroller.addEventListener("wheel", onWheel, { passive: false });
    soon();
    return {
        again: soon,
        focus: (index) => {
            const all = scroller.firstElementChild, cell = all.offsetWidth / Number(scroller.dataset.count);
            const left = index * cell;
            if (left < scroller.scrollLeft) {
                scroller.scrollLeft = left;
            } else if (left + cell > scroller.scrollLeft + scroller.clientWidth) {
                scroller.scrollLeft = left + cell - scroller.clientWidth;
            }
            all.querySelector(`[data-index="${index}"]`)?.focus({ preventScroll: true });
        },
        dispose: () => {
            cancelAnimationFrame(waiting);
            observer.disconnect();
            scroller.removeEventListener("scroll", soon);
            scroller.removeEventListener("wheel", onWheel);
        }
    };
}
