"""Print the frontend coverage totals as a markdown table for the CI run summary."""
import json
import os
import sys

path = sys.argv[1] if len(sys.argv) > 1 else "src/web/coverage/coverage-summary.json"
if not os.path.exists(path):
    sys.exit(0)
with open(path, encoding="utf-8") as handle:
    total = json.load(handle)["total"]
keys = ("lines", "statements", "functions", "branches")
print("### Frontend coverage (interaction suite)")
print("| " + " | ".join(keys) + " |")
print("|---|---|---|---|")
print("| " + " | ".join(f"{total[key]['pct']:.1f}%" for key in keys) + " |")
