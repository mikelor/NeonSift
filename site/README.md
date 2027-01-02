# The NeonSift web page

One static page, published to <https://mikelor.github.io/NeonSift/> by
`.github/workflows/pages.yml` whenever this folder changes on `main`.

* No build step and no dependencies: `index.html`, `site.css` and the images in `assets`.
* It loads nothing from any other site (no fonts, scripts or analytics) and sets no
  cookies. Keep it that way; it is what the page says about itself.
* Colors, type and voice follow `docs/brand/STYLE_GUIDE.md`. The numbers come from
  section 5.2 of the design document, with the machine they were measured on.
* The release history is newest first, from `docs/release-notes`. A release gets its date and
  the link to its notes once it is published.
* Links are relative, because the page lives under `/NeonSift/`, not at the root.
* `assets/icon.png` is the app icon (`docs/brand/neonsift-icon.svg`) as the app build
  renders it, with rounded corners. The tab icon is the small mark: `favicon.svg` is a copy
  of `docs/brand/neonsift-mark-small.svg`, and `favicon.png` is the same at 32 px for
  browsers that want a picture, written by `docs/brand/make-icons.py`. `banner.jpg` is
  `docs/brand/neonsift-social.jpg`. `photos-grid.jpg`, `map-web.jpg`
  and `map-tour.webp` are copies of the ones in `docs/images`: generated pictures, on a map
  that is © OpenStreetMap contributors, which has to be said beside them. The tour is fetched
  and plays only when its button is pressed.
* The pictures under the search box are drawn in `index.html` itself (the `<defs>` at the
  top of the body), so they are nobody's photographs and nothing is fetched for them. The
  script at the bottom types the examples and re-sorts the pictures to match; with reduced
  motion it does nothing and the page shows "dog on a beach" with its four beach dogs first.

To look at it locally: `python -m http.server 5599 --directory site`, then open
<http://localhost:5599>.
