"""Refresh docs/plans/status.json with live git facts.

Task status and test counts are maintained in status.json itself; this script only
updates the branch, head commit, commit count and timestamp, so the dashboard stays
accurate between edits. Run it after each commit:  python docs/plans/update-status.py
"""
import json, subprocess, datetime, pathlib, sys

here = pathlib.Path(__file__).resolve().parent
path = here / "status.json"
data = json.loads(path.read_text(encoding="utf-8"))

def git(*args):
    return subprocess.run(["git", *args], cwd=here.parent.parent, capture_output=True,
                          text=True, check=True).stdout.strip()

data["branch"] = git("rev-parse", "--abbrev-ref", "HEAD")
data["head"] = git("rev-parse", "--short", "HEAD")
data["head_subject"] = git("log", "-1", "--pretty=%s")
data["commits_on_branch"] = int(git("rev-list", "--count", f"main..HEAD"))
data["updated"] = datetime.datetime.now().astimezone().isoformat(timespec="seconds")

if len(sys.argv) > 1:  # optional: python update-status.py 690 0 1 33 0 0
    s, sf, ss, g, gf, gs = map(int, sys.argv[1:7])
    data["tests"] = {"sdk": {"passed": s, "failed": sf, "skipped": ss},
                     "gpu": {"passed": g, "failed": gf, "skipped": gs}}

path.write_text(json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
print("status.json updated:", data["head"], data["updated"])
