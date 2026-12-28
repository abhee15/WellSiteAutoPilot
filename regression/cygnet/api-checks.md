# CygNet API checks (C07)

Run with PowerShell 7 against the local stack. `author.ps1` builds three advisory modules from user-defined CygNet codes (idle time, daily rod load range, efficiency); `submit.ps1` checks and submits scenarios. Both use the helper `lm-ports\spm-build\api.ps1` (`Call GET|POST|PUT|DELETE`).

Results on 2026-12-28 (domains 27212, 9077; 9033 has no readable points):

- Current read of `RRLIDLTDY` / `TMRUNT` / `RRLEFFRT` / `RRLSPMAVG`: Good quality, values match the Shadow run page.
- Hand check: idle 74124 s of 78660 s = 94.2 % (rule output 94.2 %).
- `RRLMXLDDLY` / `RRLMNLDDLY`: quality Bad, rejected as `EXECUTION_INPUT_QUALITY_REJECTED`.
- Starter kits: all eight pass their shipped scenarios; the four CygNet kits cannot read their default points on these domains (gap 57).
