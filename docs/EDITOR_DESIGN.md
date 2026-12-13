# Vultured Editor visual system

Vultured Editor and the launcher share a Dear ImGui theme, fonts, controls and the Vultured mark. Projects save the selected palette in `.editor-preferences.json` and the dock layout in `.editor-layout.ini`.

## Colors

`EditorPalette` holds the thirteen roles. Use a role when you add a panel or a control.

| Role | Use |
| --- | --- |
| `Chrome` | App bars and dock background |
| `Canvas` | 3D view surface and alternating rows |
| `Dock` | Secondary buttons and headers |
| `Card` | Panels, dialogs, menus and the active tab |
| `Field` | Fields and disabled buttons |
| `Border` | Frames and dividers |
| `InputBorder` | Secondary button border and active field surface |
| `TabStrip` | Inactive tabs |
| `Hover` | Surface under the pointer |
| `Selected` | Selected rows and selected text |
| `Accent` | Tab indicator, focus and links |
| `AccentStrong` | Fill of primary actions |
| `Text` | Primary text |

The launcher and new projects use **Vultured**, with graphite surfaces, lime focus (`#d3fa71`) and dark text on the primary fill (`#c2ec65`). **Preferences** also offers Charcoal, Dark, Ocean, Forest, Amethyst and Midnight. `PrimaryText` sets the foreground of filled controls. Check the contrast of text and primary actions against every palette in `EditorDesignTests`.

The fixed colors are Muted (`#a6afc0`), Green (`#62cd9b`), Red (`#ff8084`), PositiveFill (`#207851`) and DangerFill (`#b02c35`). The console also uses amber (`#e5bf74`) for warnings.

## Sizes and fonts

| Element | Logical size |
| --- | --- |
| Spacing between controls | 6 × 5 pt |
| Panel padding | 10 pt |
| Radius of windows, menus, fields | 10, 8, 5 pt |
| Dense, Compact, Form | 22, 24, 32 pt |
| Bar buttons, icon buttons and actions | 24 pt, like a Compact field; the icon button is square |
| Section and accordion header | 26 pt |
| Checkbox | 16 pt, 3 pt radius, vertically centered in the row |
| Dialog action | 32 pt high, at least 104 pt wide |
| Dock tabs and dividers | 28 pt, 4 pt |

Inter Regular provides 14 pt body text. Inter SemiBold marks titles, buttons and tabs and supplies the 24 pt launcher title. The console and numeric values use 13 pt JetBrains Mono. Use the 42 pt Lucide face for large folder icons. ImGui scales the metrics and fonts for the monitor.

`EditorIcon` holds the glyphs taken from `Fonts/codepoints.json`. `EditorFonts` loads only the glyphs in the table and merges them into the two Inter weights, shifted down by 3 pt so the icon's center matches that of the capitals next to it. Use the glyph name in `EditorWidgets` and add a tooltip to buttons without text.

Every button in a row is as tall as a field, so buttons, icons, fields and text aligned with `AlignTextToFramePadding` share the same vertical center. The button tells ImGui the baseline of its label, so text written after it with `SameLine` lines up on its own. The top bar centers its row under the menu, and the status bar centers its own.

## Components and states

- Use `Toolbar` for actions with an icon and a label. Choose Primary for the main action, Secondary for tools, Positive to confirm a result and Danger for a destructive action.
- The view toolbar groups 24 pt segments with 2 pt gaps. `Segment` uses `AccentStrong` and `PrimaryText` for the active tool. `SegmentChevron` opens a menu and `SegmentSeparator` divides groups. Give each control a tooltip with its name and current shortcut. Wrap only when the second row fits. Hide the axes in a small split to keep the scene visible.
- Use `Dialog` for modal actions. Keep the action row visible when scrolling a long form. Use `Search` to filter trees and lists, with a clear button in a populated field and **Esc** to clear from the keyboard.
- Use `TreeRow` in trees (hierarchy, asset folders) and `TreeSection` for nested groups that collapse. Both open with the same chevron as the accordions, in Muted, instead of the ImGui triangle, vertically centered with the row's icon and text; a leaf has no chevron. `Section` is a group header that does not collapse: icon and title above a thin line, flush with the field labels and with some space above when it is not the first item in the window. `Accordion` is the header that collapses: Dock fill, chevron, icon, title and, when needed, the **⋯** actions button on the same row. The open content sits below without indentation, with its labels in the same column as the fields outside the accordion. `SectionCard` is an `Accordion` whose open state stays in the ImGui window.
- Put **Add component** above the component list. Each component in **Object** has an accordion in menu order. Its **⋯** menu offers **Remove component**. `ComponentAccordions` stores the folded state per type for the session. Open newly added components and place **Enabled** first when available.
- Checkboxes use `Toggle` or `CheckProperty` and always measure 16 pt, in any row: the row stays as tall as a field and the box sits in the middle, aligned with the label on the left and the text on the right. Do not use `ImGui.Checkbox`, which is as tall as the field and grows with its padding (32 pt in a Form row).
- Every C# behaviour of the node is an accordion like the components, under **C# behaviours**: the **⋯** menu offers **Edit script** and **Remove behaviour**, and double-clicking the header opens the script.
- Dropdowns (`BeginCombo`) end with the same chevron as the accordions, in Muted, instead of the ImGui arrow; a preview that is too long is shortened with an ellipsis.
- A `ComponentCard` reads the node each frame and records a drag or typed value as one undo step. Validate before writing and show the reason for rejected values with `ErrorText`. For expensive terrain rebuilds, keep the current gesture in `TerrainEdit` and validate it when the field is released. Project and build settings only write to disk on explicit save or export.
- Use the controls in `EditorWidgets.Fields.cs` for properties. Align the label on the left and the control on the right. Stack vector fields below the label when the axes need more room. Pass an ID starting with `##` when the label is already present.
- Colors use `ColorEdit3` and `ColorEdit4`: a swatch as wide as the field that opens the picker, with no four cramped numbers. Rotations use `RotationField` in degrees. Bit masks use `MaskCombo`, which writes Everything, Nothing or the names of the set bits in its preview.
- Labels and enumeration values are in sentence case (`Ray mask`, not `Ray Mask`; `First column`, not `FirstColumn`); `ComponentEditing.FieldLabel` derives them from the names. A quantity with a unit writes it in parentheses at the end: `Width (m)`, `Duration (s)`, `Speed (m/s)`. Angles are always in degrees with `(°)`, even when the saved value is in radians. The label column takes about 42% of the panel; a truncated label shows the full text in its tooltip.
- An empty list shows `EmptyState`: Muted text that says what to do. A validation error next to the control uses `ErrorText`. In long menus, `MenuHeading` separates the groups and `Search` filters the entries; an unavailable entry stays disabled with the reason in its tooltip.
- Use `Tab` for inner tabs. Dock tabs use `Card` when selected and `TabStrip` at rest. `EditorDock` moves the 2 pt accent stroke to the bottom by adjusting ImGui's draw geometry. Every panel closes from the **X** on its own tab, next to the name, which appears on the active tab and on hover; the dock has no separate **X** at the end of the tab bar. ImGui handles the close targets, dragging and docking.
- Use `BeginPanel` and `EndPanel` for closable windows. **View** reopens them and **Reset layout** recreates the initial dock. The panel clips its content where the content starts, not below the tab bar: when you scroll, the top padding stays empty and the content does not touch the tabs.
- Open menus, popups and tooltips with `EditorWidgets`. The widget draws the shadow in the window's draw list, so it follows the stacking order when several panels are open. Menus and tooltips use an 8 pt radius, a 4 pt vertical offset and a 14 pt blur. Dialogs and floating panels use a 10 pt radius, an 8 pt offset and a 28 pt blur.

The hierarchy uses tinted glyphs for node types and highlights the selected row. A new selection reveals its ancestors. Each inspector tab has an independent scroll position. Open **Object** for node selections and **Asset** for file selections. Keep the tab the user chooses until their next selection. Search **Scene** by section title without overwriting the user's fold state.

In the launcher, a recent project has an initial, name, folder and last opened date. **Ctrl+F** focuses the filter. Click a row to open it or press **Enter** to open a single result. Show any project error next to the relevant field or list.

Hover uses Hover or lightens filled buttons by 8%. Keyboard navigation uses the focus indicator in the Accent color. Shared disabled buttons use Field and Muted at 60%.
