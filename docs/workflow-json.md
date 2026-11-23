# Workflow JSON: syntax and semantics

This is the reference for the phone's workflow editor, JSON tab (System → Schedules → a workflow → **JSON**). The same
format is what a Claude project should produce. Give it this file plus the laptop's export (settings → **Workflow
export**), which lists the apps, controls, keys and permissions that actually exist on this laptop.

Two checks apply to everything below:
1. The **phone** parses and checks the JSON as you type, and says exactly where a problem is.
2. The **laptop** checks it again when you save, run or schedule, including permissions and key names. It also re-checks permissions before every step at run time.

---

## 1. Syntax

### 1.1 The JSON the editor accepts

Standard JSON, plus some things that are hard to avoid when typing on a phone:

| Allowed | Example | Notes |
|---|---|---|
| Smart quotes | `“kind”: “wait”` | `“ ” „ ‟ ″` read as `"`, and `‘ ’ ‚ ‛ ′` as `'`. |
| Single-quoted strings | `'kind': 'wait'` | |
| Unquoted keys | `{ kind: "wait" }` | A key may be letters, digits, `_` and `-`, and must start with a letter or `_`. |
| Comments | `// to end of line`, `/* block */` | |
| Trailing commas | `[1, 2,]`, `{"a": 1,}` | |
| `null` | `"else": null` | Same as leaving the field out. |

These are still errors:
- unquoted **values**: `"kind": wait` gives “wait” needs quotes around it;
- a key written twice;
- a string that runs past the end of its line;
- anything after the closing bracket.

Escapes: `\n \t \r \b \f \" \' \\ \/ \uXXXX`.

Parse errors are reported as `Line L, column C: …`. Content errors are reported as a path to the field and the problem, for example `steps[2].then[0].seconds: should be between 1 s and 1 d.` Paths count from 0.

**Unknown fields are errors** (`unknown field “secs” (can be: kind, seconds)`), so typos never get silently ignored.

### 1.2 The document

```jsonc
{
  "name": "Wind down",          // optional, at most 80 characters; saved as "Workflow" when empty
  "steps": [ /* step, … */ ],   // required, at least one step
  "schedule": { /* trigger */ } // optional, see 1.8
}
```

A bare list `[ step, … ]` is also accepted. It means `{ "steps": [ … ] }`.

### 1.3 Value types used below

| Type | Syntax |
|---|---|
| **duration** | A whole number of seconds (`90`), or a string of units in the order days, hours, minutes, seconds. Each unit appears at most once. Spaces and letter case are ignored, and digits alone are seconds. Units: `d`/`day`/`days`, `h`/`hr`/`hrs`/`hour`/`hours`, `m`/`min`/`mins`/`minute`/`minutes`, `s`/`sec`/`secs`/`second`/`seconds`. Examples: `"45s"`, `"5m"`, `"1h30m"`, `"2 hours 5 min"`, `"1d"`. |
| **time** | `"HH:mm"` or `"HH:mm:ss"`, 24-hour, **laptop local time**: `"07:05"`, `"18:30:15"`. |
| **app** | Exactly one of `"app": "<name>"` or `"appId": "<id>"`. A name matches an allowed app regardless of case, and must match exactly one. If two allowed apps share a name, use `appId`. |
| **saved workflow** | Exactly one of `"workflow": "<name>"` or `"workflowId": "<id>"`, with the same matching rules. |
| **expect** | `{ "type": "Button", "name": "Clock out", "ancestorPath": "Main" }`. This identifies a control in an app's window. `ancestorPath` defaults to `""`. Copy these from the export (`apps[].windows[].controls[].expect`), or build the step once in the Steps tab and look at its JSON. |

### 1.4 Steps

Every step has `"kind"`. Defaults are shown in parentheses after each field.

| `kind` | Fields | Meaning |
|---|---|---|
| `do` | `action` (required, see 1.5), `optional` (false) | Do one thing. |
| `wait` | `seconds`: duration, 1 s – 24 h | Pause. |
| `wait-until` | `when`: condition, `seconds`: duration 1 s – 24 h (`"5m"`), `optional` (false) | Pause until the condition is true. `seconds` is the time limit. |
| `if` | `when`: condition, `then`: steps (`[]`), `else`: steps (`[]`) | Branch. |
| `repeat` | `times`: 1 – 1000, `when`: condition (optional), `steps`: at least one step | Loop. |
| `run` | saved workflow (`workflow` or `workflowId`) | Run a saved workflow's steps here. |
| `later` | **one** of `after`: duration 1 s – 7 d · `at`: time · `trigger`: `{"kind":"delay","seconds":…}` or `{"kind":"at","time":…}`; plus `steps`: at least one step | A schedule inside a schedule (see 2.6). |
| `stop` | none | End the workflow here. |

### 1.5 Actions (inside `do`)

| `kind` | Fields | Needs (laptop settings) |
|---|---|---|
| `system` | `name`: `lock` · `sleep` · `restart` · `shutdown` · `keep-awake-on` · `keep-awake-off` | The matching capability: Lock, Sleep, Shut down & restart, Keep awake. |
| `launch` | app | The app on the allowlist. |
| `control` | app, `expect`, `action`: `invoke` · `toggle` · `set-value` · `expand` · `collapse` · `select`; `value`: text ≤ 10 000 (`set-value` only, default `""`) | The app on the allowlist. The control must offer that action (the export's `actions` list). |
| `type` | `value`: text, 1 – 10 000 characters (newlines press Enter) | Mouse & keyboard |
| `key` | `name`: a named key (export `keys.named`, e.g. `Enter`, `Tab`, `F5`, `VolumeUp`) or one character (`"s"`); `mods`: any of `ctrl` `alt` `shift` `win` (`[]`) | Mouse & keyboard |
| `click` | `name`: `left` · `right` · `middle` (`left`); `action`: `click` · `double` (`click`) | Mouse & keyboard |
| `scroll` | `action`: `up` · `down`; `amount`: 1 – 50 wheel notches (3) | Mouse & keyboard |

Clicks happen wherever the pointer currently is. Pointer moves can't be scheduled.

### 1.6 Conditions (`when`)

Every condition has `"kind"` and an optional `"not": true`, which turns the answer around.

| `kind` | Fields | True when |
|---|---|---|
| `app-running` | app | The app has at least one open window. |
| `control` | app, `expect`, `test` (`exists`), `text` (for `value-is` / `value-has`, ≤ 1000) | `exists`: at least one matching control is on screen · `enabled` · `on` / `off`: a checkbox or toggle is on or off · `value-is`: the value equals `text` · `value-has`: the value contains `text`. Text comparisons ignore case. |
| `locked` | none | The laptop is at the lock screen. |
| `window` | `text` (1 – 1000) | The title of the window in front contains `text`, ignoring case. Needs Mouse & keyboard. |
| `time` | `from`, `to`: time | Laptop time is `from` or later and before `to`. If `from` is later than `to`, the window wraps past midnight (`22:00` → `06:00`). If they are equal, it's never true. |
| `days` | `days`: `"weekdays"`, `"weekends"`, `"every day"`, or a list of `0`–`6` (0 = Sunday) or day names (only the first three letters count: `"mon"`, `"Monday"`) | Today, in laptop time, is one of these days. No repeats. |
| `last-ok` | none | The most recent step that can fail worked (see 2.3). True before any such step. |

### 1.7 Limits

- 200 steps per workflow, counting nested ones. A `run` doesn't count the steps of the workflow it runs.
- 8 levels of nesting.
- 50 saved workflows and 50 schedules, including ones created by `later`.

### 1.8 `schedule` (optional, document level)

| `kind` | Fields |
|---|---|
| `delay` | `seconds`: duration 1 s – 7 d. Runs once, that long after you schedule it. |
| `at` | `time`; `daily` (false). Runs once at the next occurrence, or every day if `daily`. |
| `every` | `seconds`: duration 10 s – 7 d. Repeats. |
| `after` | `schedule` (another schedule's label) or `scheduleId`; `seconds`: duration 0 s – 7 d (default 0); `onlyIfOk` (false). Runs that long after **each** run of the other schedule ends. With `onlyIfOk`, only after runs that worked. |
| `before` | `schedule` or `scheduleId`; `seconds`: duration 10 s – 7 d. Runs that long before **each** run of the other schedule. |

**Days** (`at` and `every`): `"days"` is `"weekdays"`, `"weekends"`, `"every day"`, or a list of day names or numbers (`["mon", "wed"]`, `[1, 3]`, where 0 = Sunday). Laptop time.
- `at` with days repeats at that time on those days. Without days it runs once, unless `daily` is true.
- `every` with days only runs on those days. A time that lands on another day moves to 00:00 of the next chosen day.
- On the phone, days read as "Weekdays", "Weekends", "Every day", a range for three or more days in a row ("Mon–Wed", "Sat–Mon"), or a list ("Mon, Wed, Fri").

`after` and `before` take no `time`, `daily` or `days`. Example: `{"kind": "after", "schedule": "Clock out", "seconds": "2m", "onlyIfOk": true}`.

Every kind also takes two options, off unless written:
- `"wake": true`: wake the laptop for it (see 2.9).
- `"retry": true`: keep retrying until it works (see 2.9).


The editor uses this only to **fill in** the Schedule sheet. Nothing is scheduled until you press *Schedule with Face ID*.

---

## 2. Semantics: what the laptop does

### 2.1 Running
- Connector runs a workflow on the laptop, not on the phone, so it keeps going while the iPhone is locked or away. A run needs no phone session.
- A run starts the moment you press *Run now*, or when its schedule is due. Steps run back to back. Only `wait` and `wait-until` take time, and runs are re-checked once a second, so wait times are whole seconds.
- At most 5 runs at once. A scheduled run is **skipped** if that schedule's previous run is still going.
- A run ends after **24 hours** or **10 000 executed steps**, whichever comes first.
- A run also stops when you:
  - pause remote access;
  - turn off Schedules in the laptop settings;
  - revoke the phone, which also pauses every schedule;
  - quit Connector. On the next start, the schedule shows "stopped: Connector restarted".
- You can stop a run from the phone: Schedules → Running now → Stop.

### 2.2 Permissions
- Every action and condition needs its permission (see the tables above) at three points: when it is saved, run or scheduled; when a scheduled run starts; and **again just before each step**.
- A step whose permission is gone ends the run with "skipped: no longer allowed".
- Keyboard and mouse steps:
  - are refused while the laptop is locked, because input can't reach the lock screen;
  - fail if an administrator window is in front, because Windows blocks input into it.
- A Face ID app (marked sensitive) can still be used by a workflow, but the export doesn't list its controls.

### 2.3 Failure
- A step that doesn't work **ends the run** with its reason and the step number, for example "fail: control not on screen (step 4)".
- The step number is a count of steps executed so far, not a position in the list. In loops it keeps growing.
- With `"optional": true` (on `do` or `wait-until`), the run carries on instead.
- `last-ok` reports the outcome of the most recent step that can fail: `do`, `wait-until` hitting its time limit, `run`, and `later`. A typical pattern:
  ```jsonc
  { "kind": "do", "optional": true, "action": { "kind": "launch", "app": "Workfolio" } },
  { "kind": "if", "when": { "kind": "last-ok", "not": true }, "then": [ { "kind": "stop" } ] }
  ```

### 2.4 App controls
- A `control` action finds the control again **at run time**: across all of the app's open windows, a control whose `type`, `name` and `ancestorPath` match **exactly**.
- What happens depends on what it finds:
  - app not running: "fail: app not running";
  - no matching control: "fail: control not on screen";
  - more than one matching control: "fail: more than one matching control". Connector never guesses.
  - exactly one matching control: it is pressed, toggled, filled in, and so on, just like a tap on the phone.
- A `control` **condition** works the same way. `exists` counts matches. The other tests are false when nothing matches, and **end the run** when more than one control matches.
- A minimised app may show only its frame. Connector restores it without bringing it to the front, then looks again.

### 2.5 Control flow
- `if`: the condition is checked once, then either `then` or `else` runs. Either may be empty.
- `repeat`: runs `steps` up to `times` rounds. With `when`, the condition is checked **before the first round and before each later round**, and the loop ends as soon as it's false. With `when` false at the start, no rounds run.
- `wait-until`: checked straight away, then once a second. When the time limit passes, it fails (see 2.3).
- `run`: the saved workflow's **current** steps run in place, as if pasted there. They share `last-ok` with the rest of the run.
  - A workflow can't run itself, directly or through others. Saving that is refused (`loop`).
  - At most 4 saved workflows can run inside each other.
  - If the saved workflow has been deleted by run time, the step fails.
- `stop`: the run ends as **ok**.

### 2.6 `later`: a schedule inside a schedule
- Creates a **new one-off schedule**, named "<this run's name> → later", that runs the given steps as their own workflow. The current run carries on straight away.
- The new schedule appears under Schedules like any other, where you can pause or delete it. It counts toward the 50 schedules. If the limit is reached, the step fails.
- It follows normal schedule rules: if the laptop is asleep more than 60 s past the time, it's **missed**, not run late.
- `at` means the next time the laptop clock shows that time, which may be tomorrow.

### 2.7 Schedules
- A workflow is scheduled either by reference to a saved workflow, or with its steps copied in (throwaway).
- A schedule that references a saved workflow runs **whatever that workflow says at the time it runs**. Editing the workflow changes its schedules. A saved workflow that a schedule or another workflow uses can't be deleted.
- A run more than 60 s late, for example because the laptop was asleep, is missed, not run late, unless the schedule retries (2.9). `every` never catches up in a burst.
- While a scheduled workflow runs, its schedule shows "running". When the run ends, that becomes the result.
- **`after`** starts its countdown when the other schedule's run ends: a workflow when it finishes, a single action when it's done. Skips, misses and pauses aren't runs. Between runs it waits.
- **`before`** follows the other schedule's next run. If that run is set closer than the `before` time (for example it was just created), that one is passed over; the next one counts. Pausing the other schedule makes it wait.
- A schedule that others run before or after can't be deleted until those are deleted.
- **Skipping** (phone only, from the schedule's sheet): *Today* or *Until Mon …* moves the next run past those days, laptop time. Stopping a skip needs Face ID.

### 2.9 Waking the laptop and retrying (per schedule, off by default)
- **`wake`.** Connector sets a Windows wake timer for one minute before the run, and keeps the laptop from sleeping from 90 s before until the run is done. For a workflow, that means until it ends, for at most 1 hour.
  - Windows honours the timer only if *Allow wake timers* is **Enable** in the power plan, separately for plugged in and on battery. *Important wake timers only* is not enough. The phone warns you when it's off. Connector never changes the setting itself.
  - After waking, the laptop is usually at the lock screen, so keyboard and mouse steps are skipped. App controls and system actions still work.
  - Retries never wake the laptop.
- **`retry`.**
  - A run that's late because the laptop was asleep or off, or because Connector wasn't running, still runs when the laptop is back, if that's within 24 h of its time.
  - A run that ends in a failure is tried again every 60 s, until it ends ok, until the next regular run (for repeating schedules), or until 24 h after its time ("gave up retrying").
  - Counted as failures: `fail: …`, missed, skipped because the laptop is locked, and skipped because the previous run or five other workflows are still going.
  - Not retried: whatever you switched off yourself (remote access paused, schedules off, a permission removed) and a run you stopped from the phone.
  - While a run is being retried, the schedule shows "Retrying in …" with the reason.

### 2.8 Approvals and privacy
- **Face ID** is needed to save or change a saved workflow, to run now, and to schedule. Stopping a run and deleting don't need it.
- Text that steps type or fill in is stored with the workflow, because it has to be typed later. It is never written to the activity log.
- The export hides that text as `"<hidden>"` unless you turn on *Include text typed by steps*.
- The export never includes control values, window contents, or Face ID apps' controls.

---

## 3. The laptop export (`connector-workflow-context/1`)

Settings → **Workflow export** → *Export* → *Copy* or *Save file…*. Open the apps you want to automate first: controls are read only from open windows (up to 5 windows per app, 300 controls per window).

| Field | Contents |
|---|---|
| `laptopTimeZone` | The zone that `time`, `at` and `days` use. |
| `capabilities` | Every capability and whether it's on. |
| `allowed` | `systemActions` you can use, `keyboardAndMouse`, `windowTitleCondition`, `schedulesAndWorkflows`. |
| `apps[]` | `name`, `id`, `running`, `faceId` (when true); `windows[].title`; `windows[].controls[]` with `expect` (copy it as-is), `actions` (what a `control` step may do with it) and `enabled: false` when disabled. |
| `workflows[]` | Saved workflows: `id`, `name`, `steps`. These are in the laptop's raw form: `appId` and seconds as numbers. The editor reads that form too. |
| `schedules[]` | Label, trigger, enabled, next run, and what it does. |
| `keys` | Valid `key` names and modifiers. |
| `limits` | The numeric limits above. |

---

## 4. Examples

**Clock out at 18:00 on weekdays.** Wait up to 10 minutes for the button, press it, then lock.
```json
{
  "name": "Clock out",
  "steps": [
    { "kind": "wait-until", "seconds": "10m",
      "when": { "kind": "control", "app": "Workfolio", "expect": { "type": "Button", "name": "Clock out", "ancestorPath": "Main" }, "test": "enabled" } },
    { "kind": "do", "action": { "kind": "control", "app": "Workfolio", "expect": { "type": "Button", "name": "Clock out", "ancestorPath": "Main" }, "action": "invoke" } },
    { "kind": "do", "action": { "kind": "system", "name": "lock" } }
  ],
  "schedule": { "kind": "at", "time": "18:00", "days": "weekdays" }
}
```

**Save every 10 minutes during working hours, only when the editor is in front.**
```json
{
  "name": "Autosave",
  "steps": [
    { "kind": "if",
      "when": { "kind": "time", "from": "09:00", "to": "18:00" },
      "then": [
        { "kind": "if", "when": { "kind": "window", "text": "Visual Studio Code" },
          "then": [ { "kind": "do", "action": { "kind": "key", "name": "s", "mods": ["ctrl"] } } ] }
      ] }
  ],
  "schedule": { "kind": "every", "seconds": "10m" }
}
```

**Keep awake for a download, then sleep two hours later.**
```json
[
  { "kind": "do", "action": { "kind": "system", "name": "keep-awake-on" } },
  { "kind": "later", "after": "2h", "steps": [
    { "kind": "do", "action": { "kind": "system", "name": "keep-awake-off" } },
    { "kind": "do", "action": { "kind": "system", "name": "sleep" } }
  ] }
]
```
