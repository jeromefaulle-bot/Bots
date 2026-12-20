import argparse
import csv
import json
import pathlib
import sys

ROOT = pathlib.Path(__file__).resolve().parent


def load_tasks():
    return json.loads((ROOT / "tasks.json").read_text())["tasks"]


def load_scores(name):
    path = ROOT / "scores" / f"{name}.csv"
    if not path.exists():
        sys.exit(f"Missing scores file: {path}")
    scores = {}
    with path.open(newline="") as f:
        for row in csv.DictReader(f):
            if row["score"].strip():
                scores[row["task_id"]] = int(row["score"])
    return scores


def main():
    parser = argparse.ArgumentParser(description="Compare manually scored battle results.")
    parser.add_argument("models", nargs="+", help="Model names; each needs scores/<name>.csv")
    args = parser.parse_args()

    tasks = load_tasks()
    table = {name: load_scores(name) for name in args.models}
    for name, scores in table.items():
        missing = [t["id"] for t in tasks if t["id"] not in scores]
        if missing:
            sys.exit(f"{name}: missing scores for {', '.join(missing)}")

    for round_no in sorted({t["round"] for t in tasks}):
        round_tasks = [t for t in tasks if t["round"] == round_no]
        print(f"Round {round_no}")
        for name in args.models:
            total = sum(table[name][t["id"]] for t in round_tasks)
            print(f"  {name}: {total}/{2 * len(round_tasks)}")
        print()

    print("Per task (score 0-2):")
    print("task".ljust(8) + "".join(name.rjust(12) for name in args.models) + "  best")
    for task in tasks:
        cells = "".join(str(table[name][task["id"]]).rjust(12) for name in args.models)
        best = max(table[name][task["id"]] for name in args.models)
        winners = "/".join(n for n in args.models if table[n][task["id"]] == best)
        print(task["id"].ljust(8) + cells + "  " + winners)
    print()

    for name in args.models:
        total = sum(table[name][t["id"]] for t in tasks)
        print(f"TOTAL {name}: {total}/{2 * len(tasks)}")


if __name__ == "__main__":
    main()
