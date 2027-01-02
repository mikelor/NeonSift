// The map in the browser. Leaflet (./leaflet, shipped with the app) moves it and lays out its pictures; which photos
// are on it, and what choosing one does, is worked out in .NET (Pages/Map.razor). Everything asked for here is
// asked of the page's own host: the map's server is never in this file.
import "./leaflet/leaflet.js";

const L = window.L;
const edge = 85.0511287798066;

// Each request for a picture of the map has its own number, over all maps of this page: see "numbered" below.
let numbers = 0;

// A map that nobody sees asks for nothing: not for what came into view meanwhile, nor because it was turned on.
// Leaflet has no option for that, so its own step that asks for what is missing in view is passed over.
const Pictures = L.TileLayer.extend({
    _update(center) {
        if (this.options.seen()) {
            L.TileLayer.prototype._update.call(this, center);
        }
    },
    // What is on its way is given up when nobody sees the map any longer, and asked for again when somebody does.
    look() {
        if (!this._map) {
            return;
        }
        if (this.options.seen()) {
            this._update();
            return;
        }
        for (const key of Object.keys(this._tiles)) {
            if (!this._tiles[key].loaded || this._tiles[key].el.neonsiftAsked) {
                this._removeTile(key);
            }
        }
    }
});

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

    // Markers are drawn some way past the edges, for dragging. Those are not for Tab or a screen reader, and
    // neither could bring them into view: the map does not scroll.
    const reach = () => {
        const size = map.getSize(), half = 30;
        for (const { made, marker } of shown.values()) {
            const at = map.latLngToContainerPoint(marker.getLatLng());
            const out = at.x <= -half || at.y <= -half || at.x >= size.x + half || at.y >= size.y + half;
            if (out && made === document.activeElement) {
                host.focus({ preventScroll: true });
            }
            made.inert = out;
        }
    };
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
            reach();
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
    const seen = () => !document.hidden && !covered;
    const look = () => pictures?.look();
    document.addEventListener("visibilitychange", look);

    // Where the page has to say itself that it no longer wants a picture: the numbers of those it left.
    let left = [];
    const leave = (tile) => {
        if (!tile.neonsiftNumber || !tile.neonsiftAsked) {
            return;
        }
        if (left.push(tile.neonsiftNumber) === 1) {
            queueMicrotask(() => {
                tell("OnPicturesLeft", left);
                left = [];
            });
        }
    };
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
            if (seen()) {
                for (const tile of [...failed]) {
                    tile.neonsiftAsked = true;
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
    const setPictures = (address, maxZoom, numbered) => {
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
        // Nothing is fetched ahead, nor for a zoom that is only passed through. One that is out of view is let go of at
        // once (keepBuffer), so that it is neither waited for nor asked for again.
        pictures = new Pictures(numbered ? address + "?{number}" : address,
            { maxZoom, updateWhenZooming: false, updateWhenIdle: true, keepBuffer: 0, alt: "", seen, number: () => ++numbers });
        pictures.on("tileloadstart", e => {
            e.tile.neonsiftUrl = e.tile.getAttribute("src");
            e.tile.neonsiftNumber = numbered ? Number(e.tile.neonsiftUrl.split("?")[1]) : 0;
            e.tile.neonsiftAsked = true;
        });
        pictures.on("tileerror", e => {
            e.tile.neonsiftAsked = false;
            failed.add(e.tile);
            say();
            if (!timer) {
                again();
            }
        });
        pictures.on("tileload", e => {
            pause = 5000;
            e.tile.neonsiftAsked = false;
            settled(e.tile);
        });
        pictures.on("tileunload tileabort", e => {
            leave(e.tile);
            e.tile.neonsiftAsked = false;
            settled(e.tile);
        });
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
        if (ready) {
            reach();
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
        const made = photos.map(([x, y, label, address, blank, more], index) => {
            const thread = document.createElementNS(drawing, "line");
            thread.setAttribute("x2", x);
            thread.setAttribute("y2", y);
            threads.append(thread);
            const photo = button("ns-map-marker", label, () => more ? tell("OnWebMore") : tell("OnWebPhoto", index));
            photo.style.left = `${x}px`;
            photo.style.top = `${y}px`;
            picture(photo, address, blank);
            if (more) {
                photo.classList.add("ns-map-many");
                const number = document.createElement("span");
                number.className = "ns-map-count";
                number.textContent = more;
                photo.append(number);
            }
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
        closeWeb: () => {
            const had = web?.photos.includes(document.activeElement);
            closeWeb();
            if (had) {
                host.focus({ preventScroll: true });     // else nothing has it, and Esc is not heard
            }
        },
        look: (latitude, longitude, zoom) => {
            const first = !ready;
            ready = true;
            map.setView([latitude, longitude], zoom, { animate: !first && !still });
            if (first) {
                hold();
                // To the north and south edges of the world, and around it as often as anybody likes.
                map.setMaxBounds([[-edge, -36000], [edge, 36000]]);
                report();
            }
            // Later ones are reported when the map has come to rest there. On the way it is still at the old place, and
            // a group that is being brought into view would be taken for one that has left it.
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
        cover: (is) => {
            covered = is;
            look();
        },
        focusGroup: (key) => (shown.get(key)?.made ?? host).focus({ preventScroll: true }),
        focusWeb: (index) => (web?.photos[Math.min(index, web.photos.length - 1)] ?? host).focus({ preventScroll: true }),
        dispose: () => {
            gone = true;
            clearTimeout(timer);
            observer.disconnect();
            document.removeEventListener("visibilitychange", look);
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
