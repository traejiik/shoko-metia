# Metia identity

Metia is the display name. The repository slug is `shoko-metia`. The name comes from Re:Zero's Metia, magic artifacts such as the Conversation Mirror, which lets two people talk across a distance. The symbol is that idea: the **Speaking Mirror**, a round mirror drawn as a speech bubble, with a mirror shine.

This replaces the earlier pendant symbol (v1). The v1 kit is preserved in `kit-originals/v1-pendant/`.

## Artwork

| Placement | File | Size |
| --- | --- | --- |
| README | metia-banner.svg | 838 × 240 Midnight banner, the sibling layout: the unchanged stacked lockup embedded as an image in a centred 240 × 240 area |
| Catalog listing | metia-catalog.svg | 1600 × 900, horizontal lockup at 66% of the width |
| Stacked promotional card | metia-card.svg or metia-card.png | 1600 × 900 |
| Square brand artwork | metia-logo.svg or metia-logo.png | 1024 × 1024, stacked lockup with 60 px padding |
| App tile or optional Discord avatar | metia-icon.svg or generated/metia-icon.png | 256-unit master, symbol at 80% on a Midnight tile, 512 px raster |
| Transparent lockups | metia-horizontal.svg, metia-stacked.svg (360 × 360, with the family padding) | Colour |
| Individual elements | metia-symbol.svg, metia-symbol-small.svg, metia-wordmark.svg | Transparent |
| Dark header | metia-symbol-white.svg | White |

The Metia avatar is an optional branding asset. The intended default webhook avatar is the Shoko logo.

## Construction

- **Ring:** the same as Task Timeline's ring, with outer radius 104 and inner radius 80 on the 256 grid (a 24-unit rim), centred at (128, 120).
- **Tail:** it leaves the ring along its tangent between 106° and 142° and sweeps concave to a softly rounded tip at the lower left. Being off-axis, it reads as a speech bubble rather than a map pin.
- **Shine:** two round-capped streaks at 45° in the upper left of the glass, both 18 units wide. They say "glass" and replace v1's four-point sparkle.
- **Small cut** (`metia-symbol-small.svg`): a 32-unit rim (radius 106 and 74), one bolder 26-unit streak and a wider tail.
- **Wordmark:** "Metia" in Nunito Black (weight 1000), the family typeface, converted to shapes, with 1.5 units of tracking on a 100-unit cap height. No font needs installing.
  - The M is Metia's signature letter: two arches that echo the ring, drawn at Nunito Black's weight (30-unit stems, arches thinning to 23 at the top). Every other letter is stock Nunito.
  - Nunito is under the SIL Open Font License 1.1; the notice is in `OFL-Nunito.txt`.

`metia-stacked.svg` carries the same built-in padding as AniDōki's and Task Timeline's stacked logos: the artwork fills about 67% of the square's height. So in any fixed square, such as the README banners, it appears at the same size as its siblings. The card and square logo place the logo with their own padding.

All masters are filled paths only: no live text, rasters, masks, filters or strokes.
- `metia-wordmark.svg` is set with the shared logo kit's `wordmark.py`, with the arched M from its `signatures/metia-m.py`.
- Every other master is built from it by `generated/metia_kit.py` (`python3 metia_kit.py OUTDIR`, with `metia-wordmark.svg` already in OUTDIR).

## Colour

| Role | HEX | RGB |
| --- | --- | --- |
| Indigo, at the tail end of the rim gradient | #4935F4 | 73, 53, 244 |
| Sky, at the top-right end of the rim gradient, and the lettering | #909FFD | 144, 159, 253 |
| Mist, the shine | #C5C9FF | 197, 201, 255 |
| Midnight tile | #121726 | 18, 23, 38 |

The colours and their roles follow the family logo kit: a one-word name is lettered in Sky. The rim gradient runs from the lower left (tail) to the upper right, the same direction as Task Timeline's. In the favicon, the shine takes the rim gradient instead of Mist, so it stays visible on light browser tabs.

## Usage

- Use the colour artwork on Midnight. Use the black lockups on pale surfaces and the white ones on dark or single-colour applications.
- Keep one rim thickness of clear space outside the visible artwork: 24 units on the 256-unit grid.
- Use the full symbol from 48 px up and the small cut below 48 px, down to 16 px.
- Use the horizontal lockup from 180 px wide and the stacked lockup from 100 px wide. Scale proportionally.
- Don't recolour parts, move the tail, replace the shine with a sparkle, or add effects.

## Verification and limits

- **Rendered and inspected:** colour, black and white versions, the size ladder from 16 to 256 px, the 16, 32 and 48 px pixel test, a squint test, and a shelf test next to the AniDōki and Task Timeline symbols. Details are in `generated/brand-preview.html` and `generated/family-proof.png`.
- **SVG audit:** the only warning is the intentional rim gradient. The symbol fills about 68% of its bounding box, in line with its siblings (70–76%).
- **Not covered:** checked on screen only, not in print. This is not a trademark clearance.
- **Re:Zero:** the name is a fan reference, and the artwork draws only on the idea of the Conversation Mirror. It does not copy any official design.

## Kit layout

- **Root:** the editable SVG masters and the primary PNGs.
- **`generated/`:** monochrome lockups, raster icons, favicons, the web manifest, the QA sheet, the presentation (`brand-presentation.html`), the family proof and the generator. Keep the web manifest beside its PNGs when copying it.
- **`kit-originals/`:** the v1 pendant kit and its explorations, plus `speaking-mirror-family-proof.png`, the approved three-plugin proof.
- **`explorations/round-2/`:** the three round-2 concepts.

Digital RGB is the reference colour space.
