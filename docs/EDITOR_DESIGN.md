# Vultured Editor visual system

Vultured Editor and the launcher use Dear ImGui with the SqlCraft palettes and components. The project saves the theme in `.editor-preferences.json` and the window positions in `.editor-layout.ini`. The launcher uses Charcoal.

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

Charcoal is the default theme. **Preferences** also offers Dark, Ocean, Forest, Amethyst and Midnight. Primary text has a contrast of at least 7:1 on surfaces, and secondary text at least 4.5:1 on cards. The hex values are the same as in the [SqlCraft theme table](../artifacts/sqlcraft-reference/DESIGN_SYSTEM.md#temi).

The fixed colors are Muted (`#99a2b2`), Green (`#62cd9b`), Red (`#f06060`), PositiveFill (`#207851`) and DangerFill (`#b02c35`). The console also uses amber (`#e5bf74`) for warnings.

## Sizes and fonts

| Element | Logical size |
| --- | --- |
| Spacing between controls | 6 × 5 pt |
| Panel padding | 12 pt |
| Radius of windows, menus, controls | 10, 8, 4 pt |
| Dense, Compact, Form | 22, 24, 32 pt |
| Bar buttons, icon buttons and actions | 24 pt, like a Compact field; the icon button is square |
| Section and accordion header | 26 pt |
| Checkbox | 16 pt, 3 pt radius, vertically centered in the row |
| Dialog action | 32 pt high, at least 104 pt wide |
| Dock tabs and dividers | 28 pt, 4 pt |

Inter Regular is the base text at 13 pt. Inter SemiBold marks titles, buttons and tabs. The launcher title uses 24 pt. JetBrains Mono is used for the console and the main numeric values. ImGui's scale adapts sizes and fonts to the monitor's density.

`EditorIcon` holds the glyphs taken from `Fonts/codepoints.json`. `EditorFonts` loads only the glyphs in the table and merges them into the two Inter weights, shifted down by 3 pt so the icon's center matches that of the capitals next to it. Use the glyph name in `EditorWidgets` and add a tooltip to buttons without text.

Every button in a row is as tall as a field, so buttons, icons, fields and text aligned with `AlignTextToFramePadding` share the same vertical center. The button tells ImGui the baseline of its label, so text written after it with `SameLine` lines up on its own. The top bar centers its row under the menu, and the status bar centers its own.

## Components and states

- Use `Toolbar` for actions with an icon and a label. Choose Primary for the main action, Secondary for tools, Positive to confirm a result and Danger for a destructive action.
- Bars overlaid on the 3D view use the segments in `EditorWidgets.Segments.cs` inside a pill: Card background at 86%, Border border at 70%, 4 pt padding and a radius of half the height. `Segment` is a square 24 pt icon, transparent at rest, Hover under the pointer and AccentStrong with a white glyph when selected; with `menu` it is 36 pt wide and ends in a smaller Muted chevron. `SegmentChevron` is the narrow half (14 pt) of a split segment, like the snap magnet and its steps. Segments in a group are 2 pt apart; `SegmentSeparator` divides groups with a half-row line 11 pt tall. A two-state switch shows the current state with its icon, not with a fill; an on/off switch uses the selection. Every segment has a tooltip with its name and shortcut, and the menu it opens starts 8 pt below the pill, aligned with the segment.
- Use `Dialog` for actions in dialogs. Use `Search` for filters on trees and lists.
- Use `TreeRow` in trees (hierarchy, asset folders) and `TreeSection` for nested groups that collapse. Both open with the same chevron as the accordions, in Muted, instead of the ImGui triangle, vertically centered with the row's icon and text; a leaf has no chevron. `Section` is a group header that does not collapse: icon and title above a thin line, flush with the field labels and with some space above when it is not the first item in the window. `Accordion` is the header that collapses: Dock fill, chevron, icon, title and, when needed, the **⋯** actions button on the same row. The open content sits below without indentation, with its labels in the same column as the fields outside the accordion. `SectionCard` is an `Accordion` whose open state stays in the ImGui window.
- Every component of the node is an accordion in the **Object** tab, in the order of the **Add component** menu, which sits below the last one. The **⋯** menu offers **Remove component**. The open or closed state belongs to the component type (`ComponentAccordions`) and applies to every node while the editor stays open; every type starts open and a newly added component opens. The **Enabled** checkbox comes first if the component exposes that field.
- Checkboxes use `Toggle` or `CheckProperty` and always measure 16 pt, in any row: the row stays as tall as a field and the box sits in the middle, aligned with the label on the left and the text on the right. Do not use `ImGui.Checkbox`, which is as tall as the field and grows with its padding (32 pt in a Form row).
- Every C# behaviour of the node is an accordion like the components, under **C# behaviours**: the **⋯** menu offers **Edit script** and **Remove behaviour**, and double-clicking the header opens the script.
- Dropdowns (`BeginCombo`) end with the same chevron as the accordions, in Muted, instead of the ImGui arrow; a preview that is too long is shortened with an ellipsis.
- Properties are edited live, with no draft and no **Apply**: every field writes to the model as soon as it changes, and a drag or a typed value is a single undo step. For components, a `ComponentCard` per component of the selected node does this; it does not copy the settings and rereads the node every frame. A value the validator rejects is not written: `OutlineInvalid` gives the field a red border and `ErrorText` below states the reason.
- Use the controls in `EditorWidgets.Fields.cs` for properties. They align the label on the left and the control on the right. Numeric fields use JetBrains Mono. Pass an ID that starts with `##` when you have already drawn the label.
- Colors use `ColorEdit3` and `ColorEdit4`: a swatch as wide as the field that opens the picker, with no four cramped numbers. Rotations use `RotationField` in degrees. Bit masks use `MaskCombo`, which writes Everything, Nothing or the names of the set bits in its preview.
- Labels and enumeration values are in sentence case (`Ray mask`, not `Ray Mask`; `First column`, not `FirstColumn`); `ComponentEditing.FieldLabel` derives them from the names. A quantity with a unit writes it in parentheses at the end: `Width (m)`, `Duration (s)`, `Speed (m/s)`. Angles are always in degrees with `(°)`, even when the saved value is in radians. The label column takes about 42% of the panel; a truncated label shows the full text in its tooltip.
- An empty list shows `EmptyState`: Muted text that says what to do. A validation error next to the control uses `ErrorText`. In long menus, `MenuHeading` separates the groups and `Search` filters the entries; an unavailable entry stays disabled with the reason in its tooltip.
- Use `Tab` for inner tabs. Dock tabs use `Card` when selected and `TabStrip` at rest. `EditorDock` moves the 2 pt accent stroke to the bottom by adjusting ImGui's draw geometry. Every panel closes from the **X** on its own tab, next to the name, which appears on the active tab and on hover; the dock has no separate **X** at the end of the tab bar. ImGui handles the close targets, dragging and docking.
- Use `BeginPanel` and `EndPanel` for closable windows. **View** reopens them and **Reset layout** recreates the initial dock. The panel clips its content where the content starts, not below the tab bar: when you scroll, the top padding stays empty and the content does not touch the tabs.
- Open menus, popups and tooltips with `EditorWidgets`. The widget draws the shadow in the window's draw list, so it follows the stacking order when several panels are open. Menus and tooltips use an 8 pt radius, a 4 pt vertical offset and a 14 pt blur. Dialogs and floating panels use a 10 pt radius, an 8 pt offset and a 28 pt blur.

The hierarchy shows object types with distinct glyphs. Lights and cameras are nodes with a component, as in Unity: the hierarchy shows them with the glyph of the light type or of the camera, and their component is edited live in the **Object** tab. The **Scene** tab holds only the environment settings. **Assets** shows the format glyph next to the preview, if there is one.

In the launcher, every row shows the name, the path and the date of the last recorded opening. Use Tab to enter the list, the arrow keys to move the selection and Enter to open the project. With the pointer you can double-click or use **Open selected**.

Hover uses Hover or lightens filled buttons by 8%. Keyboard navigation uses the focus indicator in the Accent color. Shared disabled buttons use Field and Muted at 60%.
