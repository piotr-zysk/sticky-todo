# Version history

## 3.7.1 — 2026-12-19

- Fix the Timer window not zooming with the app zoom level: it now resizes its width and height when the zoom changes.

## 3.7.0 — 2026-12-19

- Timer: the countdown now starts from a nearly white green, darkens to green, turns yellow at half of the time, then orange and red as before.

## 3.6.1 — 2026-12-19

- Timer: header buttons no longer show a white box when disabled (e.g. while counting).

## 3.6.0 — 2026-12-19

- Timer: replace the minutes box under the counter with a clock button in the header that opens a small dialog for the focus length; the current length is shown under the counter.

## 3.5.3 — 2026-12-19

- Timer button background now matches the window background (outlined, tinted only on hover/press).

## 3.5.2 — 2026-12-19

- Nudge the header tomato icon down to align with the other icons and give the Timer button the same corner radius as the window.

## 3.5.1 — 2026-12-19

- Timer: monochrome tomato icon, white window background when idle, and a wider rounded Start/Pause/Resume button.

## 3.5.0 — 2026-12-19

- Add a Pomodoro Timer window opened from a tomato button in the main header: editable focus minutes (default 25, remembered locally), Start focus time / Pause / Resume, a green-yellow-orange-red countdown background, and a sound plus white count-up when time runs out.

## 3.4.1 — 2026-12-19

- Reorder due-date picker shortcuts, rename Clear date to No date, and close the picker after selecting Today, No time, or No date.

## 3.4.0 — 2026-12-12

- Insert the current local timestamp in `[yyyy-MM-dd HH:mm]` format with Ctrl+D while editing details, replacing selected text when present.

## 3.3.0 — 2026-12-12

- Turn all ancestor task titles red when an unfinished subtask is overdue. Due-date colors continue to reflect each task's own deadline.

## 3.2.0 — 2026-12-12

- Show or hide each task window's subtask list independently of its text view, remembering the choice locally. Hidden lists show a subtask count, and Add subtask reveals the list. Use a crossed-out T for the hidden-text view.

## 3.1.1 — 2026-12-06

- Use grey borders on the main window and task windows with all background colors.

## 3.1.0 — 2026-12-06

- Save and load named appearance and behavior profiles from Settings. Removing a field from a profile in `_settings.yaml` keeps that setting out of future loads and overwrites.

## 3.0.0 — 2026-12-06

- Save full task trees and notes in local weekly YAML archives whenever completion or Google sync removes an active task. Merge snapshots of the same tree within each week and keep prior weeks. Legacy archive files are left untouched and ignored.

## 2.16.0 - 2026-12-01

- Add a Today button to the existing task due date and time picker.

## 2.15.0 — 2026-12-01

- Remember each task window's width and details pane height until the app closes.

## 2.14.0 — 2026-12-01

- Move a task and its subtasks to the bottom of any valid list with Cut (to move) and the header Paste button.

## 2.13.5 — 2026-12-01

- Match the embedded task form background and foreground to its task window color.

## 2.13.4 — 2026-12-01

- Start the task creation date picker week on Monday.

## 2.13.3 — 2026-11-28

- Align the subtask and details scrollbars in task windows.

## 2.13.2 — 2026-11-28

- Start the task date calendar week on Monday.

## 2.13.1 — 2026-12-02

- Grow the task window when the add-subtask form opens and give the subtask list less space first when the screen limits growth.

## 2.13.0 — 2026-12-02

- Remove the gap above details when there are no subtasks, and halve the default details height.
- Start the add-subtask form by typing in an active subtasks-only window.
- Include the nested subtask list between the title and details when copying.

## 2.12.0 — 2026-12-02

- Show subtasks and details in one task window. Cycle through the text editor, Markdown preview, and subtasks only, with the selected mode remembered locally for each task.
- Grow the window as subtasks are added and scroll the list when it reaches its row or screen-height limit.

## 2.11.0 — 2026-11-20

- Add an MD toggle in the details header for a selectable Markdown preview, including tables and task checkboxes. Preserve the original text for editing, copying, storage, and sync.

## 2.10.1 — 2026-11-20

- Match details and subtask window settings to the main window's three-dot icon and Settings label.

## 2.10.0 — 2026-11-20

- Add local background color settings for details and subtask windows, inherited by descendant windows unless they have their own color. Clear restores inheritance.

## 2.9.0 — 2026-11-20

- Store settings in `_settings.yaml` and migrate the legacy `settings.yaml` file on load.

## 2.8.0 — 2026-11-20

- Close a task's details or subtask window when its row button is clicked again.

## 2.7.0 — 2026-11-20

- Double the default width of details and subtask windows to 800 px.

## 2.6.0 — 2026-11-17

- Open details windows below the main window (above when there is no room) and keep them from overlapping the main window and each other.

## 2.5.1 — 2026-11-17

- Fix recent color boxes: clicks reliably apply the color, no size change or text border on click, and the 4 remembered colors now span the full row width.

## 2.5.0 — 2026-11-17

- Remember the last 4 unique saved background colors and show them as selectable color boxes in Settings; click a box to apply it, or select its text and press Ctrl+C to copy.

## 2.4.0 — 2026-11-17

- Replace the zoom select box in Settings with a 50–150% slider styled like the opacity slider.
- Allow any whole zoom percentage from 50 to 150 and keep the Settings window at 100% regardless of zoom.

## 2.3.0 — 2026-11-11

- Place Copy before the list switch in the text-details header.
- Show a plus on the text/list switch icon when its target is empty, updating live for child-list changes and unsaved or whitespace-only text.

## 2.2.0 — 2026-11-11

- Open nonempty subtask lists directly from their row icon, including switching an already-open text window to its subtask view. Tasks without subtasks still open text details.

## 2.1.0 — 2026-11-11

- Show only the list icon in the details button for tasks with subtasks, replacing the text bubble or plus and removing the separate list indicator.

## 2.0.0 — 2026-11-11

- Add recursive subtask lists with the main list's editing, ordering, dates, priority, and completion behavior; switch between text and subtasks in the details header.
- Warn before completing tasks with unfinished descendants, with editing locked during the undo delay. Archive main-list tasks only and delete completed subtasks and descendant text.
- Treat empty subtask lists as absent and show a separate indicator for nonempty lists.
- Upgrade Google sync to schema 2 with per-task merging, content-free deletion markers, and ancestor restoration for newer descendant edits. All syncing computers must upgrade; schema 1 remains readable.
- Keep DLL-hosted development and regression data beside the managed application rather than beside the shared .NET host.

## 1.7.1 — 2026-11-11

- Show the date instead of the time for timed tasks due at least 24 hours ago.

## 1.7.0 — 2026-11-11

- Add a root `.slnx` solution containing the app and regression runner projects.

## 1.6.0 — 2026-11-04

- Make the details-window copy icon lighter and more subtle.

## 1.5.0 — 2026-11-04

- Add a details-window copy button for the task title and current details text.

## 1.4.0 — 2026-11-04

- Default the due date to today when adding a task on top.

## 1.3.0 — 2026-11-04

- Move the task details button before the title.

## 1.2.0 — 2026-11-04

- Show only the time for timed tasks due within 24 hours and size the due column to its content.

## 1.1.0 — 2026-11-04

- Give buttons and text fields in the settings window rounded corners and clear interaction feedback.

## 1.0.0 — 2026-11-03

- Establish the initial versioned baseline and display the app version beside “To do” in the main window header.
