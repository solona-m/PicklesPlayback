# Settings tabs

The Settings window is split into five tabs, so each part is easy to find. Settings opens on Mods every time, by any
route: the cog, `/pickles config`, Dalamud's settings button, or an "Open settings" button. On a reopen, the tab used
last may show for one frame before Mods.

| Tab | Sections |
|---|---|
| Mods | Song mods, Dances & VFX, DJ mod updates |
| Playback | Song switch (autoplay delay), Filter compatible (with Energy either side) |
| Character | On Play, On Stop, Expression, Honorific title, Song title scroller |
| Advanced | Experimental (song swap, with the dances & VFX swap nested under it), PlayerSync reconnects |
| Help | Show the tour again, Save the last hour of logs |

## Rules

- **Explanations go behind a (?).** `Shiny.HelpMarker` draws a dim "(?)" after the control it explains, and the
  explanation shows on hover, also when the control is greyed out. When the (?) doesn't fit on the line, it moves to
  the next line. A section without a single control (Dances & VFX, DJ mod updates) passes its help to
  `Shiny.SectionHeading`. Keep each help text short: under 350 characters.
- **Status and warnings stay inline**, in their section, in their usual colour. They are never hidden behind a (?).
- **A new setting goes in one tab.** Draw its section from exactly one `Draw*Tab` method in `SettingsWindow.cs`. The
  tests in `SettingsTabsTests` check this.
- A slider's `IsItemDeactivatedAfterEdit` commit line stays right after the slider, before its (?). Otherwise the (?)
  becomes the last item and the commit never fires.
- `BeginTooltip` returns `void` in the Dalamud bindings this builds against, so `EndTooltip` pairs with it always. If a
  bindings update makes it return `bool`, guard the tooltip with `if (ImGui.BeginTooltip())`.

## Old paths

Older design docs name the sections from before the tabs:
- "Settings → Experimental" and "PlayerSync reconnects" are on the Advanced tab.
- "Settings > Honorific title", "Song title scroller", "On Play", "On Stop" and "Expression" are on the Character tab.
- "Song mods", "Dances & VFX" and "DJ mod updates" are on the Mods tab.
- "Song switch" and "Filter compatible" are on the Playback tab.
- "Show the tour again" and "Save logs" are on the Help tab.
