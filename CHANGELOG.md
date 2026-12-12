# Changelog

This file covers every published WPF Tools MCP preview. Bullets group related
commits. Version links open the exact Git comparison where available;
preview.1 links to its release. Release-only changes are included when they
affect packaging, CI, licensing, or compatibility.

## [Unreleased]

- Updated the bundled Snoop library and injectors from `76d3d78` to
  [v6.2.0](https://github.com/snoopwpf/snoopwpf/releases/tag/v6.2.0) (`eee977b`).

## [0.1.0-preview.34] - 2026-12-10

- Fixed `vm setup` and `vm check` on a Hyper-V VM. Since preview.32, both failed
  every time with "You cannot call a method on a null-valued expression",
  because the check treated a free VM as busy. `vm setup` then also kept the old
  server in the `wpf-qa-clean` checkpoint.
- `get_element_properties` with a locator lets UI Automation search for the
  automation ID, which is much faster in a large window. Of two equal matches,
  the one with bounds comes first. With the bounds of shapes corrected, the
  element at the place of the WPF element gets the higher score.
- `click_element` on an item of an open menu is fast again. After the WPF agent
  does not find the locator in the window, the open popups are searched before
  UI Automation searches the whole window.
- `take_screenshot` with a locator uses a WPF agent that is already in the
  application. Before, it always used UI Automation.
- Screenshot correlation reads the children of an element and their properties
  in one call, not one call for each property. With a
  connected agent, the direct hit of UI Automation is the element that WPF hit
  testing finds, as for the mouse tools, so an empty overlay is no longer the
  direct hit. UI Automation XPaths read the labels of all siblings in one call.
- An agent that is already in the application gets up to 3 seconds to accept
  the connection. If it does not, the warning says so.
- Errors for an ambiguous locator list up to 10 choices. The common start of
  their XPaths is in the text once, and each choice says if it is visible.
- An error text no longer repeats its cause in other words. Error results also
  have `callDurationMs`.
- `hover` and `mouse_wheel` return the element in `target`.
- A tooltip text includes the text blocks of its template, and `hover` reads it
  until it is stable.
- A picture from `includeImage` that is scaled down comes with a text that gives
  the scale.
- `click_element` warns when a semantic click on a menu or drop-down button
  opens nothing. The `click_element` of the core profile accepts `clickMode`, so
  that you can click with the mouse.
- WPF bounds of a shape are the bounds of its figure, also in screenshot
  correlation. All WPF bounds include the transforms of the element.
- A `root` locator uses a visible element first, so a hidden copy does not make
  it ambiguous. `find_elements` with backend `Wpf` warns that it does not search
  open popups.
- UI Automation outlines, also from `get_visual_tree`, give the control type
  after a class name.

## [0.1.0-preview.33] - 2026-12-09

- Moved the overlay test control to the upper part of the test window. On the
  release runner, the taskbar covered it, and the release tests of preview.32
  failed.

## [0.1.0-preview.32] - 2026-12-09

This version is not on NuGet because its release tests failed. Its changes are
in preview.33.

- Fixed a false `mouse_target_occluded` error. UI Automation finds the element at
  a point by the bounds of the elements, so an empty overlay that does not take
  the mouse covered the target. In a WPF window with a connected agent, the mouse
  tools now use WPF hit testing, also for an element from UI Automation. The point
  is then also inside the shape for an `elementId` of UI Automation.
- **Changed:** `locator.index` counts the matches in the order of the tree, which
  is the order of `find_elements`. Before, it counted them by their place on the
  screen, so `index` could select another element than `find_elements` showed.
- Errors for an ambiguous locator list up to 10 choices with their XPaths instead
  of their bounds, in the order that `index` counts.
- `find_elements` with backend `Auto` and no `root` lists the matches in open
  menus, drop-down lists, and tooltips in `popupMatches` when the WPF agent
  searched the window. The result of `hover`
  has the text of each open popup, such as the text of a tooltip.
- Fixed `list_items`, which returned no items with `truncatedReason: timeoutMs`
  when the search for the control took most of the time.
- `select_item` closes the drop-down list also after an error. The description
  explains which texts of an item match.
- `get_element_properties` with a locator handles an element that the
  application creates again. Of two UI Automation elements that match equally
  well, it takes the one with bounds, not a removed one. If UI Automation removes
  the element during the read, the tool finds it again. Before, it failed with a
  raw `COMException`.
- Added the `wait_for` condition `Hidden`. It waits until no element that matches
  is visible, for example until a progress indicator closes.
- The result of each tool has `callDurationMs`, the time in which the server ran
  the call.
- `take_screenshot_sequence` accepts `includeImage`. It returns at most 12 frames.
- **Changed:** Screenshot correlation draws the candidates on the picture only
  with `annotate: true`.
- `get_data_context` uses `maxDepth: 3` by default in summary mode, so nested
  objects show their simple values.
- `trace_keyboard_navigation` with `outline` leaves out `steps` and uses the names
  of UI Automation. Outlines write an automation ID as `id=Save`.
- `find_elements` with a `root` that does not exist fails with
  `element_not_found`. A WPF `className` without a namespace matches the type.
- Error texts no longer repeat the message of the cause, and they leave out the
  name of a usual exception type.
- `get_server_environment` reports `vmLease` with `held: false` when no client
  uses the VM. `vm remove` on a Hyper-V VM no longer reports a network share and
  firewall rules that the VM does not have.

## [0.1.0-preview.31] - 2026-12-09

- Fixed `select_item` on a combo box: it reported success for an item that does
  not exist. It now fails with `item_not_found` and the texts of the items. An
  exact match comes first, then a match in another letter case. The result has
  the text of the selected item. The list closes also if it was open before.
- Added `list_items`, which lists the items of a combo box, list, tab control, or
  tree.
- `hover`, mouse clicks, `mouse_wheel`, and `drag` move to a point that belongs to
  the element, also for a shape that is not a rectangle. If another element covers
  the target, they fail with `mouse_target_occluded` and name that element.
- A mouse click no longer closes an open menu before the click.
- The locators of `click_element`, `invoke`, `hover`, `mouse_wheel`, `select_item`,
  `resolve_element`, and `get_element_properties` also find elements in open menus,
  drop-down lists, and tooltips.
- `send_keys` works when no control has the focus. It also reaches a menu that
  opened while its window was not in front, for example after `click_element`.
- **Changed:** The index in a WPF XPath now counts hidden siblings too, so an
  element has the same XPath in all tools. Saved XPaths with an index can change.
- XPaths of UI Automation elements start with `uia:` in all results. WPF
  tools accept the `elementId` of a UI Automation element.
- Errors for an ambiguous locator list the choices in the error text.
- **Changed:** A tool fails if the call has an argument that the tool does not
  have. Before, the tool ignored the argument.
- Fixed `wait_for`: it reported a timeout when the condition was true but the
  search was slow. The first connection to the WPF agent no longer uses the time of
  the wait. `wait_for` and `get_element_properties` prefer visible elements.
- Fixed `get_element_properties` with a locator: for a hidden element, it reported
  a stale element ID that the client did not have.
- `vm reset`, `vm restart`, `vm remove`, and a repeated `vm setup` work without
  administrator rights if your account is in the group "Hyper-V Administrators".
- `vm setup` encrypts the access token of a Hyper-V VM. Run it once to replace the
  plain text token of preview.30.
- `vm remove` keeps an automatic logon that was on before the first setup.
- `vm call` accepts `--arguments-file`.
- `get_visual_tree` and `get_uia_tree` set `truncated` when the depth hides
  elements. `trace_keyboard_navigation` has an `outline` option. Summaries of
  `get_data_context` show nested objects with `maxDepth: 3`. Property
  subscriptions show objects as text.
- `list_sessions` on a VM shows the client that created a session.
  `get_server_environment` and `vm_lease` always report the state of the lease.
- Documented how to run the tool with `dnx`, so that running servers do not block
  an update.

## [0.1.0-preview.30] - 2026-12-09

- Added `wpf-tools-mcp vm setup --hyper-v-vm <name>` for a Hyper-V VM on the same
  computer. The VM needs no IP address, internet connection, SSH, or shared
  folder. Setup needs administrator rights. MCP clients do not.
- Added `wpf-tools-mcp vm connect`, the stdio command for MCP clients of such a
  VM. `launch_app` accepts the path of a build on the host and copies its folder
  to the VM. Screenshots and other files come back to the host.
- Added `wpf-tools-mcp vm reset`, which restores the checkpoint of a Hyper-V VM.
- One MCP client at a time can use a VM or another HTTP server. Other clients get
  the error `vm_busy`, which names the client. `vm_lease` releases the VM or takes
  it over.
- Added `wpf-tools-mcp vm remove` to undo the setup, and `vm call` to call one
  tool from a script.
- `vm setup` can run without a prompt, with `WPF_QA_USER` and `WPF_QA_PASSWORD` or
  `--credential-file`. `Prepare-QaMachine.ps1` is plain text, and it no longer
  waits for a password that nobody can type.
- The `--app-setup` script runs again after a restart (exit code 3010) until it
  returns 0. Setup saves its output in `app-setup.log`.
- `vm check` fails in less than 30 seconds, instead of 3 minutes, when the server
  does not answer or the desktop is locked. `vm` commands print plain error messages.
- A QA machine deletes screenshots, sequences, and traces after 14 days. The new
  server option `--artifact-days` controls this.
- Fixed `get_binding_errors` and `get_validation_errors`: they reported a
  complete scan when the depth limit cut it. They now set `scanComplete` to
  `false` and report `maxDepth`. The default depth is now 200 levels, and there is
  no default element limit.
- `get_binding_errors` in the `diagnostics` profile can include hidden elements
  with `visibleOnly: false`.
- Added `hover` and `mouse_wheel`. `drag` accepts a start point and reports where
  the mouse button went down and up.
- Screenshots of a foreground window, `list_windows`, `send_keys`, and `type_text`
  now include open menus, drop-down lists, and tooltips.
- `select_item` closes the drop-down list that it opened.
- `take_screenshot` can return the picture with `includeImage: true`.
- `find_elements` matches types that derive from the requested type, and lists
  all interactive elements with `interactiveOnly: true`.
- Locators find elements in windows of any size. The search stopped with an error
  after 2,000 to 20,000 elements before. It now has a time limit of 5 seconds
  instead. `find_elements` has no default element limit for WPF.
- `get_visual_tree` and `get_uia_tree` can return the tree as short text with
  `outline: true`.
- XPaths from `get_uia_tree` start with `uia:`, so that tools do not look for them
  in the WPF tree. By default, `get_uia_tree` no longer lists elements that are
  outside the window or a scroll area.
- The error for an ambiguous XPath lists the XPaths to choose from.
- The summary of `get_data_context` lists all public properties, not only simple
  values.
- Subscriptions keep their events for 10 minutes after they end, and repeat less
  data in each event. They report the items of a collection.
  `subscribe_binding_errors` reports incomplete scans and has no default element
  limit.
- `take_screenshot` and `set_window_state` warn when a part of the window is
  outside the screen.
- Argument errors name the cause. Errors no longer contain stack traces.
- `vm setup` no longer makes a temporary copy of the server on the host. Antivirus
  programs quarantined the injector in that copy.

## [0.1.0-preview.29] - 2026-12-08

- Added `wpf-tools-mcp vm setup`, `vm check`, and `vm restart` to run the server
  on a Windows VM or another Windows machine. See the
  [VM guide](docs/vm-setup-guide.md).
- Added the Streamable HTTP transport with an access token, a configurable
  artifact folder, and client path mapping.
- Added `get_server_environment`, and changed physical input, foreground
  activation, and screenshots to fail with `interactive_desktop_unavailable`
  when the server lacks an active, unlocked desktop.
- Physical input now closes an open Start menu or Windows Search window that
  blocks the target window.
- Moved the tool and server to .NET 10 because .NET 8 is out of support. They
  require the .NET 10 Desktop Runtime and the ASP.NET Core 10 Runtime, which the
  .NET 10 SDK includes. Target apps on .NET 8 or newer still work.
- Added this repository changelog with reconstructed notes for every published
  preview from its tagged commit range.

## [0.1.0-preview.28] - 2026-08-27

- `find_elements` can limit a query to a bounded subtree with a `root` locator.
  ([#70](https://github.com/mkdevforge/wpf-tools-mcp/pull/70))
- Added `get_computed_properties_batch` for reading selected properties from a
  bounded list of WPF elements in one request.
  ([#70](https://github.com/mkdevforge/wpf-tools-mcp/pull/70))
- `get_data_context` can return bounded dotted `propertyPaths` without expanding
  an entire object graph. ([#70](https://github.com/mkdevforge/wpf-tools-mcp/pull/70))
- `inject_agent` can validate and target an optional window handle. Agent and
  session cleanup no longer blocks on captured synchronization contexts.
  ([#68](https://github.com/mkdevforge/wpf-tools-mcp/pull/68))
- Agent-private assemblies load in a dedicated `AssemblyLoadContext` to avoid
  conflicts with target application dependencies.
  ([#68](https://github.com/mkdevforge/wpf-tools-mcp/pull/68))
- Replaced stale planning documents with guidance checked against the current
  implementation. Added structured issue forms and updated the GitHub Actions
  and logging dependencies. ([#9](https://github.com/mkdevforge/wpf-tools-mcp/pull/9),
  [#62](https://github.com/mkdevforge/wpf-tools-mcp/pull/62),
  [#63](https://github.com/mkdevforge/wpf-tools-mcp/pull/63),
  [#64](https://github.com/mkdevforge/wpf-tools-mcp/pull/64))

## [0.1.0-preview.27] - 2026-07-31

- Added explicit agent-owned error codes and preserved bounded underlying causes
  across MCP errors, traces, subscriptions, property provenance, and process
  diagnostics.
- Hardened custom UIA control type and path formatting, property provenance
  failure labels, and release snapshots containing bounded causes.

## [0.1.0-preview.26] - 2026-07-31

- Fixed tagged release builds for detached Snoop submodule checkouts and enabled
  the hosted-runner crash fixture during release validation.

## [0.1.0-preview.25] - 2026-07-31

- Made MCP responses compact by default. Diagnostic expansion is bounded, tool
  successes use typed results, and failures use structured error envelopes.
- Added non-intrusive inspection and semantic interaction policies, with explicit
  reports of focus, foreground, and physical-input effects.
- Added deterministic DPI-aware client viewport sizing and capture evidence.
- Split session detachment from application close and termination. Process
  restart recovery preserves policy and rejects stale process identities.
- Added bounded event-driven dependency-property and `DataContext` observation,
  typed wait conditions, and correlated runtime event streams with sequence
  metadata.
- Added direct search context, layout diagnostics, dependency-property
  provenance, WPF command inspection, and validation-error inspection.
- Hardened injector startup against modal crash dialogs and returned bounded
  launcher failure details.
- Added stable backend and attachment failure codes, failure stages, retry and
  recovery guidance, trusted-local causes, and bounded candidate evidence.
- Added screenshot correlation with WPF and UIA elements, plus ordered PNG
  screenshot sequences with manifests and pinned capture context.
- Added explicit keys, modifier chords, text-entry modes, and observed keyboard
  navigation tracing.
- Added routing for application-owned native dialogs and diagnostic snapshots
  that collect several inspection sections against one target.
- Explained WPF-to-UIA and UIA-to-WPF mappings, rejected recycled UIA handles,
  fixed accessible-name coverage, and reported scan and truncation metadata.
- Added explicit realization of virtualized items through `ItemContainerPattern`
  and `VirtualizedItemPattern`.

## [0.1.0-preview.24] - 2026-06-20

- Corrected package license metadata to `MIT AND MS-PL`.
- Updated structured MCP content serialization for compatibility across MCP SDK
  versions.
- Added grouped Dependabot updates for NuGet and GitHub Actions, then updated the
  logging and workflow dependencies.

## [0.1.0-preview.23] - 2026-05-05

- Top-level window discovery now starts from the application window, uses
  visible Win32 enumeration, filters by process, bounds, and title, and avoids
  broad UIA scans.

## [0.1.0-preview.22] - 2026-05-05

- Window-handle lookup verifies that the HWND belongs to the attached process
  and resolves it directly instead of scanning all UIA top-level windows.

## [0.1.0-preview.21] - 2026-05-04

- WPF locators now match control text, headers, automation names, and peer names.
  Interaction tools resolve WPF targets consistently and recover stale handles.
- Added WPF `set_value` support for text, password, editable combo, and range
  controls, with WPF-to-UIA ambiguity and bounds evidence.
- `list_sessions` refreshes WPF capabilities. Focused `type_text` is supported,
  and `close_session` reports session removal and observed process state.
- Single WPF clicks try semantic UIA invocation before mouse fallback. Closing
  without an attached application is idempotent.
- Added bounded `get_uia_tree` and `get_uia_locators` exports with reusable
  locator suggestions and FlaUI snippets.

## [0.1.0-preview.20] - 2026-05-04

- Completed the internal rename to `WpfToolsMcp` across assemblies, namespaces,
  projects, agent payload paths, tests, workflow files, and environment variables.

## [0.1.0-preview.19] - 2026-05-04

- Renamed the public package and command to `MkDevForge.WpfToolsMcp` and
  `wpf-tools-mcp`. Updated MCP configuration examples plus the agent pipe,
  trace-file, and highlight-overlay names.

## [0.1.0-preview.18] - 2026-04-30

- Added stable WPF element handles for inspection, highlighting, scrolling,
  actions, and explicit release, with `wpf_handle_stale` errors.
- Added a compact default `core` tool profile. The `diagnostics` profile exposes
  backend controls, subscriptions, traces, performance sampling, picking,
  highlighting, and window tools.
- `take_screenshot`, `get_visual_tree`, `find_elements`, and `resolve_element`
  auto-inject the WPF agent when available and fall back to UIA for supported
  operations.
- Element screenshots require full visibility after auto-scroll by default and
  report `element_offscreen_after_scroll` failures. Active highlights can be
  drawn into requested screenshots.
- MCP failures include tool names and known error codes. Failed automatic WPF
  injection can be retried after 10 seconds.

## [0.1.0-preview.17] - 2026-02-28

- Added mouse-drag fallback for slider and multi-thumb `set_value` operations.
- Returned structured disabled-element and UIA action errors, including HRESULT
  details.
- Improved screenshot resource handling and capture error reporting.
- Included UIA class names and bounds in resolved element responses and raised
  search limits.

## [0.1.0-preview.16] - 2026-02-28

- `highlight_element` maps UIA handles to WPF visuals for in-process highlighting
  when the agent is available, with an overlay fallback.

## [0.1.0-preview.15] - 2026-02-27

- Screen screenshots include layered windows and overlays through `CAPTUREBLT`.

## [0.1.0-preview.14] - 2026-02-27

- Added `set_window_bounds` and `set_window_state`, including virtual-screen
  clamping and restore handling.
- Added screenshot rectangle annotations and optional annotated screenshots from
  `highlight_element`.
- `pick_element_at_point` accepts screen or client coordinates and returns the
  resolved screen point. Highlighting prefers the in-process WPF path.
- Advanced the bundled Snoop revision from `c1cc286` to `76d3d78`.

## [0.1.0-preview.13] - 2026-02-23

- Multiple MCP sessions can share one injected agent.
- Added `list_displays` with virtual-screen, work-area, primary-display, and DPI
  details.
- Screenshots and interactions can auto-scroll WPF and UIA elements into view.
  Capture and overlays account for multi-monitor virtual-screen bounds.
- Added shallow and detached repository guards to the Snoop GitVersion build.

## [0.1.0-preview.12] - 2026-02-22

- Added `mouse_click` with screen or client coordinates, three mouse buttons,
  and single or double clicks.
- Added `includeOffViewport` handling to tree, search, resolve, and UIA coverage
  operations.
- UIA coverage reports include issue counts. Non-finite WPF numbers serialize as
  `{NaN}`, `{Infinity}`, or `{-Infinity}`.
- Added shared reference build settings and explicit x86 and x64 Snoop restore
  before no-restore builds.

## [0.1.0-preview.11] - 2026-02-22

- Fixed release builds for the x86 and x64 Snoop injector payloads in detached
  or shallow CI checkouts.

## [0.1.0-preview.10] - 2026-02-22

- `take_screenshot` supports client or full-window capture and explicit clipping,
  with corrected bounds and PrintWindow or screen fallback.
- Point picking resolves the window under the requested point and validates a
  supplied window handle for both WPF and UIA picking.

## [0.1.0-preview.9] - 2026-02-22

- `get_data_context` defaults to bounded summary output with type and string
  summaries, truncation, and warnings. Full object serialization remains
  available within configured depth and property limits.
- Reworked UIA highlighting as a Win32 layered overlay with method and error
  reporting.
- UIA element handles can recover from runtime ID changes when their XPath still
  resolves.

## [0.1.0-preview.8] - 2026-02-21

- Improved backend-aware element screenshots with requested and captured bounds,
  clipping metadata, and WPF fallback.
- WPF highlighting uses the injected agent and restores Snoop highlight options.
  UIA highlighting uses a DPI-aware layered overlay.
- Improved scrolling for zero-bound targets and expanded tracing across
  controller, session, and subscription operations.

## [0.1.0-preview.7] - 2026-02-21

- Added `wait_for` conditions for attachment, visibility, enabled or actionable
  state, stability, values, and names. Interaction tools can auto-wait.
- Expanded locators with contains and type filters, visibility preference,
  strict selection, deterministic ordering, and action-aware ranking.
- Added `trace_start` and `trace_stop` to write tool durations, summaries, and
  errors as JSON.

## [0.1.0-preview.6] - 2026-02-21

- Added session IDs, session listing and closing, and active-window selection.
- Added reusable UIA and WPF element handles with resolution, release, stale
  handling, and drag actions.
- Added point picking and configurable highlighting with WPF and UIA backends.
- Added WPF inspection for bindings, computed properties, style chains,
  templates, and template-part references.
- Added binding-error subscriptions, UIA coverage reports, and UI-thread latency
  sampling with percentile summaries.

## [0.1.0-preview.5] - 2026-02-18

- Hardened application launch with shell and direct-process strategies,
  working-directory defaults, and Windows environment defaults.
- Process-name attachment accepts dotted names and an optional `.exe` suffix,
  then selects the newest matching process.

## [0.1.0-preview.4] - 2026-02-18

- Documented Snoop's Ms-PL license and included its notice and license text in
  packaged payloads.

## [0.1.0-preview.3] - 2026-02-17

- `take_screenshot` writes PNG or JPEG files and returns the path, dimensions,
  and format. Base64 output is optional.
- `launch_app` accepts a main-window timeout and can attach to an existing
  instance when the launched process has no resolvable main window.

## [0.1.0-preview.2] - 2026-02-17

- Added `reset_state` and cleaned up failed launch or attachment state so stale
  controller state cannot block subsequent launch or attach calls.

## [0.1.0-preview.1] - 2026-02-17

- Published the first .NET global tool with application launch, attachment,
  window listing, close, screenshot, and MCP server support.
- Added UIA tree and property inspection plus locator-based focus, click, invoke,
  text entry, value setting, selection, and scrolling.
- Added Snoop agent injection, agent health checks, and WPF visual-tree
  inspection.
- `select_item` supports text, index, item locators, and scroll-search across
  list, combo, tab, and tree controls.
- MCP failures preserve underlying error details.
- Added the initial release workflow and packaged the Snoop agent and injector
  payloads.
- Restored snapshot tests in CI and fixed package publication to select each
  `.nupkg` file explicitly.

[Unreleased]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.34...HEAD
[0.1.0-preview.34]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.33...v0.1.0-preview.34
[0.1.0-preview.33]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.32...v0.1.0-preview.33
[0.1.0-preview.32]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.31...v0.1.0-preview.32
[0.1.0-preview.31]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.30...v0.1.0-preview.31
[0.1.0-preview.30]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.29...v0.1.0-preview.30
[0.1.0-preview.29]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.28...v0.1.0-preview.29
[0.1.0-preview.28]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.27...v0.1.0-preview.28
[0.1.0-preview.27]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.26...v0.1.0-preview.27
[0.1.0-preview.26]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.25...v0.1.0-preview.26
[0.1.0-preview.25]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.24...v0.1.0-preview.25
[0.1.0-preview.24]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.23...v0.1.0-preview.24
[0.1.0-preview.23]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.22...v0.1.0-preview.23
[0.1.0-preview.22]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.21...v0.1.0-preview.22
[0.1.0-preview.21]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.20...v0.1.0-preview.21
[0.1.0-preview.20]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.19...v0.1.0-preview.20
[0.1.0-preview.19]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.18...v0.1.0-preview.19
[0.1.0-preview.18]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.17...v0.1.0-preview.18
[0.1.0-preview.17]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.16...v0.1.0-preview.17
[0.1.0-preview.16]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.15...v0.1.0-preview.16
[0.1.0-preview.15]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.14...v0.1.0-preview.15
[0.1.0-preview.14]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.13...v0.1.0-preview.14
[0.1.0-preview.13]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.12...v0.1.0-preview.13
[0.1.0-preview.12]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.11...v0.1.0-preview.12
[0.1.0-preview.11]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.10...v0.1.0-preview.11
[0.1.0-preview.10]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.9...v0.1.0-preview.10
[0.1.0-preview.9]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.8...v0.1.0-preview.9
[0.1.0-preview.8]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.7...v0.1.0-preview.8
[0.1.0-preview.7]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.6...v0.1.0-preview.7
[0.1.0-preview.6]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.5...v0.1.0-preview.6
[0.1.0-preview.5]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.4...v0.1.0-preview.5
[0.1.0-preview.4]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.3...v0.1.0-preview.4
[0.1.0-preview.3]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.2...v0.1.0-preview.3
[0.1.0-preview.2]: https://github.com/mkdevforge/wpf-tools-mcp/compare/v0.1.0-preview.1...v0.1.0-preview.2
[0.1.0-preview.1]: https://github.com/mkdevforge/wpf-tools-mcp/releases/tag/v0.1.0-preview.1
