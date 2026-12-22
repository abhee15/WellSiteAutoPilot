# ADR-015: A rules module can hold lookup tables, read with lookup and inTable

## Status

Proposed. Needs owner approval before merge. Gap 50 of the LM port test (2026-12-21) asks for it.

## Context

Some original logic modules read a table rather than a single number. Rotaflex phase 2 reads the pumping unit's speed table: for
a speed it finds the maximum speed and the corner speed. A rules module has no way to hold such a table, so the rebuild entered
the maximum and corner speeds as settings and approximated the table with a four-point interpolation in its calculations, which
is not the real table and has to be kept in step by hand.

What a table is, in the modules seen so far:

- **Engineering data that belongs to the logic,** not a reading. It is the same for every asset the logic runs on, it changes
  only when the engineering changes, and a reviewer has to see it, because it decides the setpoints the module proposes.
- **One key column and one or more value columns.** The key is a number (a speed, a stroke length) or a name (a unit model).
- **Read in one of three ways.** The row whose key is exactly the one asked for; the last row at or below a number (a step
  table: "up to 6 spm, use 900 rpm"); or a straight line between the two rows around a number (an interpolated curve).

Providers stay out of this (ADR-013). A provider may one day serve a table of its own, such as a unit's configured speed table;
that would be a new kind of input an adapter declares, read by the same functions. Today no adapter does, and the originals
carry the table in their code.

## Decision

### A table is part of the rules definition

- `tables` in the definition (v1 and v2 alike) holds up to 8 tables. A table has an `id`, a `keyColumn`, 1 to 8 value
  `columns`, a `match` (`exact`, the default, `below` or `interpolate`), 1 to 128 `rows` and an optional `note`.
- The key column has an `id`, an optional `unit` and a `kind`: `number` (the default) or `text`. Value columns are numbers,
  each with an `id` and an optional `unit`. Column ids are names, unique within their table, and are read only inside
  `lookup`, so a column may share its name with a calculation or a setting.
- A row is `{"key": 4.5, "values": [6.1, 900]}` for a number key or `{"keyText": "RF-1100", "values": [8.5]}` for a text key,
  with exactly one value for each column. Number keys rise strictly from row to row; text keys are unique. `below` and
  `interpolate` need number keys.
- A table's id is a name of the module like a setting's: no input, setting, calculation, state item or other table may share
  it, and it is no value, so a formula that reads it bare is refused with a message that points to `lookup`.
- A table is reviewed and versioned with the module. Changing a row is a new revision; an assignment cannot change a table.
  What differs per asset is chosen by the key: a setting (or, once gap 52 lands, an attribute input) names the unit model,
  and the table holds a row per model. Tables are data, never code: there is no formula in a cell.
- The package leaves a table's note out, like every other note, and keeps its rows.

### Two functions read a table

- `lookup(Table, Column, key)` is the column's value for the key, by the table's match: the row with that key (`exact`); the
  last row whose key is at or below it (`below`); or the value on the straight line between the rows on either side
  (`interpolate`), worked out as `v0 + (v1 - v0) * (key - k0) / (k1 - k0)` in the engine's decimal arithmetic, and exactly
  the row's value at a key in the table. A key the table has no row for (an `exact` key it does not list, a key below the
  first row, or for `interpolate` above the last) fails the run with `RULES_TABLE_NO_ROW`, the same way a missing input
  does, so a run never proposes from a value the table does not hold.
- `inTable(Table, key)` is true when `lookup` would find a value for the key, so a rule can hold or report instead of
  failing, as `hasValue` does for an optional input.
- The table and the column are names, not expressions; the key is any expression of the key column's kind.
- `lookup` gives a number in the column's unit; a key in another unit than the key column's is the usual unit warning
  (`RULES_UNIT_MISMATCH`), never a refusal.
- Checks (audits), calculations, rule conditions, recommendations, state updates and invariants may read tables. Constraints
  over the settings may not: they run before anything else, over the settings alone.

### One runtime, three runners

- The module SDK carries the table (`RulesProgramTable`) in the program and does the reading (`RuleTables`), so the rules
  engine and a module written from rules as .NET code read a table the same way, and `RuleValues` offers `Lookup` and
  `InTable` beside `Previous`. The Python port (`wsa_rules.py`) does the same with `Num`, so a result matches to the last digit.
- A definition with tables needs module SDK 1.5; the worker refuses a package that declares an older SDK, and an older engine
  refuses the unknown `tables` field. A definition without tables is unchanged and still needs what it needed before.
- The C# records stay the source of the schema, the language catalogue and the web's generated model (ADR-013).

### Authoring

- Workflow lists tables after settings, as data the formulas read. A table's editor names it, its key column and match, and
  its value columns with units. Rows are typed or pasted one to a line (tab, comma or semicolon separated), so a table copied
  from a spreadsheet goes in as it is, and a table below the box shows exactly the rows the module keeps. Text with a line that
  is not a row never reaches the module, and the box says which line it could not read.
- Flow draws a table among the sources, with an edge to every step whose formula reads it. The Editor tab holds it as JSON.
- The formula check in the editor knows `lookup` and `inTable`, offers each table's columns as a one-click `lookup(...)`, and
  warns on units as the server does; shared fixtures (expression names and unit warnings) hold the two sides together.
- Rename follows a table and a column wherever a formula reads them; a table or a column that a formula reads cannot be
  removed until the formula stops reading it.
- The review shows every table in full, since its rows decide what the module proposes.

## Consequences

- Rotaflex phase 2's speed table can be entered as the original holds it, and its corner and maximum speeds read from it instead
  of from settings and an approximation.
- Per-asset tables are covered only through a key the asset or an assigner chooses. A table that differs per asset in ways a
  key cannot name, or a table served by a provider, needs a further decision.
- Two-key tables (a row per model and speed) are written as one table per model, chosen with `if`; a real need for two keys
  would be a new decision.
- CI covers tables in every runner: the engine's own checks, the rules-to-code and rules-to-Python parity fixtures (every
  match, both key kinds, a missing row), the Python port's tests, the complete-definition fixture that must use every schema
  property, and the web's expression and unit fixtures shared with the server.
