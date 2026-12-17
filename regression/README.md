# Regression suite (live UI)

Playwright scripts that drive the running app through Chrome on a debug port. Every step prints
PASS or FAIL per check and appends to `results\<date>.jsonl`. Each step also fails if the page
logged a console error, a page error or an HTTP 5xx.

## Setup
1. Start the stack against a fresh database (set `Database:Name` in `appsettings.Local.json`, mode Reuse).
2. Start Chrome: `chrome.exe --remote-debugging-port=9222 --user-data-dir=<profile> http://localhost:5080/`
3. Run steps in order from this folder: `node steps\00-look.js`, `01`, `02`, ...

## Safety rules
- Never send setpoint writes. Never approve recommendations.
- Only Kerberos ForeSite servers: `meinwesswks6` (https) and `usdcfstappts010` (http).
  Never add the NTLM servers; repeated 401s lock the domain account.
- Keep reads small (a few wells).
- Steps are idempotent: re-running skips what already exists.

## Steps
See `test-plan.md` for the case list, status and the gap each case covers.

## Run everything
node run-all.js [step names...] runs the steps in order and prints a summary. Step 30 (offline packaging) is PowerShell and steps 31 to 35 upload and approve packages built by step 30, so run them separately. Note: steps assume a fresh database; the first run order matters (00 to 20, then 40 onward).

