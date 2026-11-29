# Design system – IVRTOP / Ahavat Israel

Source: `src/IVRTOP.Dialer.DesignSystem/Themes/*.xaml` (merged via `Generic.xaml`).

## Brand
- Original logo files: `windows/assets/brand/` (`logo-on-white.png`, `logo-on-gradient.png`, `sparkle-mark.png`, `monitor-mark.png`, `monitor-on-gradient.png`).
- App icon / tiles / tray: **the sparkle mark** (two stars), resized only by `scripts/generate-assets.ps1`. Tray state = the mark + a small status dot (connected/connecting/disconnected/incoming/active/DND/missed).
- Do not redraw, recolour or change the lettering of the logo.

## Colours (sampled from the logo)
| Token | Hex | Use |
|---|---|---|
| BrandTeal | `#10B2B4` | Gradient start, accents (not body text on white: 2.6:1) |
| BrandTealDeep | `#0B8A8C` | Teal fills with white text |
| BrandOcean | `#0A78A6` | **System accent (light)**: buttons, selection, focus |
| BrandIndigo | `#5762A8` | Gradient middle |
| BrandMagenta | `#A1418F` | Gradient end, "missed" tray state |
| Accent (dark theme) | `#3FB8D9` | System accent in dark mode (contrast on dark backgrounds) |
| CallGreen | `#0E9F6E` | Call / answer |
| HangupRed | `#D92D3A` | Hang up / decline / destructive |
| Status online / connecting / offline / error | `#10B26A` / `#EAB308` / `#8C8C8C` / `#DC2626` | Status dots |

`BrandGradientBrush` (diagonal, as in the logo) is used sparingly: the setup screen background (10% opacity) and the strip on the incoming-call popup.
Light, Dark and **HighContrast** theme dictionaries are defined; in high contrast the system colours win.

## Typography
- `Segoe UI Variable Text/Display` with a `Segoe UI` fallback, which has full Hebrew coverage.
- Phone numbers: `NumberFontFamily` (Display) and `DisplayNumberTextStyle`, always `FlowDirection=LeftToRight`.
- `LtrTextStyle` for any number, IP, domain or SIP URI inside RTL text.

## Shape and spacing
4px grid (`SpaceXS…SpaceXXL`), cards 12px, pills fully rounded, dial-pad keys round 76px (compact: 58px). Touch target ≥ 44px.

## Materials
Mica on the main window (Windows 11), Desktop Acrylic as fallback and on the compact window and popup. Windows 10 without Mica falls back to a solid theme background.

## Motion
`NavigationThemeTransition`/`SlideNavigationTransitionInfo` between pages, `EntranceThemeTransition` for the call panel, `PopupThemeTransition` for the caller's picture.
No looping animations at idle (saves CPU).

## Accessibility
- Every icon-only button has `AutomationProperties.Name` + a tooltip (in the resw).
- Dial-pad keys have names such as "5, J K L, י כ ל". Live regions for call state and connection status.
- Full keyboard support: number field with Enter/Esc/Backspace, Ctrl+V normalised paste, global hotkeys.
- Contrast meets WCAG AA. Colour is never the only signal (status also has text).
