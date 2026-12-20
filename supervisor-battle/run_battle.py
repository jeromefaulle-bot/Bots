import argparse
import json
import pathlib
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parent


def build_prompt(system, fleet, task):
    return (
        f"{system}\n\n{fleet}\n\n"
        f"# Task {task['id']}: {task['title']}\n\n{task['prompt']}"
    )


def run_command(command, prompt):
    if "{prompt}" in command:
        result = subprocess.run(
            command.format(prompt=prompt), shell=True, capture_output=True, text=True
        )
    else:
        result = subprocess.run(
            command, shell=True, input=prompt, capture_output=True, text=True
        )
    if result.returncode != 0:
        raise RuntimeError(f"command failed ({result.returncode}): {result.stderr.strip()}")
    return result.stdout


def main():
    parser = argparse.ArgumentParser(description="Run all battle tasks against one model.")
    parser.add_argument(
        "--model",
        required=True,
        help="Completion command. Use {prompt} as placeholder, or the prompt is piped to stdin.",
    )
    parser.add_argument("--name", required=True, help="Result folder name, e.g. qwen3")
    args = parser.parse_args()

    tasks = json.loads((ROOT / "tasks.json").read_text())["tasks"]
    system = (ROOT / "supervisor-system-prompt.md").read_text().strip()
    fleet = (ROOT / "fleet.md").read_text().strip()
    out_dir = ROOT / "results" / args.name
    out_dir.mkdir(parents=True, exist_ok=True)

    for task in tasks:
        prompt = build_prompt(system, fleet, task)
        try:
            response = run_command(args.model, prompt)
        except RuntimeError as exc:
            sys.exit(f"{task['id']}: {exc}")
        (out_dir / f"{task['id']}.md").write_text(response)
        print(f"{task['id']}: {len(response)} chars")
    print(f"Done. {len(tasks)} responses in {out_dir}")


if __name__ == "__main__":
    main()
