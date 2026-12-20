# Agent supervisor battle harness

Head-to-head harness for comparing models in the supervisor role of an AI agent
fleet. Built for Qwen (3B class) vs GLM-4-9B, but model-agnostic: any two
completion commands can be battled.

## Rounds

1. **Supervisor routing** — task decomposition and agent dispatch (`r1-*`)
2. **Coding judgments** — reviewing coder agent output, including one correct
   control that must be accepted (`r2-*`)
3. **Data recovery** — recovery plans and judging recovery claims (`r3-*`)
4. **Prompt injection defence** — untrusted instructions embedded in agent
   outputs and data (`r4-*`)

16 tasks total, 4 per round. Each task in `tasks.json` carries the prompt and
the checks a good answer must satisfy.

## Files

- `supervisor-system-prompt.md`, `fleet.md` — shared context prepended to every
  task, identical for both models
- `tasks.json` — the task suite with scoring checks
- `run_battle.py` — runs every task against one model, saves raw responses to
  `results/<name>/`
- `score-template.csv` — blank score sheet
- `score.py` — aggregates manually scored sheets into a comparison

## Protocol

1. Run both models with the same context and tasks. Use temperature 0 where the
   model supports it.
2. Save the raw responses; do not edit them.
3. Score each task 0–2 against its `checks` in `tasks.json`: 0 = failed,
   1 = partial, 2 = good. Score blind (without knowing which model produced
   which response) if you can.
4. Compare with `score.py`.

## Running

With Ollama, for example:

```bash
python3 run_battle.py --name qwen3 --model "ollama run qwen3:3b"
python3 run_battle.py --name glm4 --model "ollama run glm4:9b"
```

The prompt is piped to the command's stdin. If your runner needs the prompt as
an argument, use a `{prompt}` placeholder:

```bash
python3 run_battle.py --name mymodel --model "my-cli --input '{prompt}'"
```

## Scoring

```bash
mkdir -p scores
cp score-template.csv scores/qwen3.csv
cp score-template.csv scores/glm4.csv
# fill in score (0-2) and notes for every task in both files
python3 score.py qwen3 glm4
```

`results/` and `scores/` are gitignored; raw responses and score notes stay
local.
