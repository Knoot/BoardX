# BoardX — UI icons 0.x

9 monochrome icons for the functional interface. White foreground and transparent background with rounded strokes. The original eight use a 32 × 32 SVG viewBox; External Link uses a 24 × 24 viewBox. Runtime PNG exports use 128 × 128 pixels. The preview uses a tinted palette for illustration only; source assets are white.

| File | Purpose |
| --- | --- |
| settings | Header settings (block 1) |
| external_link | Primary provider menu (0.26.4) |
| refresh | Manual refresh (block 14) |
| first | First page (block 13) |
| prev | Previous page (block 13) |
| next | Next page (block 13) |
| last | Last page (block 13) |
| star | BL/SS star difficulty (block 6) |
| replay | Replay action; future block 4 / existing row action if needed |

## Integration notes

- Use PNG as Unity Sprite / HMUI ImageView; use the SVG files as editable sources, not a runtime dependency.
- Embed only the chosen PNG resolution in the plugin. Keep the SVG and other export sizes as design sources outside the runtime payload.
- Preserve aspect ratio. Use bilinear filtering, clamp wrapping, no mipmaps for these small UI icons (verify at actual VR size). Avoid lossy texture compression where it harms edge quality.
- Tint via Unity Graphic.color or the equivalent HMUI API. Suggested normal #EEF2F6, active #45BCCB, secondary #8D99A8. Disabled state should follow the actual control state.
- Keep button hit areas independent of the icon rect. Decorative images must not capture raycasts.
- Do not interpret star as AccSaber Complexity; keep C / Complexity label for AS.
- Use the approved docs/assets/boardx-layout.png for positioning. These assets do not define a new layout, a final logo or the premium 1.0.0 style.
- No external artwork or fonts are embedded in the SVG/PNG icon files. Assets were authored for BoardX; use and modify them as part of the project.

The preview is not a game screenshot. Unity/HMUI rendering and readability in VR have not been tested.
