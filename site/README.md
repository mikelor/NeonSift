# The NeonSift web page

One static page, published to <https://mikelor.github.io/NeonSift/> by
`.github/workflows/pages.yml` whenever this folder changes on `main`.

* No build step and no dependencies: `index.html`, `site.css` and the images in `assets`.
* It loads nothing from any other site (no fonts, scripts or analytics) and sets no
  cookies. Keep it that way; it is what the page says about itself.
* Colours, type and voice follow `docs/brand/STYLE_GUIDE.md`. The numbers come from
  section 5.2 of the design document, with the machine they were measured on.
* Links are relative, because the page lives under `/NeonSift/`, not at the root.
* `assets/icon.png` and `favicon.png` are the app icon (`docs/brand/neonsift-icon.svg`) as the app build renders it, with rounded corners; `banner.jpg` is `docs/brand/neonsift-social.jpg`;
  `photos-grid.jpg` is the README's screenshot of generated pictures.

To look at it locally: `python -m http.server 5599 --directory site`, then open
<http://localhost:5599>.
